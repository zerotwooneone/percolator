namespace Percolator.Infrastructure.Postgres.Tests.Contracts;

using System;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Common;
using Percolator.Infrastructure.Postgres.Tests.TestSupport;

/// <summary>
/// Tier-2 contract parity for the mailbox capability store — provision/rotate,
/// ownership-mismatch rejection, authorized-token ring cap, enqueue→list→ack→purge
/// lifecycle, and the quota boundary.
/// </summary>
public abstract class RelayMailboxCapabilityStoreContractTests
{
    protected abstract Task<IRelayMailboxCapabilityStore> CreateStoreAsync();
    protected abstract Task ResetAsync();
    protected abstract Task<byte[]?> ReadStoredDrainTokenAsync(RelayDeviceAccountId account);
    protected abstract Task<DateTimeOffset?> ReadStoredEnvelopeExpiryAsync(string queueId);
    protected abstract Task SetStoredEnvelopeExpiryAsync(string queueId, DateTimeOffset expiry);

    [SetUp]
    public Task SetUp() => ResetAsync();

    private static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        RandomNumberGenerator.Fill(bytes);
        return bytes;
    }

    private static RelayDeviceAccountId NewAccount() =>
        new(PublicIdentityId.New(), DeviceId.Primary);

    private static MailboxEnvelope NewEnvelope(RelayDeviceAccountId account, int payloadBytes = 4) =>
        new(EnvelopeId.New(), account, RandomBytes(payloadBytes),
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));

    [Test]
    public async Task Register_ThenVerifyTokens_RoundTrips()
    {
        var store = await CreateStoreAsync();
        var account = NewAccount();
        var delivery = DeliveryToken.FromSpan(RandomBytes(16));
        var drain = DrainToken.GenerateRandom();

        (await store.RegisterVerifiedAsync(account, delivery, drain)).IsSuccess.Should().BeTrue();

        (await store.VerifyDeliveryTokenAsync(account, delivery)).Should().BeTrue();
        (await store.VerifyDrainTokenAsync(account, drain)).Should().BeTrue();
        (await store.VerifyDeliveryTokenAsync(account, DeliveryToken.FromSpan(RandomBytes(16)))).Should().BeFalse();
    }

    [Test]
    public async Task Register_PersistsDrainTokenDigest_NotRawToken()
    {
        var store = await CreateStoreAsync();
        var account = NewAccount();
        var drain = DrainToken.GenerateRandom();

        await store.RegisterVerifiedAsync(account, DeliveryToken.FromSpan(RandomBytes(16)), drain);

        var stored = await ReadStoredDrainTokenAsync(account);
        stored.Should().NotBeNull();
        stored.Should().Equal(SHA256.HashData(drain.Span));
        stored.Should().NotEqual(drain.ToArray());
    }

    [Test]
    public async Task Register_WrongDrainOnExistingMailbox_OwnershipMismatch()
    {
        var store = await CreateStoreAsync();
        var account = NewAccount();
        var drain = DrainToken.GenerateRandom();
        await store.RegisterVerifiedAsync(account, DeliveryToken.FromSpan(RandomBytes(16)), drain);

        var result = await store.RegisterVerifiedAsync(
            account, DeliveryToken.FromSpan(RandomBytes(16)), DrainToken.GenerateRandom());

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("MAILBOX_OWNERSHIP_MISMATCH");
        (await store.VerifyDrainTokenAsync(account, drain)).Should().BeTrue();
    }

    [Test]
    public async Task Register_WithExistingDrainToken_RotatesTokens()
    {
        var store = await CreateStoreAsync();
        var account = NewAccount();
        var drain1 = DrainToken.GenerateRandom();
        var drain2 = DrainToken.GenerateRandom();
        var delivery2 = DeliveryToken.FromSpan(RandomBytes(16));
        await store.RegisterVerifiedAsync(account, DeliveryToken.FromSpan(RandomBytes(16)), drain1);

        var rotated = await store.RegisterVerifiedAsync(account, delivery2, drain2, existingDrainToken: drain1);

        rotated.IsSuccess.Should().BeTrue();
        (await store.VerifyDrainTokenAsync(account, drain2)).Should().BeTrue();
        (await store.VerifyDrainTokenAsync(account, drain1)).Should().BeFalse();
        (await store.VerifyDeliveryTokenAsync(account, delivery2)).Should().BeTrue();
    }

    [Test]
    public async Task DeliveryTokenRing_CapsAtTen()
    {
        var store = await CreateStoreAsync();
        var account = NewAccount();
        var drain = DrainToken.GenerateRandom();
        var tokens = Enumerable.Range(0, 12).Select(_ => DeliveryToken.FromSpan(RandomBytes(16))).ToArray();

        await store.RegisterVerifiedAsync(account, tokens[0], drain);
        var currentDrain = drain;
        for (var i = 1; i < tokens.Length; i++)
        {
            var next = DrainToken.GenerateRandom();
            (await store.RegisterVerifiedAsync(account, tokens[i], next, existingDrainToken: currentDrain))
                .IsSuccess.Should().BeTrue();
            currentDrain = next;
        }

        // Ring holds at most 10: the two earliest tokens were evicted, the rest verify.
        (await store.VerifyDeliveryTokenAsync(account, tokens[0])).Should().BeFalse();
        (await store.VerifyDeliveryTokenAsync(account, tokens[1])).Should().BeFalse();
        (await store.VerifyDeliveryTokenAsync(account, tokens[^1])).Should().BeTrue();
    }

    [Test]
    public async Task Enqueue_List_Ack_Purge_Lifecycle()
    {
        var store = await CreateStoreAsync();
        var account = NewAccount();
        var delivery = DeliveryToken.FromSpan(RandomBytes(16));
        await store.RegisterVerifiedAsync(account, delivery, DrainToken.GenerateRandom());

        var result = await store.EnqueueEnvelopeAsync(
            account, delivery, NewEnvelope(account), maxMailboxBytes: 64 * 1024);
        result.IsSuccess.Should().BeTrue();

        var envelopes = await store.GetEnvelopesAsync(account);
        envelopes.Should().HaveCount(1);

        (await store.AcknowledgeEnvelopeAsync(account, envelopes[0].QueueId)).Should().BeTrue();
        (await store.GetEnvelopesAsync(account)).Should().BeEmpty();

        (await store.AcknowledgeEnvelopeAsync(account, envelopes[0].QueueId)).Should().BeFalse();
    }

    [Test]
    public async Task Enqueue_WrongDeliveryToken_PermissionDenied()
    {
        var store = await CreateStoreAsync();
        var account = NewAccount();
        await store.RegisterVerifiedAsync(account, DeliveryToken.FromSpan(RandomBytes(16)), DrainToken.GenerateRandom());

        var denied = await store.EnqueueEnvelopeAsync(
            account, DeliveryToken.FromSpan(RandomBytes(16)), NewEnvelope(account), maxMailboxBytes: 64 * 1024);

        denied.IsFailure.Should().BeTrue();
        denied.Error.Code.Should().Be("PERMISSION_DENIED");
    }

    [Test]
    public async Task Enqueue_QuotaBoundary_AtCapacityRejected()
    {
        var store = await CreateStoreAsync();
        var account = NewAccount();
        var delivery = DeliveryToken.FromSpan(RandomBytes(16));
        await store.RegisterVerifiedAsync(account, delivery, DrainToken.GenerateRandom());

        // 100-byte budget, 60-byte envelope: first passes, second exceeds.
        (await store.EnqueueEnvelopeAsync(account, delivery, NewEnvelope(account, 60), maxMailboxBytes: 100))
            .IsSuccess.Should().BeTrue();
        var over = await store.EnqueueEnvelopeAsync(account, delivery, NewEnvelope(account, 60), maxMailboxBytes: 100);
        over.IsFailure.Should().BeTrue();
        over.Error.Code.Should().Be("MAILBOX_QUOTA_EXCEEDED");
    }

    [Test]
    public async Task Enqueue_RecordOverload_AppliesDefaultTtl()
    {
        var store = await CreateStoreAsync();
        var account = NewAccount();
        var delivery = DeliveryToken.FromSpan(RandomBytes(16));
        await store.RegisterVerifiedAsync(account, delivery, DrainToken.GenerateRandom());
        var record = new RelayQueuedEnvelopeRecord(
            MailboxQueueId.Parse("q-ttl"), RandomBytes(4), DateTimeOffset.UtcNow);

        await store.EnqueueEnvelopeAsync(account, record);

        var expiry = await ReadStoredEnvelopeExpiryAsync(record.QueueId.Value);
        expiry.Should().NotBeNull();
        expiry!.Value.Should().BeCloseTo(
            record.EnqueuedAtUtc + Percolator.Domain.Delivery.RelayMailboxDefaults.DefaultEnvelopeTtl,
            TimeSpan.FromSeconds(5));
    }

    [Test]
    public async Task Enqueue_ExpiredEnvelope_IsFiltered()
    {
        var store = await CreateStoreAsync();
        var account = NewAccount();
        var delivery = DeliveryToken.FromSpan(RandomBytes(16));
        await store.RegisterVerifiedAsync(account, delivery, DrainToken.GenerateRandom());

        var expired = new MailboxEnvelope(
            EnvelopeId.New(), account, RandomBytes(4),
            DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(-1));
        var result = await store.EnqueueEnvelopeAsync(account, delivery, expired, maxMailboxBytes: 64 * 1024);

        result.IsSuccess.Should().BeTrue();
        (await store.GetEnvelopesAsync(account)).Should().BeEmpty();
    }

    [Test]
    public async Task PurgeMailbox_RemovesAllQueued()
    {
        var store = await CreateStoreAsync();
        var account = NewAccount();
        var delivery = DeliveryToken.FromSpan(RandomBytes(16));
        await store.RegisterVerifiedAsync(account, delivery, DrainToken.GenerateRandom());
        await store.EnqueueEnvelopeAsync(account, delivery, NewEnvelope(account), maxMailboxBytes: 64 * 1024);
        await store.EnqueueEnvelopeAsync(account, delivery, NewEnvelope(account), maxMailboxBytes: 64 * 1024);

        (await store.PurgeMailboxAsync(account)).Should().Be(2);
        (await store.GetEnvelopesAsync(account)).Should().BeEmpty();
    }

    [Test]
    public async Task PruneExpiredEnvelopes_RemovesExpiredOnly()
    {
        var store = await CreateStoreAsync();
        var account = NewAccount();
        var delivery = DeliveryToken.FromSpan(RandomBytes(16));
        await store.RegisterVerifiedAsync(account, delivery, DrainToken.GenerateRandom());
        var stale = new RelayQueuedEnvelopeRecord(
            MailboxQueueId.Parse("q-prune-stale"), RandomBytes(4), DateTimeOffset.UtcNow);
        var live = new RelayQueuedEnvelopeRecord(
            MailboxQueueId.Parse("q-prune-live"), RandomBytes(4), DateTimeOffset.UtcNow);
        await store.EnqueueEnvelopeAsync(account, stale);
        await store.EnqueueEnvelopeAsync(account, live);
        await SetStoredEnvelopeExpiryAsync(stale.QueueId.Value, DateTimeOffset.UtcNow.AddDays(-1));

        (await store.PruneExpiredEnvelopesAsync(DateTimeOffset.UtcNow)).Should().Be(1);
        var remaining = await store.GetEnvelopesAsync(account);
        remaining.Select(e => e.QueueId).Should().BeEquivalentTo(new[] { live.QueueId });
    }

    [Test]
    public async Task PruneExpiredEnvelopes_NoExpired_ReturnsZero()
    {
        var store = await CreateStoreAsync();
        var account = NewAccount();
        var delivery = DeliveryToken.FromSpan(RandomBytes(16));
        await store.RegisterVerifiedAsync(account, delivery, DrainToken.GenerateRandom());
        await store.EnqueueEnvelopeAsync(account, delivery, NewEnvelope(account), maxMailboxBytes: 64 * 1024);

        (await store.PruneExpiredEnvelopesAsync(DateTimeOffset.UtcNow)).Should().Be(0);
        (await store.GetEnvelopesAsync(account)).Should().HaveCount(1);
    }
}

