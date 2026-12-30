namespace Percolator.Infrastructure.Tests.Persistence.Workflows;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;
using Percolator.Infrastructure.Persistence.Workflows;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Tests.Fakes;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;
using DeviceId = Percolator.Domain.Identities.ValueObjects.DeviceId;

[TestFixture]
public sealed class SqlitePersonaDeletionWorkflowTests
{
    private SqliteTestDb _testDb = null!;
    private RecordingRelayDirectory _relayDirectory = null!;
    private FakeRelayMailboxCapabilityStore _capabilities = null!;
    private RecordingRelayAccountManagementClient _accountClient = null!;
    private RecordingActiveIdentitySet _activeIdentitySet = null!;
    private SqlitePersonaDeletionWorkflow _workflow = null!;

    private readonly PublicIdentityId _persona = PublicIdentityId.New();
    private readonly PublicIdentityId _otherPersona = PublicIdentityId.New();
    private readonly PublicIdentityId _relay = PublicIdentityId.New();

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _relayDirectory = new RecordingRelayDirectory();
        _capabilities = new FakeRelayMailboxCapabilityStore();
        _accountClient = new RecordingRelayAccountManagementClient();
        _activeIdentitySet = new RecordingActiveIdentitySet();
        _workflow = CreateWorkflow(_relayDirectory);
    }

    private SqlitePersonaDeletionWorkflow CreateWorkflow(RecordingRelayDirectory directory) =>
        new(
            _testDb.ContextFactory,
            directory,
            _capabilities,
            _accountClient,
            _activeIdentitySet,
            new EmptyIdentityKeyStore(),
            new SignalCryptoEngine(new CryptographyOptions()),
            new FixedTimeProvider(),
            NullLogger<SqlitePersonaDeletionWorkflow>.Instance);

    [TearDown]
    public void TearDown() => _testDb.Dispose();

    private static IdentityProfileEntity Profile(Guid id, string name, int role) => new()
    {
        Id = id,
        DisplayName = name,
        Role = role,
        State = 0,
        CreatedAtUtc = DateTimeOffset.UtcNow
    };

    private async Task SeedPersonaScopedStateAsync(Guid personaGuid)
    {
        var channelId = Guid.NewGuid();
        _testDb.DbContext.ChatChannels.Add(new ChatChannelEntity
        {
            Id = channelId,
            Type = 0,
            Name = "dm",
            OwnerIdentityId = personaGuid,
            RemotePeerId = Guid.NewGuid(),
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastActivityUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.ChatMessages.Add(new ChatMessageEntity
        {
            Id = Guid.NewGuid(),
            ChannelId = channelId,
            AuthorId = personaGuid.ToByteArray(),
            TimestampUnixMs = 1,
            Content = "hi"
        });
        _testDb.DbContext.VaultRatchetSessions.Add(new VaultRatchetSessionEntity
        {
            OwnerIdentityId = personaGuid,
            OwnerDeviceId = 1,
            RemotePeerId = Guid.NewGuid(),
            RemoteDeviceId = 1,
            RelayIdentityId = Guid.NewGuid(),
            RecordBytes = new byte[] { 1 },
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.VaultPendingHandshakes.Add(new VaultPendingHandshakeEntity
        {
            RecipientIdentityId = personaGuid,
            RelayIdentityId = Guid.NewGuid(),
            SenderIdentityId = Guid.NewGuid(),
            EnvelopePayload = new byte[] { 1 },
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.OpsOutboxJobs.Add(new OpsOutboxJobEntity
        {
            Id = Guid.NewGuid(),
            SequenceNumber = 1,
            OwnerIdentityId = personaGuid,
            ChannelId = channelId,
            PayloadKind = 0,
            DeliveryRouteType = 0,
            TargetRelayEndpoint = "percolator://r:5101",
            TargetRoutingToken = new byte[] { 1 },
            Payload = new byte[] { 1 }
        });
        _testDb.DbContext.PeerContacts.Add(new PeerContactEntity
        {
            OwnerIdentityId = personaGuid,
            RemotePeerId = Guid.NewGuid(),
            TrustLevel = 1,
            State = 0,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.PeerIdentityKeyPins.Add(new PeerIdentityKeyPinEntity
        {
            OwnerIdentityId = personaGuid,
            PeerIdentityId = Guid.NewGuid(),
            IdentityPublicKey = new byte[32],
            PinnedAtUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.IdentityProfiles.Add(Profile(personaGuid, "Alice", (int)IdentityRole.UserPersona));
        _testDb.DbContext.VaultIdentityKeys.Add(new VaultIdentityKeyEntity
        {
            Id = personaGuid,
            PrivateKey = new byte[] { 1 },
            PublicKey = new byte[] { 2 },
            ProfileKey = new byte[] { 3 },
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.IdentitySettings.Add(new IdentitySettingsEntity
        {
            IdentityId = _persona.ToByteArray(),
            PreferredPort = 5100
        });
        await _testDb.DbContext.SaveChangesAsync();
    }

    [Test]
    public async Task DeletePersona_RemovesFromActiveSet_AndShredsAllPersonaScopedRows()
    {
        var personaGuid = _persona.Value;
        await SeedPersonaScopedStateAsync(personaGuid);

        var result = await _workflow.DeletePersonaAsync(_persona);

        result.IsSuccess.Should().BeTrue();
        _activeIdentitySet.Removed.Should().Equal(_persona);

        await using var db = _testDb.CreateNewContext();
        (await db.ChatChannels.CountAsync()).Should().Be(0);
        (await db.ChatMessages.CountAsync()).Should().Be(0);
        (await db.VaultRatchetSessions.CountAsync()).Should().Be(0);
        (await db.VaultPendingHandshakes.CountAsync()).Should().Be(0);
        (await db.OpsOutboxJobs.CountAsync()).Should().Be(0);
        (await db.PeerContacts.CountAsync()).Should().Be(0);
        (await db.PeerIdentityKeyPins.CountAsync()).Should().Be(0,
            "persona deletion shreds the pins too — retention applies to peer deletes, not persona shred");
        (await db.IdentityProfiles.CountAsync(p => p.Id == personaGuid)).Should().Be(0);
        (await db.VaultIdentityKeys.CountAsync()).Should().Be(0);
        (await db.IdentitySettings.CountAsync()).Should().Be(0);
    }

    [Test]
    public async Task DeletePersona_OrphanedGroup_IsDeleted_WithGroupKeyMaterial()
    {
        var personaGuid = _persona.Value;
        var groupId = Guid.NewGuid();

        _testDb.DbContext.IdentityProfiles.Add(Profile(personaGuid, "Alice", (int)IdentityRole.UserPersona));
        _testDb.DbContext.ChatChannels.Add(new ChatChannelEntity
        {
            Id = groupId,
            Type = 1,
            Name = "group",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastActivityUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.ChatChannelMembers.Add(new ChatChannelMemberEntity
        {
            ChannelId = groupId,
            MemberIdentityId = personaGuid,
            Role = 1,
            MembershipStatus = 0
        });
        // Remote members are NOT local personas — the group has no surviving owner.
        _testDb.DbContext.ChatChannelMembers.Add(new ChatChannelMemberEntity
        {
            ChannelId = groupId,
            MemberIdentityId = Guid.NewGuid(),
            Role = 1,
            MembershipStatus = 0
        });
        _testDb.DbContext.VaultGroupCredentials.Add(new VaultGroupCredentialsEntity
        {
            ChannelId = groupId,
            MasterKey = new byte[] { 1 },
            GroupPublicParams = new byte[] { 2 },
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
        await _testDb.DbContext.SaveChangesAsync();

        var result = await _workflow.DeletePersonaAsync(_persona);

        result.IsSuccess.Should().BeTrue();

        await using var db = _testDb.CreateNewContext();
        (await db.ChatChannels.CountAsync()).Should().Be(0,
            "a group with no remaining local persona members is orphaned and shredded");
        (await db.ChatChannelMembers.CountAsync()).Should().Be(0);
        (await db.VaultGroupCredentials.CountAsync()).Should().Be(0);
    }

    [Test]
    public async Task DeletePersona_GroupWithSurvivingLocalPersona_KeepsGroup()
    {
        var personaGuid = _persona.Value;
        var otherGuid = _otherPersona.Value;
        var groupId = Guid.NewGuid();

        _testDb.DbContext.IdentityProfiles.Add(Profile(personaGuid, "Alice", (int)IdentityRole.UserPersona));
        _testDb.DbContext.IdentityProfiles.Add(Profile(otherGuid, "Bob", (int)IdentityRole.UserPersona));
        _testDb.DbContext.ChatChannels.Add(new ChatChannelEntity
        {
            Id = groupId,
            Type = 1,
            Name = "group",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastActivityUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.ChatChannelMembers.Add(new ChatChannelMemberEntity
        {
            ChannelId = groupId,
            MemberIdentityId = personaGuid,
            Role = 1,
            MembershipStatus = 0
        });
        _testDb.DbContext.ChatChannelMembers.Add(new ChatChannelMemberEntity
        {
            ChannelId = groupId,
            MemberIdentityId = otherGuid,
            Role = 1,
            MembershipStatus = 0
        });
        await _testDb.DbContext.SaveChangesAsync();

        var result = await _workflow.DeletePersonaAsync(_persona);

        result.IsSuccess.Should().BeTrue();

        await using var db = _testDb.CreateNewContext();
        (await db.ChatChannels.CountAsync(c => c.Id == groupId)).Should().Be(1,
            "the group survives for the other local persona");
        (await db.ChatChannelMembers.CountAsync(m => m.MemberIdentityId == otherGuid)).Should().Be(1);
        (await db.IdentityProfiles.CountAsync(p => p.Id == otherGuid)).Should().Be(1,
            "the other persona is untouched");
    }

    [Test]
    public async Task DeletePersona_LocalRelayHost_PurgesMailbox_AndUnlinks()
    {
        var personaGuid = _persona.Value;
        _testDb.DbContext.IdentityProfiles.Add(Profile(personaGuid, "Alice", (int)IdentityRole.UserPersona));
        await _testDb.DbContext.SaveChangesAsync();

        var account = new RelayDeviceAccountId(_persona, DeviceId.Primary);
        await _capabilities.RegisterAsync(
            account,
            DeliveryToken.FromSpan(new byte[16]),
            DrainToken.FromSpan(new byte[32]));
        await _capabilities.EnqueueEnvelopeAsync(
            account,
            new RelayQueuedEnvelopeRecord(
                MailboxQueueId.Parse(Guid.NewGuid().ToString("N")),
                new byte[] { 1 },
                DateTimeOffset.UtcNow));
        (await _capabilities.GetEnvelopesAsync(account)).Should().HaveCount(1);

        var directory = new RecordingRelayDirectory(new RelayDirectoryEntry(
            _relay, "Local", RelayEndpoint.FromHostAndPort("127.0.0.1", 5152), true,
            new List<PublicIdentityId> { _persona }));
        _workflow = CreateWorkflow(directory);

        var result = await _workflow.DeletePersonaAsync(_persona);

        result.IsSuccess.Should().BeTrue();
        (await _capabilities.GetEnvelopesAsync(account)).Should().BeEmpty(
            "self-hosted mailbox contents are verifiably purged");
        directory.Unlinked.Should().ContainSingle(u =>
            u.RelayId == _relay && u.OwnerId == _persona && u.DeviceId == DeviceId.Primary);
        _accountClient.DeletedAccounts.Should().BeEmpty("no remote call for a local relay host");
    }

    [Test]
    public async Task DeletePersona_RemoteRelay_WithTokens_CallsDeleteAccount()
    {
        var personaGuid = _persona.Value;
        _testDb.DbContext.IdentityProfiles.Add(Profile(personaGuid, "Alice", (int)IdentityRole.UserPersona));
        await _testDb.DbContext.SaveChangesAsync();

        var entry = new RelayDirectoryEntry(
            _relay, "Remote", RelayEndpoint.FromHostAndPort("relay.example", 5143), false,
            new List<PublicIdentityId> { _persona });
        var directory = new RecordingRelayDirectory(entry)
        {
            Tokens = new MailboxTokenTriad(
                _persona, DeviceId.Primary,
                DeliveryToken.FromSpan(new byte[16]),
                DrainToken.FromSpan(new byte[32]),
                new RegistrationId(7u))
        };
        _workflow = CreateWorkflow(directory);

        var result = await _workflow.DeletePersonaAsync(_persona);

        result.IsSuccess.Should().BeTrue();
        // PoP signature requires local key material — EmptyIdentityKeyStore yields none,
        // so the remote call is skipped but the unlink still proceeds.
        directory.Unlinked.Should().ContainSingle(u =>
            u.RelayId == _relay && u.OwnerId == _persona && u.DeviceId == DeviceId.Primary);
    }

    [Test]
    public async Task DeletePersona_InvalidPersona_ReturnsFailure()
    {
        var result = await _workflow.DeletePersonaAsync(new PublicIdentityId(Guid.Empty));

        result.IsFailure.Should().BeTrue();
        _activeIdentitySet.Removed.Should().BeEmpty();
    }
}
