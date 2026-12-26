namespace Percolator.Infrastructure.Tests.Persistence;

using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using Percolator.Application.Ingress;
using Percolator.Application.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

[TestFixture]
public sealed class SqlitePendingHandshakeRepositoryTests
{
    private SqliteTestDb _testDb = null!;
    private SqlitePendingHandshakeRepository _repo = null!;
    private PublicIdentityId _recipient;
    private PublicIdentityId _sender;
    private PublicIdentityId _relay;

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _repo = new SqlitePendingHandshakeRepository(_testDb.ContextFactory);
        _recipient = PublicIdentityId.New();
        _sender = PublicIdentityId.New();
        _relay = PublicIdentityId.New();
    }

    [TearDown]
    public void TearDown() => _testDb.Dispose();

    private static InboundHandshakeEnvelope Envelope(
        PublicIdentityId recipient,
        PublicIdentityId sender,
        PublicIdentityId relay,
        uint senderDeviceId,
        byte payloadFill,
        DateTimeOffset receivedAtUtc) =>
        new(
            RecipientIdentityId: recipient,
            SenderIdentityId: sender,
            SenderDeviceId: new DeviceId(senderDeviceId),
            SenderIdentityKey: IdentityKey.FromSpan(new byte[32]),
            SenderEphemeralKey: DhPublicKey.FromSpan(new byte[32]),
            SignedPreKeyId: 1,
            OneTimePreKeyId: null,
            PqPreKeyId: PqPreKeyId.First,
            PqKemCiphertext: PqKemCiphertextBytes.FromBytesOwned(new byte[1569]),
            EncryptedPayload: new byte[] { payloadFill },
            ReceivedAtUtc: receivedAtUtc,
            SenderRegistrationId: new RegistrationId(1u))
        {
            RelayIdentityId = relay
        };

    [Test]
    public async Task Save_TwoDevicesOfSameSender_BothPersist_AndReturnInReceiveOrder()
    {
        var now = DateTimeOffset.UtcNow;
        await _repo.SavePendingHandshakeAsync(_recipient, _sender,
            Envelope(_recipient, _sender, _relay, senderDeviceId: 1, payloadFill: 0x01, receivedAtUtc: now));
        await _repo.SavePendingHandshakeAsync(_recipient, _sender,
            Envelope(_recipient, _sender, _relay, senderDeviceId: 2, payloadFill: 0x02, receivedAtUtc: now.AddSeconds(1)));

        var envelopes = await _repo.GetPendingHandshakesAsync(_recipient, _sender);

        envelopes.Should().HaveCount(2);
        envelopes[0].SenderDeviceId.Value.Should().Be(1);
        envelopes[1].SenderDeviceId.Value.Should().Be(2);
        envelopes[0].EncryptedPayload.ToArray().Should().Equal(0x01);
        envelopes[1].EncryptedPayload.ToArray().Should().Equal(0x02);
    }

    [Test]
    public async Task Save_SameSenderAcrossRelays_BothPersist()
    {
        var relayB = PublicIdentityId.New();
        var now = DateTimeOffset.UtcNow;
        await _repo.SavePendingHandshakeAsync(_recipient, _sender,
            Envelope(_recipient, _sender, _relay, 1, 0x01, now));
        await _repo.SavePendingHandshakeAsync(_recipient, _sender,
            Envelope(_recipient, _sender, relayB, 1, 0x02, now.AddSeconds(1)));

        var envelopes = await _repo.GetPendingHandshakesAsync(_recipient, _sender);

        envelopes.Should().HaveCount(2);
        envelopes.Select(e => e.RelayIdentityId).Should().BeEquivalentTo(
            new PublicIdentityId?[] { _relay, relayB });
    }

    [Test]
    public async Task Save_SameFourPartKey_UpdatesExistingRow()
    {
        var now = DateTimeOffset.UtcNow;
        await _repo.SavePendingHandshakeAsync(_recipient, _sender,
            Envelope(_recipient, _sender, _relay, 1, 0x01, now));
        await _repo.SavePendingHandshakeAsync(_recipient, _sender,
            Envelope(_recipient, _sender, _relay, 1, 0x02, now.AddSeconds(1)));

        var envelopes = await _repo.GetPendingHandshakesAsync(_recipient, _sender);

        envelopes.Should().ContainSingle();
        envelopes[0].EncryptedPayload.ToArray().Should().Equal(0x02);
    }

    [Test]
    public async Task Save_SixthDistinctDevice_EvictsOldestRow()
    {
        var now = DateTimeOffset.UtcNow;
        for (uint device = 1; device <= IPendingHandshakeRepository.MaxPendingHandshakesPerSender; device++)
        {
            await _repo.SavePendingHandshakeAsync(_recipient, _sender,
                Envelope(_recipient, _sender, _relay, device, (byte)device, now.AddSeconds(device)));
        }

        // A 6th distinct device from the same unapproved sender evicts the oldest row.
        await _repo.SavePendingHandshakeAsync(_recipient, _sender,
            Envelope(_recipient, _sender, _relay, 6, 0x06, now.AddSeconds(6)));

        var envelopes = await _repo.GetPendingHandshakesAsync(_recipient, _sender);

        envelopes.Should().HaveCount(IPendingHandshakeRepository.MaxPendingHandshakesPerSender);
        envelopes.Select(e => e.SenderDeviceId.Value).Should().Equal(2u, 3u, 4u, 5u, 6u);
    }

    [Test]
    public async Task Save_EvictionCountsAcrossRelays()
    {
        var now = DateTimeOffset.UtcNow;
        // Five rows for the same (recipient, sender) pair spread over three relays.
        var relays = new[] { _relay, PublicIdentityId.New(), PublicIdentityId.New() };
        for (uint device = 1; device <= IPendingHandshakeRepository.MaxPendingHandshakesPerSender; device++)
        {
            await _repo.SavePendingHandshakeAsync(_recipient, _sender,
                Envelope(_recipient, _sender, relays[device % 3], device, (byte)device, now.AddSeconds(device)));
        }

        await _repo.SavePendingHandshakeAsync(_recipient, _sender,
            Envelope(_recipient, _sender, _relay, 6, 0x06, now.AddSeconds(6)));

        var envelopes = await _repo.GetPendingHandshakesAsync(_recipient, _sender);

        envelopes.Should().HaveCount(IPendingHandshakeRepository.MaxPendingHandshakesPerSender);
        envelopes.Should().NotContain(e => e.SenderDeviceId.Value == 1u,
            "the oldest row is evicted regardless of which relay it arrived via");
    }

    [Test]
    public async Task Delete_RemovesAllRowsForPair()
    {
        var now = DateTimeOffset.UtcNow;
        await _repo.SavePendingHandshakeAsync(_recipient, _sender,
            Envelope(_recipient, _sender, _relay, 1, 0x01, now));
        await _repo.SavePendingHandshakeAsync(_recipient, _sender,
            Envelope(_recipient, _sender, _relay, 2, 0x02, now.AddSeconds(1)));

        await _repo.DeletePendingHandshakesAsync(_recipient, _sender);

        (await _repo.GetPendingHandshakesAsync(_recipient, _sender)).Should().BeEmpty();
        using var db = _testDb.CreateNewContext();
        (await db.VaultPendingHandshakes.CountAsync()).Should().Be(0);
    }

    [Test]
    public async Task Get_NoRows_ReturnsEmpty()
    {
        var envelopes = await _repo.GetPendingHandshakesAsync(_recipient, _sender);

        envelopes.Should().BeEmpty();
    }

    [Test]
    public async Task Get_FiltersToRecipientSenderPair()
    {
        var otherSender = PublicIdentityId.New();
        var now = DateTimeOffset.UtcNow;
        await _repo.SavePendingHandshakeAsync(_recipient, _sender,
            Envelope(_recipient, _sender, _relay, 1, 0x01, now));
        await _repo.SavePendingHandshakeAsync(_recipient, otherSender,
            Envelope(_recipient, otherSender, _relay, 1, 0x02, now.AddSeconds(1)));

        var envelopes = await _repo.GetPendingHandshakesAsync(_recipient, _sender);

        envelopes.Should().ContainSingle();
        envelopes[0].SenderIdentityId.Should().Be(_sender);
    }
}
