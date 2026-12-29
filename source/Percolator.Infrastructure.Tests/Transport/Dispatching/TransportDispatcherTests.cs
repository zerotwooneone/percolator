namespace Percolator.Infrastructure.Tests.Transport.Dispatching;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Application.Services;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Transport;

[TestFixture]
public sealed class TransportDispatcherTests
{
    private sealed class StubInvoker : ITransportClientInvoker
    {
        public Task<EnqueueMailboxResponseProto> EnqueueMailboxUnauthenticatedAsync(Uri endpoint, EnqueueMailboxRequestProto request, CancellationToken ct)
            => Task.FromResult(new EnqueueMailboxResponseProto { Success = true });
        public Task<EnqueueMailboxResponseProto> SendInitialHandshakeAuthenticatedAsync(PublicIdentityId callerOwnerId, Uri endpoint, SendInitialHandshakeRequestProto request, CancellationToken ct)
            => Task.FromResult(new EnqueueMailboxResponseProto { Success = true });
        public Task<SendMultiRecipientMessageResponseProto> SendMultiRecipientMessageAsync(Uri endpoint, SendMultiRecipientMessageRequestProto request, CancellationToken ct)
            => Task.FromResult(new SendMultiRecipientMessageResponseProto { Success = true });
    }

    private sealed class StubDeliveryCertClient : IRelayDeliveryCertificateClient
    {
        public Task<DomainResult<SenderCertificateBytes>> GetDeliveryCertificateAsync(RelayEndpoint relayEndpoint, RelayDeviceAccountId accountId, DrainToken drainToken, CancellationToken ct = default)
            => Task.FromResult(DomainResult<SenderCertificateBytes>.Failure(new DomainError("STUB", "Not configured.")));
    }

    private sealed class StubDeliveryCertStore : IDeliveryCertificateStore
    {
        public bool TryGet(RelayEndpoint endpoint, RelayDeviceAccountId accountId, out CachedDeliveryCertificate? cached) { cached = null; return false; }
        public void Set(RelayEndpoint endpoint, RelayDeviceAccountId accountId, CachedDeliveryCertificate entry) { }
        public void Remove(RelayEndpoint endpoint, RelayDeviceAccountId accountId) { }
    }

    private sealed class StubEndorsementStore : IGroupSendEndorsementStore
    {
        public bool TryGet(ChannelId channelId, PublicIdentityId localOwnerId, out GroupSendEndorsementCacheEntry? entry) { entry = null; return false; }
        public void Set(ChannelId channelId, PublicIdentityId localOwnerId, GroupSendEndorsementCacheEntry entry) { }
        public void Remove(ChannelId channelId, PublicIdentityId localOwnerId) { }
    }

