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
using Percolator.Application.Connections.Events;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;
using Percolator.Infrastructure.Persistence.Workflows;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Tests.Fakes;
using Percolator.Infrastructure.Tests.Maintenance;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;
using ChannelId = Percolator.Domain.Channels.ValueObjects.ChannelId;
using DeviceId = Percolator.Domain.Identities.ValueObjects.DeviceId;

[TestFixture]
public sealed class SqliteRelayDeletionWorkflowTests
{
    private SqliteTestDb _testDb = null!;
    private FakeRelayMailboxCapabilityStore _capabilities = null!;
    private RecordingRelayAccountManagementClient _accountClient = null!;
    private FakeEventPublisher _events = null!;

    private readonly PublicIdentityId _persona = PublicIdentityId.New();
    private readonly PublicIdentityId _relay = PublicIdentityId.New();
    private readonly PublicIdentityId _otherRelay = PublicIdentityId.New();

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _capabilities = new FakeRelayMailboxCapabilityStore();
        _accountClient = new RecordingRelayAccountManagementClient();
        _events = new FakeEventPublisher();
    }

    private SqliteRelayDeletionWorkflow CreateWorkflow(RecordingRelayDirectory directory) =>
        new(
            _testDb.ContextFactory,
            directory,
            _capabilities,
            _accountClient,
            new EmptyIdentityKeyStore(),
            new SignalCryptoEngine(new CryptographyOptions()),
            _events,
            new FixedTimeProvider(),
            NullLogger<SqliteRelayDeletionWorkflow>.Instance);

    [TearDown]
    public void TearDown() => _testDb.Dispose();

    private RelayDirectoryEntry RemoteEntry(params PublicIdentityId[] linked) =>
        new(_relay, "Remote", RelayEndpoint.FromHostAndPort("relay.test", 5001), false,
            new List<PublicIdentityId>(linked));

    private RecordingRelayDirectory RemoteDirectoryWithTokens(RelayDirectoryEntry entry) =>
        new(entry)
        {
            Tokens = new MailboxTokenTriad(
                _persona, DeviceId.Primary,
                DeliveryToken.FromSpan(new byte[16]),
                DrainToken.GenerateRandom(),
                RegistrationId.GenerateRandom())
        };

    private async Task SeedRelayScopedStateAsync(Guid personaGuid, Guid relayGuid, Guid channelId)
    {
        _testDb.DbContext.RelayRegistrations.Add(new RelayRegistrationEntity
        {
            RelayIdentityId = relayGuid,
            Endpoint = "percolator://relay.test:5001",
            RelaySigningPublicKey = new byte[] { 1 },
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.ChatChannels.Add(new ChatChannelEntity
        {
            Id = channelId,
            Type = 0,
            Name = "dm",
            OwnerIdentityId = personaGuid,
            RemotePeerId = Guid.NewGuid(),
            RelayIdentityId = relayGuid,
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
            RelayIdentityId = relayGuid,
            RecordBytes = new byte[] { 1 },
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.PeerMailboxRouting.Add(new PeerMailboxRoutingEntity
        {
            OwnerIdentityId = personaGuid,
            PeerId = Guid.NewGuid(),
            RelayIdentityId = relayGuid,
            RelayEndpoint = "percolator://relay.test:5001",
            DeliveryToken = new byte[] { 1 },
            LastObservedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.PeerDeviceRegistrations.Add(new PeerDeviceRegistrationEntity
        {
            OwnerIdentityId = personaGuid,
            PeerIdentityId = Guid.NewGuid(),
            RelayIdentityId = relayGuid,
            DeviceId = 1,
            RegistrationId = 7
        });
        _testDb.DbContext.RelayMailboxBindings.Add(new RelayMailboxBindingEntity
        {
            RelayIdentityId = relayGuid,
            OwnerIdentityId = personaGuid,
            DeviceId = DeviceId.Primary.Value,
            RegistrationId = 1,
            RoutingToken = new byte[] { 1 },
            DrainToken = new byte[] { 2 },
            LinkedAtUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.VaultAuthCredentials.Add(new VaultAuthCredentialEntity
        {
            OwnerIdentityId = personaGuid,
            RelayIdentityId = relayGuid,
            Credential = new byte[] { 1 },
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        await _testDb.DbContext.SaveChangesAsync();
    }

    [Test]
    public async Task UnlinkPersona_RemoteRelay_ShredsRelayScopedState_AndDeletesRegistrationWhenUnbound()
    {
        var personaGuid = _persona.Value;
        var relayGuid = _relay.Value;
        var channelId = Guid.NewGuid();
        var directory = RemoteDirectoryWithTokens(RemoteEntry(_persona));
        var workflow = CreateWorkflow(directory);
        await SeedRelayScopedStateAsync(personaGuid, relayGuid, channelId);

        // A second binding on another relay must survive.
        _testDb.DbContext.RelayRegistrations.Add(new RelayRegistrationEntity
        {
            RelayIdentityId = _otherRelay.Value,
            Endpoint = "percolator://other.test:5001",
            RelaySigningPublicKey = new byte[] { 1 },
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.RelayMailboxBindings.Add(new RelayMailboxBindingEntity
        {
            RelayIdentityId = _otherRelay.Value,
            OwnerIdentityId = personaGuid,
            DeviceId = DeviceId.Primary.Value,
            RegistrationId = 1,
            RoutingToken = new byte[] { 3 },
            DrainToken = new byte[] { 4 },
            LinkedAtUtc = DateTimeOffset.UtcNow
        });
        await _testDb.DbContext.SaveChangesAsync();

        var result = await workflow.UnlinkPersonaFromRelayAsync(_persona, _relay, purgeOrDeleteMailbox: false);

        result.IsSuccess.Should().BeTrue();

        await using var db = _testDb.CreateNewContext();
        (await db.ChatChannels.CountAsync()).Should().Be(0);
        (await db.ChatMessages.CountAsync()).Should().Be(0);
        (await db.VaultRatchetSessions.CountAsync()).Should().Be(0);
        (await db.PeerMailboxRouting.CountAsync()).Should().Be(0);
        (await db.PeerDeviceRegistrations.CountAsync()).Should().Be(0);
        (await db.VaultAuthCredentials.CountAsync()).Should().Be(0);
        (await db.RelayMailboxBindings.CountAsync(b => b.RelayIdentityId == relayGuid)).Should().Be(0);
        (await db.RelayMailboxBindings.CountAsync(b => b.RelayIdentityId == _otherRelay.Value)).Should().Be(1,
            "bindings on other relays survive");

        directory.Unlinked.Should().ContainSingle(u =>
            u.RelayId == _relay && u.OwnerId == _persona && u.DeviceId == DeviceId.Primary);
        _accountClient.DeletedAccounts.Should().BeEmpty("no purge requested and the relay is remote");

        var unlinked = _events.PublishedEvents.Should().ContainSingle().Which.Should()
            .BeOfType<PersonaRelayUnlinkedEvent>().Which;
        unlinked.OwnerIdentityId.Should().Be(_persona);
        unlinked.RelayIdentityId.Should().Be(_relay);
        unlinked.RemovedChannelIds.Should().Contain(ChannelId.FromGuid(channelId));
    }

    [Test]
    public async Task UnlinkPersona_RemovesPersonaMemberRows_OnRelayHostedGroups()
    {
        var personaGuid = _persona.Value;
        var relayGuid = _relay.Value;
        var groupId = Guid.NewGuid();
        var workflow = CreateWorkflow(RemoteDirectoryWithTokens(RemoteEntry(_persona, _otherRelay)));

        _testDb.DbContext.ChatChannels.Add(new ChatChannelEntity
        {
            Id = groupId,
            Type = 1,
            Name = "group",
            RelayIdentityId = relayGuid,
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
        var otherMemberGuid = Guid.NewGuid();
        _testDb.DbContext.ChatChannelMembers.Add(new ChatChannelMemberEntity
        {
            ChannelId = groupId,
            MemberIdentityId = otherMemberGuid,
            Role = 1,
            MembershipStatus = 0
        });
        await _testDb.DbContext.SaveChangesAsync();

        var result = await workflow.UnlinkPersonaFromRelayAsync(_persona, _relay, purgeOrDeleteMailbox: false);

        result.IsSuccess.Should().BeTrue();

        await using var db = _testDb.CreateNewContext();
        (await db.ChatChannelMembers.CountAsync(m => m.MemberIdentityId == personaGuid)).Should().Be(0);
        (await db.ChatChannelMembers.CountAsync(m => m.MemberIdentityId == otherMemberGuid)).Should().Be(1,
            "other members keep their rows on the group");
        (await db.ChatChannels.CountAsync(c => c.Id == groupId)).Should().Be(1,
            "the group channel is not deleted — only the persona's member row is");
    }

    [Test]
    public async Task UnlinkPersona_LocalRelay_WithPurge_CallsCapabilityStore()
    {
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

        var workflow = CreateWorkflow(RemoteDirectoryWithTokens(new RelayDirectoryEntry(
            _relay, "Local", RelayEndpoint.FromHostAndPort("127.0.0.1", 5200), true,
            new List<PublicIdentityId> { _persona })));

        var result = await workflow.UnlinkPersonaFromRelayAsync(_persona, _relay, purgeOrDeleteMailbox: true);

        result.IsSuccess.Should().BeTrue();
        (await _capabilities.GetEnvelopesAsync(account)).Should().BeEmpty(
            "self-hosted mailbox purge is verifiable local deletion");
    }

    [Test]
    public async Task DeleteExchange_WhenBound_ReturnsFailure()
    {
        var relayGuid = _relay.Value;
        var workflow = CreateWorkflow(new RecordingRelayDirectory(RemoteEntry(_persona)));
        _testDb.DbContext.RelayRegistrations.Add(new RelayRegistrationEntity
        {
            RelayIdentityId = relayGuid,
            Endpoint = "percolator://relay.test:5001",
            RelaySigningPublicKey = new byte[] { 1 },
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.RelayMailboxBindings.Add(new RelayMailboxBindingEntity
        {
            RelayIdentityId = relayGuid,
            OwnerIdentityId = _persona.Value,
            DeviceId = DeviceId.Primary.Value,
            RegistrationId = 1,
            RoutingToken = new byte[] { 1 },
            DrainToken = new byte[] { 2 },
            LinkedAtUtc = DateTimeOffset.UtcNow
        });
        await _testDb.DbContext.SaveChangesAsync();

        var result = await workflow.DeleteExchangeRegistrationAsync(_relay);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("RELAY_IN_USE");
    }

    [Test]
    public async Task DeleteExchange_WhenUnbound_PurgesRelayScopedTables()
    {
        var relayGuid = _relay.Value;
        var workflow = CreateWorkflow(new RecordingRelayDirectory(RemoteEntry()));

        _testDb.DbContext.RelayRegistrations.Add(new RelayRegistrationEntity
        {
            RelayIdentityId = relayGuid,
            Endpoint = "percolator://relay.test:5001",
            RelaySigningPublicKey = new byte[] { 1 },
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.RelayLedgerEpochs.Add(new RelayLedgerEpochEntity
        {
            ChannelId = Guid.NewGuid(),
            RelayIdentityId = relayGuid,
            CurrentEpoch = 1,
            EncryptedTitle = new byte[] { 1 },
            EncryptedDisappearingTimer = new byte[] { 1 },
            ZkPublicParams = new byte[] { 1 },
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.IdentityProfiles.Add(new IdentityProfileEntity
        {
            Id = relayGuid,
            DisplayName = "Remote",
            Role = (int)IdentityRole.RelayHost,
            State = 0,
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.IdentitySettings.Add(new IdentitySettingsEntity
        {
            IdentityId = _relay.ToByteArray(),
            PreferredPort = 5001
        });
        await _testDb.DbContext.SaveChangesAsync();

        var result = await workflow.DeleteExchangeRegistrationAsync(_relay);

        result.IsSuccess.Should().BeTrue();

        await using var db = _testDb.CreateNewContext();
        (await db.RelayRegistrations.CountAsync()).Should().Be(0);
        (await db.RelayLedgerEpochs.CountAsync()).Should().Be(0);
        (await db.IdentityProfiles.CountAsync(p => p.Id == relayGuid)).Should().Be(0);
        (await db.IdentitySettings.CountAsync()).Should().Be(0,
            "the relay's launch-settings row must leave with the registration");
    }
}
