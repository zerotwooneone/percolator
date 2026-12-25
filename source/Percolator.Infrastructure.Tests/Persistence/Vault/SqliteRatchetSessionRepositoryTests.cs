namespace Percolator.Infrastructure.Tests.Persistence.Vault;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;

[TestFixture]
public class SqliteRatchetSessionRepositoryTests
{
    private static readonly RelayEndpoint Endpoint1 = RelayEndpoint.Parse("percolator://relay1.example.test:5001");
    private static readonly RelayEndpoint Endpoint2 = RelayEndpoint.Parse("percolator://relay2.example.test:5002");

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

    [Test]
    public async Task SaveAndLoad_PreservesKeysAndState()
    {
        // Arrange
        var ownerId = Domain.Identities.PublicIdentityId.New();
        var remoteId = Domain.Identities.PublicIdentityId.New();
        var ownerDevice = DeviceId.Primary;
        var remoteDevice = new DeviceId(2);

        byte[] rootKeyBytes = new byte[32];
        Array.Fill(rootKeyBytes, (byte)0x33);
        byte[] sendKeyBytes = new byte[32];
        Array.Fill(sendKeyBytes, (byte)0x44);

        var session = new DirectRatchetSession(
            ownerId,
            ownerDevice,
            remoteId,
            remoteDevice,
            ChainKey.FromSpan(rootKeyBytes),
            ChainKey.FromSpan(sendKeyBytes),
            receivingChainKey: null,
            remoteEphemeralPublicKey: null,
            localEphemeralPrivateKey: null,
            localEphemeralPublicKey: null,
            sendingCounter: 5,
            receivingCounter: 2);

        // Act - Save session
        await _repository.SaveSessionAsync(session, Endpoint1);

        // Assert - Direct raw DB inspection verifies root_key is stored directly as binary in SQLCipher store
        await using var cmd = _testDb.Connection.CreateCommand();
        cmd.CommandText = "SELECT root_key FROM vault_ratchet_sessions WHERE session_id = @sid;";
        cmd.Parameters.AddWithValue("@sid", session.Id.ToString());
        var rawBytes = (byte[]?)await cmd.ExecuteScalarAsync();

        rawBytes.Should().NotBeNull();
        rawBytes.Should().Equal(rootKeyBytes);

        // Act - Reload via repository
        var newRepo = new SqliteRatchetSessionRepository(_testDb.ContextFactory);
        var loaded = await newRepo.GetSessionAsync(ownerId, DeviceId.Primary, remoteId, remoteDevice, Endpoint1);

        // Assert - Reloaded roundtrip matches original session state
        loaded.Should().NotBeNull();
        loaded!.OwnerIdentityId.Should().Be(ownerId);
        loaded.RemotePeerId.Should().Be(remoteId);
        loaded.SendingCounter.Should().Be(5);
        loaded.ReceivingCounter.Should().Be(2);
        var snapshot = loaded.ExportSnapshot();
        snapshot.RootKeyBytes.Should().Equal(rootKeyBytes);
        snapshot.SendingChainKeyBytes.Should().Equal(sendKeyBytes);
    }

    [Test]
    public async Task SaveSessionAsync_SupersededSession_ReplacesPreviousSessionOnSameRouteWithoutUniqueConstraintViolation()
    {
        // Arrange
        var ownerId = Domain.Identities.PublicIdentityId.New();
        var remoteId = Domain.Identities.PublicIdentityId.New();
        var ownerDevice = DeviceId.Primary;
        var remoteDevice = new DeviceId(2);

        byte[] rootKeyBytes1 = new byte[32];
        Array.Fill(rootKeyBytes1, (byte)0x11);
        var session1 = new DirectRatchetSession(
            ownerId,
            ownerDevice,
            remoteId,
            remoteDevice,
            ChainKey.FromSpan(rootKeyBytes1),
            sendingChainKey: null,
            receivingChainKey: null,
            remoteEphemeralPublicKey: null,
            localEphemeralPrivateKey: null,
            localEphemeralPublicKey: null);

        await _repository.SaveSessionAsync(session1, Endpoint1);

        // Act - Create and save session2 on the identical route (same owner, ownerDevice, remote, remoteDevice)
        byte[] rootKeyBytes2 = new byte[32];
        Array.Fill(rootKeyBytes2, (byte)0x22);
        var session2 = new DirectRatchetSession(
            ownerId,
            ownerDevice,
            remoteId,
            remoteDevice,
            ChainKey.FromSpan(rootKeyBytes2),
            sendingChainKey: null,
            receivingChainKey: null,
            remoteEphemeralPublicKey: null,
            localEphemeralPrivateKey: null,
            localEphemeralPublicKey: null);

        // This must not throw SQLite UNIQUE constraint violation
        var act = async () => await _repository.SaveSessionAsync(session2, Endpoint1);
        await act.Should().NotThrowAsync();

        // Assert - Only session2 exists for this route
        var newRepo = new SqliteRatchetSessionRepository(_testDb.ContextFactory);
        var loaded = await newRepo.GetSessionAsync(ownerId, DeviceId.Primary, remoteId, remoteDevice, Endpoint1);

        loaded.Should().NotBeNull();
        loaded!.Id.Should().Be(session2.Id);
        loaded.ExportSnapshot().RootKeyBytes.Should().Equal(rootKeyBytes2);
    }