[TestFixture]
public sealed class SqliteRelayMailboxCapabilityStoreContractTests : RelayMailboxCapabilityStoreContractTests
{
    private SqliteRelayTestDbFactory _factory = null!;

    [TearDown]
    public void FixtureTearDown()
    {
        _factory?.Dispose();
        _factory = null!;
    }

    protected override Task<IRelayMailboxCapabilityStore> CreateStoreAsync() =>
        Task.FromResult<IRelayMailboxCapabilityStore>(
            new Percolator.Infrastructure.Persistence.Repositories.SqliteRelayMailboxCapabilityStore(
                _factory,
                new SystemDateTimeProvider(),
                new Percolator.Infrastructure.Transport.InMemoryMailboxNotificationBroker(
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<Percolator.Infrastructure.Transport.InMemoryMailboxNotificationBroker>.Instance),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<Percolator.Infrastructure.Persistence.Repositories.SqliteRelayMailboxCapabilityStore>.Instance));

    protected override async Task<byte[]?> ReadStoredDrainTokenAsync(RelayDeviceAccountId account)
    {
        await using var db = _factory.CreateDbContext();
        var row = await db.RelayMailboxCapabilities
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.OwnerIdentityId == account.OwnerIdentityId.Value
                && c.DeviceId == account.DeviceId.Value);
        return row?.DrainToken;
    }

    protected override async Task<DateTimeOffset?> ReadStoredEnvelopeExpiryAsync(string queueId)
    {
        await using var db = _factory.CreateDbContext();
        var row = await db.RelayQueuedEnvelopes
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.QueueId == queueId);
        return row?.ExpiresAtUtc;
    }

    protected override async Task SetStoredEnvelopeExpiryAsync(string queueId, DateTimeOffset expiry)
    {
        await using var db = _factory.CreateDbContext();
        await db.RelayQueuedEnvelopes
            .Where(e => e.QueueId == queueId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.ExpiresAtUtc, expiry));
    }

    protected override Task ResetAsync()
    {
        _factory?.Dispose();
        _factory = new SqliteRelayTestDbFactory();
        return Task.CompletedTask;
    }
}

