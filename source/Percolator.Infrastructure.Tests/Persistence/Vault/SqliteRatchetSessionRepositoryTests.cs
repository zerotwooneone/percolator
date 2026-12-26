namespace Percolator.Infrastructure.Tests.Persistence.Vault;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

[TestFixture]
public class SqliteRatchetSessionRepositoryTests
{
    private SqliteTestDb _testDb = null!;
    private SqliteRatchetSessionRepository _repository = null!;

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _repository = new SqliteRatchetSessionRepository(_testDb.ContextFactory);
    }

    [TearDown]
    public void TearDown()
    {
        _testDb.Dispose();
    }

    private static IdentityKey Ik(byte fill) => IdentityKey.FromSpan(Enumerable.Repeat(fill, 32).ToArray());
    private static DhPublicKey Pub(byte fill) => DhPublicKey.FromSpan(Enumerable.Repeat(fill, 32).ToArray());

    private static DirectRatchetSession CreateSession(
        PublicIdentityId ownerId,
        DeviceId ownerDevice,
        PublicIdentityId remoteId,
        DeviceId remoteDevice,
        byte baseKeyFill,
        RatchetSessionOrigin origin = RatchetSessionOrigin.LocalNew,
        byte[]? sendingChainKey = null,
        uint sendingCounter = 0,
        IReadOnlyList<ReceiverChainSnapshot>? receiverChains = null)
    {
        var snapshot = new DirectRatchetSessionSnapshot(
            Enumerable.Repeat((byte)0x33, 32).ToArray(),
            0,
            sendingChainKey != null
                ? new SenderChainSnapshot(Pub(0x55), Enumerable.Repeat((byte)0x66, 32).ToArray(), sendingChainKey, sendingCounter)
                : null,
            receiverChains ?? [],
            Ik(0xA1),
            Ik(0xB1),
            Pub(baseKeyFill),
            origin,
            PendingPreKey: null);

        return DirectRatchetSession.Rehydrate(ownerId, ownerDevice, remoteId, remoteDevice, snapshot);
    }

    [Test]
    public async Task SaveAndLoad_SingleRow_RoundTripsRecordState()
    {
        var ownerId = PublicIdentityId.New();
        var remoteId = PublicIdentityId.New();
        var relayId = PublicIdentityId.New();
        var ownerDevice = DeviceId.Primary;
        var remoteDevice = new DeviceId(2);

        var skipped = new List<SkippedMessageKeySnapshot>
        {
            new(3, Enumerable.Repeat((byte)0x77, 32).ToArray()),
            new(17, Enumerable.Repeat((byte)0x88, 32).ToArray())
        };
        var receiverChains = new List<ReceiverChainSnapshot>
        {
            new(Pub(0x10), Enumerable.Repeat((byte)0x44, 32).ToArray(), 2, skipped)
        };

        var record = new DirectRatchetSessionRecord(ownerId, ownerDevice, remoteId, remoteDevice, relayId);
        record.InstallLocalInitiation(CreateSession(
            ownerId, ownerDevice, remoteId, remoteDevice, 0x10,
            sendingChainKey: Enumerable.Repeat((byte)0x44, 32).ToArray(),
            sendingCounter: 5,
            receiverChains: receiverChains));
        record.CommitPeerInitiation(
            CreateSession(ownerId, ownerDevice, remoteId, remoteDevice, 0x20, RatchetSessionOrigin.Remote),
            NewSessionPlacement.Archived);

        await _repository.SaveRecordAsync(record);

        // Single atomic row for the 5-tuple.
        await using (var countCmd = _testDb.Connection.CreateCommand())
        {
            countCmd.CommandText = "SELECT COUNT(*) FROM vault_ratchet_sessions;";
            (await countCmd.ExecuteScalarAsync()).Should().Be(1L);
        }

        var newRepo = new SqliteRatchetSessionRepository(_testDb.ContextFactory);
        var loaded = await newRepo.GetRecordAsync(ownerId, ownerDevice, remoteId, remoteDevice, relayId);

        loaded.Should().NotBeNull();
        loaded!.OwnerIdentityId.Should().Be(ownerId);
        loaded.RemotePeerId.Should().Be(remoteId);
        loaded.RelayIdentityId.Should().Be(relayId);
        loaded.ActiveSession.Should().NotBeNull();
        loaded.ActiveSession!.Origin.Should().Be(RatchetSessionOrigin.LocalNew);
        loaded.ActiveSession.SendingCounter.Should().Be(5);
        loaded.ActiveSession.ReceivingCounter.Should().Be(2);
        loaded.ActiveSession.SkippedKeyCount.Should().Be(2);

        var snapshot = loaded.ActiveSession.ExportSnapshot();
        snapshot.SendingChain!.ChainKeyBytes.Should().Equal(Enumerable.Repeat((byte)0x44, 32).ToArray());
        snapshot.ReceiverChains.Should().HaveCount(1);
        snapshot.ReceiverChains[0].SkippedMessageKeys.Should().HaveCount(2);
        snapshot.InitiatorBaseKey.Should().Be(Pub(0x10));

        loaded.ArchivedSessions.Should().ContainSingle();
        loaded.ArchivedSessions[0].Origin.Should().Be(RatchetSessionOrigin.Remote);
        loaded.ArchivedSessions[0].InitiatorBaseKey.Should().Be(Pub(0x20));
    }

    [Test]
    public async Task SaveRecord_SameTuple_OverwritesTheSingleRow()
    {
        var ownerId = PublicIdentityId.New();
        var remoteId = PublicIdentityId.New();
        var relayId = PublicIdentityId.New();

        var record = new DirectRatchetSessionRecord(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), relayId);
        record.InstallLocalInitiation(CreateSession(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), 0x10));
        await _repository.SaveRecordAsync(record);

        record.ArchiveCurrentActiveSession();
        record.InstallLocalInitiation(CreateSession(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), 0x30));
        await _repository.SaveRecordAsync(record);

        await using var cmd = _testDb.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM vault_ratchet_sessions;";
        (await cmd.ExecuteScalarAsync()).Should().Be(1L, "a 5-tuple owns exactly one atomic row");

        var loaded = await _repository.GetRecordAsync(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), relayId);
        loaded!.ActiveSession!.InitiatorBaseKey.Should().Be(Pub(0x30));
        loaded.ArchivedSessions.Should().ContainSingle().Which.InitiatorBaseKey.Should().Be(Pub(0x10));
    }

    [Test]
    public async Task Records_AreIsolatedPerRelayIdentity()
    {
        var ownerId = PublicIdentityId.New();
        var remoteId = PublicIdentityId.New();
        var relay1 = PublicIdentityId.New();
        var relay2 = PublicIdentityId.New();

        var record1 = new DirectRatchetSessionRecord(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), relay1);
        record1.InstallLocalInitiation(CreateSession(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), 0x10));
        var record2 = new DirectRatchetSessionRecord(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), relay2);
        record2.InstallLocalInitiation(CreateSession(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), 0x20));

        await _repository.SaveRecordAsync(record1);
        await _repository.SaveRecordAsync(record2);

        var loaded1 = await _repository.GetRecordAsync(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), relay1);
        var loaded2 = await _repository.GetRecordAsync(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), relay2);

        loaded1!.ActiveSession!.InitiatorBaseKey.Should().Be(Pub(0x10));
        loaded2!.ActiveSession!.InitiatorBaseKey.Should().Be(Pub(0x20));

        var crossRelay = PublicIdentityId.New();
        (await _repository.GetRecordAsync(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), crossRelay))
            .Should().BeNull("no record was ever established on this relay");

        // Deletion is also relay-scoped: deleting relay1 leaves relay2 intact.
        await _repository.DeleteRecordAsync(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), relay1);
        (await _repository.GetRecordAsync(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), relay1)).Should().BeNull();
        (await _repository.GetRecordAsync(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), relay2)).Should().NotBeNull();
    }

    [Test]
    public async Task DeleteRecord_RemovesTheRow()
    {
        var ownerId = PublicIdentityId.New();
        var remoteId = PublicIdentityId.New();
        var relayId = PublicIdentityId.New();

        var record = new DirectRatchetSessionRecord(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), relayId);
        record.InstallLocalInitiation(CreateSession(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), 0x10));
        await _repository.SaveRecordAsync(record);

        await _repository.DeleteRecordAsync(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), relayId);

        (await _repository.GetRecordAsync(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), relayId)).Should().BeNull();

        await using var cmd = _testDb.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM vault_ratchet_sessions;";
        (await cmd.ExecuteScalarAsync()).Should().Be(0L);
    }

    [Test]
    public async Task GetActiveSession_ReturnsOnlyTheActiveSession()
    {
        var ownerId = PublicIdentityId.New();
        var remoteId = PublicIdentityId.New();
        var relayId = PublicIdentityId.New();

        var record = new DirectRatchetSessionRecord(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), relayId);
        record.InstallLocalInitiation(CreateSession(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), 0x10));
        var active = CreateSession(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), 0x20);
        record.InstallLocalInitiation(active);
        await _repository.SaveRecordAsync(record);

        var loadedActive = (await _repository.GetRecordAsync(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), relayId))?.ActiveSession;

        loadedActive.Should().NotBeNull();
        loadedActive!.InitiatorBaseKey.Should().Be(Pub(0x20));
        (await _repository.HasActiveSessionAsync(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), relayId)).Should().BeTrue();
    }

    [Test]
    public async Task SaveRecord_ZeroizedRecord_RoundTripsWithoutKeyMaterial()
    {
        var ownerId = PublicIdentityId.New();
        var remoteId = PublicIdentityId.New();
        var relayId = PublicIdentityId.New();

        var record = new DirectRatchetSessionRecord(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), relayId);
        var session = CreateSession(
            ownerId, DeviceId.Primary, remoteId, new DeviceId(2), 0x10,
            sendingChainKey: Enumerable.Repeat((byte)0x44, 32).ToArray(),
            sendingCounter: 2,
            receiverChains: [new ReceiverChainSnapshot(Pub(0x10), Enumerable.Repeat((byte)0x44, 32).ToArray(), 1,
                [new SkippedMessageKeySnapshot(0, Enumerable.Repeat((byte)0x77, 32).ToArray())])]);
        record.InstallLocalInitiation(session);
        await _repository.SaveRecordAsync(record);

        // Zeroize then persist — the stored blob must carry no key material.
        record.Zeroize();
        await _repository.SaveRecordAsync(record);

        var loaded = await _repository.GetRecordAsync(ownerId, DeviceId.Primary, remoteId, new DeviceId(2), relayId);
        loaded.Should().NotBeNull();
        loaded!.ActiveSession.Should().BeNull("the zeroized record persisted no active session");
        loaded.ArchivedSessions.Should().BeEmpty();
    }
}