    [Test]
    public async Task SaveAndLoad_PreservesSkippedMessageKeys()
    {
        // Arrange: a session carrying skipped message keys for out-of-order delivery.
        var ownerId = Domain.Identities.PublicIdentityId.New();
        var remoteId = Domain.Identities.PublicIdentityId.New();
        var ownerDevice = DeviceId.Primary;
        var remoteDevice = new DeviceId(2);

        byte[] rootKeyBytes = new byte[32];
        Array.Fill(rootKeyBytes, (byte)0x55);
        byte[] remotePubBytes = new byte[32];
        Array.Fill(remotePubBytes, (byte)0x66);
        byte[] skippedKey1 = new byte[32];
        Array.Fill(skippedKey1, (byte)0x77);
        byte[] skippedKey2 = new byte[32];
        Array.Fill(skippedKey2, (byte)0x88);

        var skipped = new List<KeyValuePair<uint, MessageKey>>
        {
            new(3, MessageKey.FromSpan(skippedKey1)),
            new(17, MessageKey.FromSpan(skippedKey2))
        };

        var session = DirectRatchetSession.Rehydrate(
            ownerId,
            ownerDevice,
            remoteId,
            remoteDevice,
            ChainKey.FromSpan(rootKeyBytes),
            sendingChainKey: null,
            receivingChainKey: null,
            remoteEphemeralPublicKey: DhPublicKey.FromSpan(remotePubBytes),
            skippedKeys: skipped);

        // Act
        await _repository.SaveSessionAsync(session, Endpoint1);
        var newRepo = new SqliteRatchetSessionRepository(_testDb.ContextFactory);
        var loaded = await newRepo.GetSessionAsync(ownerId, ownerDevice, remoteId, remoteDevice, Endpoint1);

        // Assert
        loaded.Should().NotBeNull();
        var snapshot = loaded!.ExportSnapshot();
        snapshot.SkippedMessageKeys.Should().HaveCount(2);
        snapshot.SkippedMessageKeys[3].Should().Equal(skippedKey1);
        snapshot.SkippedMessageKeys[17].Should().Equal(skippedKey2);
    }

    [Test]
    public async Task SessionsOnSameRoute_AreIsolatedPerRelayEndpoint()
    {
        // Arrange: the identical owner/device/remote/device route exists on two relays.
        var ownerId = Domain.Identities.PublicIdentityId.New();
        var remoteId = Domain.Identities.PublicIdentityId.New();
        var ownerDevice = DeviceId.Primary;
        var remoteDevice = new DeviceId(2);

        byte[] rootKeyBytes1 = new byte[32];
        Array.Fill(rootKeyBytes1, (byte)0xA1);
        byte[] rootKeyBytes2 = new byte[32];
        Array.Fill(rootKeyBytes2, (byte)0xB2);

        var relay1Session = new DirectRatchetSession(
            ownerId,
            ownerDevice,
            remoteId,
            remoteDevice,
            ChainKey.FromSpan(rootKeyBytes1),
            sendingChainKey: null,
            receivingChainKey: null,
            remoteEphemeralPublicKey: null,
            localEphemeralPrivateKey: null,
            localEphemeralPublicKey: null);

        var relay2Session = new DirectRatchetSession(
            ownerId,
            ownerDevice,
            remoteId,
            remoteDevice,
            ChainKey.FromSpan(rootKeyBytes2),
            sendingChainKey: null,
            receivingChainKey: null,
            remoteEphemeralPublicKey: null,
            localEphemeralPrivateKey: null,
            localEphemeralPublicKey: null);

        // Act: save both sessions on the same route but different relay endpoints.
        await _repository.SaveSessionAsync(relay1Session, Endpoint1);
        var act = async () => await _repository.SaveSessionAsync(relay2Session, Endpoint2);

        // Assert: saving on relay2 must not evict or conflict with the relay1 session.
        await act.Should().NotThrowAsync("sessions are keyed by relay endpoint, so no supersession or unique violation may occur across relays");

        var loadedRelay1 = await _repository.GetSessionAsync(ownerId, ownerDevice, remoteId, remoteDevice, Endpoint1);
        var loadedRelay2 = await _repository.GetSessionAsync(ownerId, ownerDevice, remoteId, remoteDevice, Endpoint2);

        loadedRelay1.Should().NotBeNull();
        loadedRelay2.Should().NotBeNull();
        loadedRelay1!.Id.Should().Be(relay1Session.Id);
        loadedRelay2!.Id.Should().Be(relay2Session.Id);
        loadedRelay1.ExportSnapshot().RootKeyBytes.Should().Equal(rootKeyBytes1);
        loadedRelay2.ExportSnapshot().RootKeyBytes.Should().Equal(rootKeyBytes2);

        // A wrong-endpoint lookup must not leak the other relay's session.
        var crossEndpoint = RelayEndpoint.Parse("percolator://relay3.example.test:5003");
        (await _repository.GetSessionAsync(ownerId, ownerDevice, remoteId, remoteDevice, crossEndpoint))
            .Should().BeNull("no session was ever established on this relay");

        // Deletion is also relay-scoped: deleting relay1 leaves relay2 intact.
        await _repository.DeleteSessionAsync(ownerId, ownerDevice, remoteId, remoteDevice, Endpoint1);
        (await _repository.GetSessionAsync(ownerId, ownerDevice, remoteId, remoteDevice, Endpoint1)).Should().BeNull();
        (await _repository.GetSessionAsync(ownerId, ownerDevice, remoteId, remoteDevice, Endpoint2)).Should().NotBeNull();
    }
}
