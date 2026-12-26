namespace Percolator.Infrastructure.Tests.Persistence;

using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Persistence.Entities;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

[TestFixture]
public sealed class SqlitePendingIngressStoreTests
{
    private SqliteTestDb _testDb = null!;
    private SqlitePendingIngressStore _store = null!;
    private PublicIdentityId _owner;
    private PublicIdentityId _relay;
    private DeviceId _device;

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _store = new SqlitePendingIngressStore(_testDb.ContextFactory);
        _owner = PublicIdentityId.New();
        _relay = PublicIdentityId.New();
        _device = DeviceId.Primary;
    }

    [TearDown]
    public void TearDown() => _testDb.Dispose();

    private QueuedMailboxEnvelope Queued(string queueId, byte ciphertextByte = 0xAA) =>
        new(
            MailboxQueueId.Parse(queueId),
            new MailboxEnvelope(
                EnvelopeId.New(),
                new RelayDeviceAccountId(_owner, DeviceId.Primary),
                new byte[] { ciphertextByte, 0x0B },
                DateTimeOffset.UtcNow.AddMinutes(-5),
                DateTimeOffset.UtcNow.AddDays(1)));

    private async Task<OpsPendingIngressEnvelopeEntity?> FindRowAsync(
        PublicIdentityId owner, string queueId, PercolatorDbContext db) =>
        await db.OpsPendingIngressEnvelopes
            .AsNoTracking()
            .SingleOrDefaultAsync(e => e.OwnerIdentityId == owner.Value && e.RelayIdentityId == _relay.Value && e.QueueId == queueId);

    [Test]
    public async Task Upsert_NewEnvelope_PersistsCiphertextSpoolRow()
    {
        var queued = Queued("q-1", ciphertextByte: 0x5A);

        var record = await _store.UpsertAsync(_owner, _relay, _device, queued);

        record.QueueId.Should().Be(queued.QueueId);
        record.Attempts.Should().Be(0);
        record.LastError.Should().BeNull();
        record.Queued.Envelope.Ciphertext.ToArray().Should().Equal(0x5A, 0x0B);
        record.Queued.Envelope.Recipient.OwnerIdentityId.Should().Be(queued.Envelope.Recipient.OwnerIdentityId);

        using var db = _testDb.CreateNewContext();
        var row = await FindRowAsync(_owner, "q-1", db);
        row.Should().NotBeNull();
        row!.SequenceNumber.Should().BeGreaterThan(0);
        row.Ciphertext.Should().Equal(0x5A, 0x0B);
        row.RoutingToken.Should().Equal(queued.Envelope.Recipient.OwnerIdentityId.ToByteArray());
    }

    [Test]
    public async Task Upsert_DuplicateQueueId_ReturnsExistingRow_WithoutResettingAttempts()
    {
        var queued = Queued("q-1");
        await _store.UpsertAsync(_owner, _relay, _device, queued);
        await _store.RecordTransientFailureAsync(_owner, _relay, queued.QueueId, new DomainError("E1", "first"));

        var again = await _store.UpsertAsync(_owner, _relay, _device, Queued("q-1", ciphertextByte: 0x77));

        again.Attempts.Should().Be(1);
        again.LastError!.Value.Code.Should().Be("E1");
        again.Queued.Envelope.Ciphertext.ToArray().Should().Equal(0xAA, 0x0B); // original ciphertext kept

        using var db = _testDb.CreateNewContext();
        (await db.OpsPendingIngressEnvelopes.CountAsync()).Should().Be(1);
    }

    [Test]
    public async Task ListByTarget_ReturnsRecordsInReceiveOrder()
    {
        await _store.UpsertAsync(_owner, _relay, _device, Queued("q-3"));
        await _store.UpsertAsync(_owner, _relay, _device, Queued("q-1"));
        await _store.UpsertAsync(_owner, _relay, _device, Queued("q-2"));

        var records = await _store.ListByTargetAsync(_owner, _relay, _device);

        records.Select(r => r.QueueId.Value).Should().Equal("q-3", "q-1", "q-2");
    }

    [Test]
    public async Task ListByTarget_FiltersToOwner()
    {
        var other = PublicIdentityId.New();
        await _store.UpsertAsync(_owner, _relay, _device, Queued("q-1"));
        await _store.UpsertAsync(other, _relay, _device, Queued("q-2"));

        var records = await _store.ListByTargetAsync(_owner, _relay, _device);

        records.Select(r => r.QueueId.Value).Should().Equal("q-1");
    }

    [Test]
    public async Task ListByTarget_RehydratesTimestampsAndError()
    {
        var queued = Queued("q-1");
        await _store.UpsertAsync(_owner, _relay, _device, queued);
        await _store.RecordTransientFailureAsync(_owner, _relay, queued.QueueId, new DomainError("DB_BUSY", "locked"));

        var record = (await _store.ListByTargetAsync(_owner, _relay, _device)).Single();

        record.Attempts.Should().Be(1);
        record.LastError!.Value.Code.Should().Be("DB_BUSY");
        record.LastError!.Value.Description.Should().Be("locked");
        record.Queued.Envelope.EnqueuedAtUtc.Should().Be(queued.Envelope.EnqueuedAtUtc);
        record.Queued.Envelope.ExpiresAtUtc.Should().Be(queued.Envelope.ExpiresAtUtc);
    }

    [Test]
    public async Task RecordTransientFailure_IncrementsAttemptsPerCall()
    {
        var queued = Queued("q-1");
        await _store.UpsertAsync(_owner, _relay, _device, queued);

        await _store.RecordTransientFailureAsync(_owner, _relay, queued.QueueId, new DomainError("A", "a"));
        await _store.RecordTransientFailureAsync(_owner, _relay, queued.QueueId, new DomainError("B", "b"));

        using var db = _testDb.CreateNewContext();
        var row = await FindRowAsync(_owner, "q-1", db);
        row!.Attempts.Should().Be(2);
        row.LastErrorCode.Should().Be("B");
        row.LastErrorDescription.Should().Be("b");
    }

    [Test]
    public async Task RecordTransientFailure_MissingRow_NoOps()
    {
        var act = async () => await _store.RecordTransientFailureAsync(
            _owner, _relay, MailboxQueueId.Parse("ghost"), new DomainError("E", "x"));

        await act.Should().NotThrowAsync();
    }

    [Test]
    public async Task Delete_RemovesRow()
    {
        var queued = Queued("q-1", ciphertextByte: 0xCC);
        // Seed through the ambient test context; the store itself uses a separate
        // short-lived factory context, so its internal zeroization is not observable here.
        var entity = new OpsPendingIngressEnvelopeEntity
        {
            OwnerIdentityId = _owner.Value,
            RelayIdentityId = _relay.Value,
            RecipientDeviceId = _device.Value,
            QueueId = queued.QueueId.Value,
            RoutingToken = queued.Envelope.Recipient.OwnerIdentityId.ToByteArray(),
            Ciphertext = queued.Envelope.Ciphertext.ToArray(),
            EnqueuedAtUtc = queued.Envelope.EnqueuedAtUtc,
            ExpiresAtUtc = queued.Envelope.ExpiresAtUtc,
        };
        _testDb.DbContext.OpsPendingIngressEnvelopes.Add(entity);
        await _testDb.DbContext.SaveChangesAsync();

        await _store.DeleteAsync(_owner, _relay, queued.QueueId);

        using var db = _testDb.CreateNewContext();
        (await FindRowAsync(_owner, "q-1", db)).Should().BeNull();
    }

    [Test]
    public async Task Delete_MissingRow_NoOps()
    {
        var act = async () => await _store.DeleteAsync(_owner, _relay, MailboxQueueId.Parse("ghost"));

        await act.Should().NotThrowAsync();
    }

    [Test]
    public async Task Upsert_SameQueueIdAcrossRelays_BothPersist()
    {
        var relayB = PublicIdentityId.New();
        await _store.UpsertAsync(_owner, _relay, _device, Queued("q-1"));
        await _store.UpsertAsync(_owner, relayB, _device, Queued("q-1", ciphertextByte: 0x77));

        var relayARecords = await _store.ListByTargetAsync(_owner, _relay, _device);
        var relayBRecords = await _store.ListByTargetAsync(_owner, relayB, _device);

        relayARecords.Should().HaveCount(1);
        relayBRecords.Should().HaveCount(1);
        relayARecords[0].Queued.Envelope.Ciphertext.ToArray().Should().Equal(0xAA, 0x0B);
        relayBRecords[0].Queued.Envelope.Ciphertext.ToArray().Should().Equal(0x77, 0x0B);
    }

    [Test]
    public async Task ListByTarget_FiltersToRelayAndDevice()
    {
        var relayB = PublicIdentityId.New();
        var otherDevice = new DeviceId(2);
        await _store.UpsertAsync(_owner, _relay, _device, Queued("q-1"));
        await _store.UpsertAsync(_owner, relayB, _device, Queued("q-2"));
        await _store.UpsertAsync(_owner, _relay, otherDevice, Queued("q-3"));

        var records = await _store.ListByTargetAsync(_owner, _relay, _device);

        records.Select(r => r.QueueId.Value).Should().Equal("q-1");
    }

    [Test]
    public async Task Delete_OnlyRemovesRowForMatchingRelay()
    {
        var relayB = PublicIdentityId.New();
        var queued = Queued("q-1", ciphertextByte: 0xCC);
        await _store.UpsertAsync(_owner, _relay, _device, queued);
        await _store.UpsertAsync(_owner, relayB, _device, Queued("q-1", ciphertextByte: 0x77));

        await _store.DeleteAsync(_owner, _relay, queued.QueueId);

        (await _store.ListByTargetAsync(_owner, _relay, _device)).Should().BeEmpty();
        (await _store.ListByTargetAsync(_owner, relayB, _device)).Should().HaveCount(1);
    }

    [Test]
    public async Task StoreMethods_WithInvalidOwnerId_ThrowArgumentException()
    {
        var queued = Queued("q-1");
        var invalidOwner = default(PublicIdentityId);

        await FluentActions.Invoking(() => _store.UpsertAsync(invalidOwner, _relay, _device, queued))
            .Should().ThrowAsync<ArgumentException>();

        await FluentActions.Invoking(() => _store.ListByTargetAsync(invalidOwner, _relay, _device))
            .Should().ThrowAsync<ArgumentException>();

        await FluentActions.Invoking(() => _store.DeleteAsync(invalidOwner, _relay, queued.QueueId))
            .Should().ThrowAsync<ArgumentException>();

        await FluentActions.Invoking(() => _store.RecordTransientFailureAsync(invalidOwner, _relay, queued.QueueId, new DomainError("E", "x")))
            .Should().ThrowAsync<ArgumentException>();
    }
}
