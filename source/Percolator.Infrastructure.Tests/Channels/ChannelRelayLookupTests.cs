namespace Percolator.Infrastructure.Tests.Channels;

using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Channels;
using Percolator.Infrastructure.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

[TestFixture]
public sealed class ChannelRelayLookupTests
{
    private readonly IDateTimeProvider _timeProvider = new SystemDateTimeProvider();
    private InMemoryChannelRepositoryStub _channelRepository = null!;
    private InMemoryRelayRegistrationRepositoryStub _registrationRepository = null!;
    private ChannelRelayLookup _lookup = null!;

    [SetUp]
    public void SetUp()
    {
        _channelRepository = new InMemoryChannelRepositoryStub();
        _registrationRepository = new InMemoryRelayRegistrationRepositoryStub();
        _lookup = new ChannelRelayLookup(_channelRepository, _registrationRepository);
    }

    [Test]
    public async Task ResolveRelayAsync_DirectChannel_WithAnchoredRegistration_ReturnsRegistrationEndpoint()
    {
        var anchored = await SeedRegistrationAsync("anchor.test.local:5101");
        var channel = DirectChannel.Create(
            ChannelId.New(), PublicIdentityId.New(), PublicIdentityId.New(), _timeProvider,
            relayEndpoint: RelayEndpoint.Create("stale-hint.test.local:5102").Value,
            relayIdentityId: anchored.Id).Value!;
        await _channelRepository.SaveDirectAsync(channel);

        var result = await _lookup.ResolveRelayAsync(channel.Id);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(anchored.Endpoint);
    }

    [Test]
    public async Task ResolveRelayAsync_DirectChannel_AnchoredRegistrationMoved_ReturnsFreshestEndpoint()
    {
        var anchored = await SeedRegistrationAsync("old.test.local:5101");
        anchored.UpdateEndpoint(RelayEndpoint.Create("new.test.local:5103").Value!);
        await _registrationRepository.SaveAsync(anchored);
        var channel = DirectChannel.Create(
            ChannelId.New(), PublicIdentityId.New(), PublicIdentityId.New(), _timeProvider,
            relayEndpoint: RelayEndpoint.Create("stale-hint.test.local:5102").Value,
            relayIdentityId: anchored.Id).Value!;
        await _channelRepository.SaveDirectAsync(channel);

        var result = await _lookup.ResolveRelayAsync(channel.Id);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(RelayEndpoint.Create("new.test.local:5103").Value);
    }

    [Test]
    public async Task ResolveRelayAsync_DirectChannel_AnchorWithoutRegistration_FallsBackToHint()
    {
        var hint = RelayEndpoint.Create("hint.test.local:5102").Value!;
        var channel = DirectChannel.Create(
            ChannelId.New(), PublicIdentityId.New(), PublicIdentityId.New(), _timeProvider,
            relayEndpoint: hint,
            relayIdentityId: PublicIdentityId.New()).Value!;
        await _channelRepository.SaveDirectAsync(channel);

        var result = await _lookup.ResolveRelayAsync(channel.Id);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(hint);
    }

    [Test]
    public async Task ResolveRelayAsync_DirectChannel_HintOnly_ReturnsHint()
    {
        var hint = RelayEndpoint.Create("hint.test.local:5102").Value!;
        var channel = DirectChannel.Create(
            ChannelId.New(), PublicIdentityId.New(), PublicIdentityId.New(), _timeProvider,
            relayEndpoint: hint).Value!;
        await _channelRepository.SaveDirectAsync(channel);

        var result = await _lookup.ResolveRelayAsync(channel.Id);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(hint);
    }

    [Test]
    public async Task ResolveRelayAsync_DirectChannel_NoAnchorNoHint_Fails()
    {
        var channel = DirectChannel.Create(
            ChannelId.New(), PublicIdentityId.New(), PublicIdentityId.New(), _timeProvider).Value!;
        await _channelRepository.SaveDirectAsync(channel);

        var result = await _lookup.ResolveRelayAsync(channel.Id);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CHANNEL_RELAY_UNAVAILABLE");
    }

    [Test]
    public async Task ResolveRelayAsync_UnknownChannel_Fails()
    {
        var result = await _lookup.ResolveRelayAsync(ChannelId.New());

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CHANNEL_RELAY_UNAVAILABLE");
    }