    private sealed class StubDeviceRegistrationStore : IPeerDeviceRegistrationStore
    {
        public Task UpsertAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, PublicIdentityId relayIdentityId, DeviceId deviceId, RegistrationId registrationId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyDictionary<DeviceId, RegistrationId>> GetDeviceMapAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, PublicIdentityId relayIdentityId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<DeviceId, RegistrationId>>(new Dictionary<DeviceId, RegistrationId>());
        public Task RemoveAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, PublicIdentityId relayIdentityId, DeviceId deviceId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubPeerIdentityKeyPinStore : IPeerIdentityKeyPinStore
    {
        public Task<IdentityKey?> GetPinnedKeyAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, CancellationToken ct = default)
            => Task.FromResult<IdentityKey?>(null);
        public Task<PeerIdentityKeyPinRecord?> GetPinRecordAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, CancellationToken ct = default)
            => Task.FromResult<PeerIdentityKeyPinRecord?>(null);
        public Task<IdentityPinOutcome> VerifyOrPinAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, IdentityKey observedKey, DateTimeOffset observedAtUtc, IdentityTrustDirection direction = IdentityTrustDirection.Sending, CancellationToken ct = default)
            => Task.FromResult(IdentityPinOutcome.PinnedFirstUse);
        public Task<DomainResult> AcknowledgeKeyChangeAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, IdentityKey expectedKey, DateTimeOffset timestampUtc, CancellationToken ct = default)
            => Task.FromResult(DomainResult.Success());
        public Task<DomainResult> SetVerificationStatusAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, IdentityKey expectedKey, IdentityVerificationStatus status, DateTimeOffset timestampUtc, CancellationToken ct = default)
            => Task.FromResult(DomainResult.Success());
    }

    private sealed class StubChannelRelayResolver : IChannelRelayResolver
    {
        public void RegisterRelayForChannel(ChannelId channelId, Uri relayUri) { }
        public ValueTask<Uri?> ResolveRelayForChannelAsync(ChannelId channelId, CancellationToken ct = default) => ValueTask.FromResult<Uri?>(null);
    }

    private sealed class StubRelayDirectory : IRelayDirectory
    {
        public Task<IReadOnlyList<RelayDirectoryEntry>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<RelayDirectoryEntry>>(Array.Empty<RelayDirectoryEntry>());
        public Task<DomainResult<RelayDirectoryEntry>> CreateLocalRelayHostAsync(string displayName, RelayEndpoint endpoint, IEnumerable<PublicIdentityId> initialLinkedOwnerIds, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<DomainResult<RelayDirectoryEntry>> RegisterRemoteRelayAsync(RelayEndpoint endpoint, IdentityKey relaySigningPublicKey, CertificatePin? pinnedCertificate = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<DomainResult<RelayMailboxBinding>> LinkIdentityAsync(PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId, DrainToken? drainToken = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<DomainResult> UnlinkIdentityAsync(PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<DomainResult> SetMailboxBindingStatusAsync(PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId, RelayBindingStatus status, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<DomainResult<MailboxTokenTriad>> GetMailboxTokensAsync(PublicIdentityId ownerIdentityId, DeviceId deviceId, PublicIdentityId relayIdentityId, CancellationToken ct = default)
            => Task.FromResult(DomainResult<MailboxTokenTriad>.Failure(new DomainError("NOT_LINKED", "Not linked")));
        public Task<DomainResult> EnsureMailboxProvisionedAsync(PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId, CancellationToken ct = default) => Task.FromResult(DomainResult.Success());
        public Task<DomainResult> ProvisionLinkedMailboxesAsync(PublicIdentityId ownerIdentityId, CancellationToken ct = default) => Task.FromResult(DomainResult.Success());
    }

    private sealed class StubContactRepo : IPeerContactRepository
    {
        public Task<PeerContact?> GetByPeerIdAsync(PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct = default) => Task.FromResult<PeerContact?>(null);
        public Task<IReadOnlyList<PeerContact>> GetAllForOwnerAsync(PublicIdentityId ownerId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<PeerContact>>(Array.Empty<PeerContact>());
        public Task SaveAsync(PeerContact contact, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubIdentityKeyStore : ILocalIdentityKeyStore
    {
        public Task<EphemeralPrivateKey?> GetIdentityPrivateKeyAsync(PublicIdentityId identityId, CancellationToken ct = default) => Task.FromResult<EphemeralPrivateKey?>(null);
        public Task<IdentityKey?> GetIdentityPublicKeyAsync(PublicIdentityId identityId, CancellationToken ct = default) => Task.FromResult<IdentityKey?>(null);
        public Task<ProfileKey?> GetProfileKeyAsync(PublicIdentityId identityId, CancellationToken ct = default) => Task.FromResult<ProfileKey?>(null);
        public Task SaveIdentityKeysAsync(PublicIdentityId identityId, EphemeralPrivateKey privateKey, IdentityKey publicKey, ProfileKey profileKey, CancellationToken ct = default) => Task.CompletedTask;
        public Task<ProfileKey> RotateProfileKeyAsync(PublicIdentityId identityId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task DeleteIdentityKeysAsync(PublicIdentityId identityId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubChannelRepo : IChannelRepository
    {
        public Task<DirectChannel?> GetDirectByIdAsync(ChannelId channelId, CancellationToken ct = default) => Task.FromResult<DirectChannel?>(null);
        public Task<DirectChannel?> GetDirectByPeerAsync(PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct = default) => Task.FromResult<DirectChannel?>(null);
        public Task<IReadOnlyList<DirectChannel>> GetDirectChannelsByPeerAsync(PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DirectChannel>>(Array.Empty<DirectChannel>());
        public Task<GroupChannel?> GetGroupByIdAsync(ChannelId channelId, CancellationToken ct = default) => Task.FromResult<GroupChannel?>(null);
        public Task<IReadOnlyList<GroupChannel>> GetAllGroupsForOwnerAsync(PublicIdentityId ownerId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<GroupChannel>>(Array.Empty<GroupChannel>());
        public Task SaveDirectAsync(DirectChannel channel, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveGroupAsync(GroupChannel channel, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteDirectAsync(ChannelId channelId, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteGroupAsync(ChannelId channelId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubSenderKeyDistributionRepo : ISenderKeyDistributionRepository
    {
        public List<SenderKeyDistributionRecord> Records { get; } = new();

        public Task<IReadOnlyCollection<SenderKeyDistributionRecord>> GetDistributedRecipientsAsync(
            ChannelId channelId, SenderKeyChainId chainId, CancellationToken ct = default)
        {
            IReadOnlyCollection<SenderKeyDistributionRecord> result = Records
                .Where(r => r.ChannelId == channelId && r.ChainId == chainId)
                .ToList();
            return Task.FromResult(result);
        }

        public Task MarkDistributedAsync(SenderKeyDistributionRecord record, CancellationToken ct = default)
        {
            Records.Add(record);
            return Task.CompletedTask;
        }

        public Task ClearForChannelAsync(ChannelId channelId, CancellationToken ct = default)
        {
            Records.RemoveAll(r => r.ChannelId == channelId);
            return Task.CompletedTask;
        }
    }

    private sealed class StubGroupCredsRepo : IGroupCredentialsRepository
    {
        public Task<GroupCredentials?> GetAsync(ChannelId channelId, CancellationToken ct = default) => Task.FromResult<GroupCredentials?>(null);
        public Task SaveAsync(GroupCredentials credentials, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(ChannelId channelId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FixedTime : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    private static TransportDispatcher CreateSut()
    {
        var time = new FixedTime();
        var certProvider = new DeliveryCertificateProvider(new StubDeliveryCertClient(), new StubDeliveryCertStore(), time);
        var endorsementCoordinator = new GroupSendEndorsementCoordinator(
            new StubEndorsementStore(),
            new ZkgroupCryptographyService(),
            new StubGroupCredsRepo(),
            new StubChannelRepo(),
            time);
        return new TransportDispatcher(
            new StubInvoker(),
            new NativeSealedSenderAdapter(),
            certProvider,
            endorsementCoordinator,
            new StubDeviceRegistrationStore(),
            new StubPeerIdentityKeyPinStore(),
            new StubChannelRelayResolver(),
            new StubRelayDirectory(),
            new StubContactRepo(),
            new StubIdentityKeyStore(),
            new StubChannelRepo(),
            new StubSenderKeyDistributionRepo(),
            time);
    }

    [Test]
    public async Task SendMultiDeviceAsync_EmptyBatch_ReturnsNullMismatchSuccess()
    {
        var sut = CreateSut();
        var result = await sut.SendMultiDeviceAsync(Array.Empty<OutboxJob>());

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeNull();
    }

    [Test]
    public async Task SendMultiDeviceAsync_UnlinkedRelay_FailsWithRelayNotLinked()
    {
        var sut = CreateSut();
        var owner = PublicIdentityId.New();
        var peer = PublicIdentityId.New();
        var endpoint = RelayEndpoint.Parse("percolator://relay.example:5100");
        var job = OutboxJob.Create(
            ChannelId.New(),
            owner,
            DeviceId.Primary,
            peer,
            DeviceId.Primary,
            DeliveryRoute.RelayedOneToOne(peer, endpoint, PublicIdentityId.New(), DeliveryToken.FromSpan(new byte[16])),
            new byte[] { 1, 2, 3 },
            new FixedTime()).Value!;

        var result = await sut.SendMultiDeviceAsync(new[] { job });

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("RELAY_NOT_LINKED");
    }

    [Test]
    public void TransportDispatcher_Constructor_HasZeroPreKeyBundleProviderDependency()
    {
        var ctors = typeof(TransportDispatcher).GetConstructors();
        ctors.Should().ContainSingle();
        ctors[0].GetParameters().Should().NotContain(p => p.ParameterType == typeof(IPreKeyBundleProvider));
    }
}