[TestFixture]
public sealed class PostgresRelayMailboxCapabilityStoreContractTests : RelayMailboxCapabilityStoreContractTests
{
    protected override Task<IRelayMailboxCapabilityStore> CreateStoreAsync() =>
        Task.FromResult<IRelayMailboxCapabilityStore>(
            new Infrastructure.Postgres.Persistence.Repositories.PostgresRelayMailboxCapabilityStore(
                PostgresFixture.ContextFactory,
                new SystemDateTimeProvider(),
                new Percolator.Infrastructure.Transport.InMemoryMailboxNotificationBroker(
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<Percolator.Infrastructure.Transport.InMemoryMailboxNotificationBroker>.Instance),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<Infrastructure.Postgres.Persistence.Repositories.PostgresRelayMailboxCapabilityStore>.Instance));

    protected override async Task<byte[]?> ReadStoredDrainTokenAsync(RelayDeviceAccountId account)
    {
        await using var db = await PostgresFixture.ContextFactory.CreateDbContextAsync();
        var row = await db.RelayMailboxCapabilities
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.OwnerIdentityId == account.OwnerIdentityId.Value
                && c.DeviceId == account.DeviceId.Value);
        return row?.DrainToken;
    }

    protected override async Task<DateTimeOffset?> ReadStoredEnvelopeExpiryAsync(string queueId)
    {
        await using var db = await PostgresFixture.ContextFactory.CreateDbContextAsync();
        var row = await db.RelayQueuedEnvelopes
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.QueueId == queueId);
        return row?.ExpiresAtUtc;
    }

    protected override async Task SetStoredEnvelopeExpiryAsync(string queueId, DateTimeOffset expiry)
    {
        await using var db = await PostgresFixture.ContextFactory.CreateDbContextAsync();
        await db.RelayQueuedEnvelopes
            .Where(e => e.QueueId == queueId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.ExpiresAtUtc, expiry));
    }

    protected override Task ResetAsync() => PostgresFixture.ResetAsync();
}