    [Test]
    public async Task ResolveRelayAsync_GroupChannel_WithAnchoredRegistration_ReturnsRegistrationEndpoint()
    {
        var anchored = await SeedRegistrationAsync("anchor.test.local:5101");
        var group = GroupChannel.CreateGenesis(
            ChannelId.New(), PublicIdentityId.New(), "grp", _timeProvider,
            relayEndpoint: RelayEndpoint.Create("stale-hint.test.local:5102").Value,
            relayIdentityId: anchored.Id).Value!;
        await _channelRepository.SaveGroupAsync(group);

        var result = await _lookup.ResolveRelayAsync(group.Id);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(anchored.Endpoint);
    }

    [Test]
    public async Task ResolveRelayAsync_GroupChannel_HintOnly_ReturnsHint()
    {
        var hint = RelayEndpoint.Create("hint.test.local:5102").Value!;
        var group = GroupChannel.CreateGenesis(
            ChannelId.New(), PublicIdentityId.New(), "grp", _timeProvider,
            relayEndpoint: hint).Value!;
        await _channelRepository.SaveGroupAsync(group);

        var result = await _lookup.ResolveRelayAsync(group.Id);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(hint);
    }

    [Test]
    public async Task ResolveRelayAsync_GroupChannel_NoAnchorNoHint_Fails()
    {
        var group = GroupChannel.CreateGenesis(
            ChannelId.New(), PublicIdentityId.New(), "grp", _timeProvider).Value!;
        await _channelRepository.SaveGroupAsync(group);

        var result = await _lookup.ResolveRelayAsync(group.Id);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CHANNEL_RELAY_UNAVAILABLE");
    }

    private async Task<RelayRegistration> SeedRegistrationAsync(string endpoint)
    {
        var relayKey = IdentityKey.FromBytes(RandomNumberGenerator.GetBytes(32));
        var registration = RelayRegistration.Create(
            RelayRegistration.DeriveRelayIdentityId(relayKey),
            RelayEndpoint.Create(endpoint).Value!,
            pinnedCertificate: null,
            _timeProvider,
            relayKey).Value!;
        await _registrationRepository.SaveAsync(registration);
        return registration;
    }

    private sealed class InMemoryChannelRepositoryStub : IChannelRepository
    {
        private readonly Dictionary<ChannelId, DirectChannel> _directs = [];
        private readonly Dictionary<ChannelId, GroupChannel> _groups = [];

        public Task<DirectChannel?> GetDirectByIdAsync(ChannelId id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_directs.GetValueOrDefault(id));

        public Task<DirectChannel?> GetDirectByPeerAsync(PublicIdentityId ownerId, PublicIdentityId remotePeerId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_directs.Values.FirstOrDefault(d =>
                (d.OwnerIdentityId == ownerId && d.RemotePeerId == remotePeerId) ||
                (d.OwnerIdentityId == remotePeerId && d.RemotePeerId == ownerId)));

        public Task<IReadOnlyList<DirectChannel>> GetDirectChannelsByPeerAsync(PublicIdentityId ownerId, PublicIdentityId remotePeerId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DirectChannel>>(_directs.Values
                .Where(d => d.OwnerIdentityId == ownerId && d.RemotePeerId == remotePeerId).ToList());

        public Task<GroupChannel?> GetGroupByIdAsync(ChannelId id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_groups.GetValueOrDefault(id));

        public Task<IReadOnlyList<GroupChannel>> GetAllGroupsForOwnerAsync(PublicIdentityId ownerId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<GroupChannel>>(_groups.Values
                .Where(g => g.Members.Any(m => m.Id == ownerId)).ToList());

        public Task SaveDirectAsync(DirectChannel channel, CancellationToken cancellationToken = default)
        {
            _directs[channel.Id] = channel;
            return Task.CompletedTask;
        }

        public Task SaveGroupAsync(GroupChannel channel, CancellationToken cancellationToken = default)
        {
            _groups[channel.Id] = channel;
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryRelayRegistrationRepositoryStub : IRelayRegistrationRepository
    {
        private readonly Dictionary<PublicIdentityId, RelayRegistration> _registrations = [];

        public Task<RelayRegistration?> GetByIdAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default) =>
            Task.FromResult(_registrations.GetValueOrDefault(relayIdentityId));

        public Task<IReadOnlyList<RelayRegistration>> GetAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RelayRegistration>>(_registrations.Values.ToList());

        public Task<IReadOnlyList<RelayRegistration>> GetByOwnerIdentityAsync(PublicIdentityId ownerIdentityId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RelayRegistration>>(_registrations.Values
                .Where(r => r.Bindings.Any(b => b.OwnerIdentityId == ownerIdentityId)).ToList());

        public Task SaveAsync(RelayRegistration registration, CancellationToken ct = default)
        {
            _registrations[registration.Id] = registration;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default)
        {
            _registrations.Remove(relayIdentityId);
            return Task.CompletedTask;
        }
    }
}
