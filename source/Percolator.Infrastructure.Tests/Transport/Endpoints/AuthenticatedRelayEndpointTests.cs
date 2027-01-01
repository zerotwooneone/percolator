namespace Percolator.Infrastructure.Tests.Transport.Endpoints;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Google.Protobuf;
using Grpc.Core;
using NUnit.Framework;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Tests.Fakes;
using Percolator.Infrastructure.Tests.Plugins.BlobStorage;
using Percolator.Infrastructure.Transport;
using Percolator.Infrastructure.Transport.Endpoints;
using Percolator.Infrastructure.Transport.Relay;

[TestFixture]
public sealed class AuthenticatedRelayEndpointTests
{
    private sealed class StubPolicyProvider(RelayHostingPolicy policy) : IRelayHostingPolicyProvider
    {
        public RelayHostingPolicy GetPolicy() => policy;
    }

    private sealed class StubLocalAssociationRepo : ILocalRelayAssociationRepository
    {
        public Task<bool> IsAuthorizedAsync(PublicIdentityId applicantIdentityId, CancellationToken ct = default) => Task.FromResult(false);
        public Task AuthorizeAsync(PublicIdentityId applicantIdentityId, PublicIdentityId relayIdentityId, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokeAsync(PublicIdentityId applicantIdentityId, PublicIdentityId relayIdentityId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubPendingRegRepo : IPendingMailboxRegistrationRepository
    {
        public int PendingCount { get; set; }
        public PendingMailboxRegistration? ByApplicant { get; set; }
        public List<PendingMailboxRegistration> Saved { get; } = new();
        public Task<PendingMailboxRegistration?> GetByApplicantIdentityIdAsync(PublicIdentityId applicantIdentityId, CancellationToken ct = default)
            => Task.FromResult(ByApplicant);
        public Task<IReadOnlyList<PendingMailboxRegistration>> GetPendingByRelayIdAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<PendingMailboxRegistration>>(Array.Empty<PendingMailboxRegistration>());
        public Task<int> CountPendingByRelayIdAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default)
            => Task.FromResult(PendingCount);
        public Task<int> PruneStalePendingRegistrationsAsync(PublicIdentityId relayIdentityId, DateTimeOffset requestedBeforeUtc, CancellationToken ct = default)
            => Task.FromResult(0);
        public Task SaveAsync(PendingMailboxRegistration registration, CancellationToken ct = default)
        {
            Saved.Add(registration);
            return Task.CompletedTask;
        }
        public Task UpdateStatusAsync(PublicIdentityId applicantIdentityId, PublicIdentityId relayIdentityId, RegistrationModerationStatus status, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(PublicIdentityId applicantIdentityId, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteByApplicantAsync(PublicIdentityId applicantIdentityId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubRateLimiter : IAuthenticatedMemberRateLimiter
    {
        public Task<bool> TryConsumeAsync(PublicIdentityId ownerIdentityId, string operation, long cost = 1, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> TryConsumeBatchAsync(IReadOnlyDictionary<PublicIdentityId, long> costs, string operation, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class SimpleCallContext : ServerCallContext
    {
        protected override string MethodCore => "/percolator.AuthenticatedRelayService/RegisterMailbox";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "ipv4:127.0.0.1:50000";
        protected override DateTime DeadlineCore => DateTime.UtcNow.AddMinutes(1);
        protected override Metadata RequestHeadersCore => new();
        protected override CancellationToken CancellationTokenCore => CancellationToken.None;
        protected override Metadata ResponseTrailersCore => new();
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore => new("anonymous", new Dictionary<string, List<AuthProperty>>());
        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) => throw new NotImplementedException();
        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }

    private sealed class FixedTime : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class StubSigningKeyProvider : Domain.Identities.Ports.IRelaySigningKeyProvider
    {
        private readonly byte[] _priv;
        private readonly IdentityKey _pub;

        public StubSigningKeyProvider(SignalCryptoEngine engine)
        {
            var (p, pub) = engine.GenerateEphemeralKeyPair();
            _priv = p.Span.ToArray();
            p.Zeroize();
            _pub = IdentityKey.FromSpan(pub.Span);
        }

        public Task<EphemeralPrivateKey?> GetSigningPrivateKeyAsync(PublicIdentityId id, CancellationToken ct = default) =>
            Task.FromResult<EphemeralPrivateKey?>(EphemeralPrivateKey.FromSpan(_priv));
        public Task<IdentityKey?> GetSigningPublicKeyAsync(PublicIdentityId id, CancellationToken ct = default) =>
            Task.FromResult<IdentityKey?>(_pub);
    }

    private static byte[] ValidSecret32() =>
        Enumerable.Range(0, 32).Select(i => (byte)(i * 31 + 7)).ToArray();

    private static byte[] ValidSecret16() =>
        Enumerable.Range(0, 16).Select(i => (byte)(i * 31 + 7)).ToArray();

    private static RegisterMailboxRequest ValidPopClaimRequest(PublicIdentityId ownerId, out IdentityKey identityKey)
    {
        var engine = new SignalCryptoEngine(new CryptographyOptions());
        var (priv, pub) = engine.GenerateEphemeralKeyPair();
        var ownerBytes = ownerId.ToByteArray();
        const uint deviceId = 1;
        const uint registrationId = 42;
        var payload = AuthenticatedRelayEndpoint.BuildRegisterMailboxPopPayload(ownerBytes, deviceId, registrationId);
        var signature = engine.SignEd25519(priv.Span, payload);
        priv.Zeroize();
        identityKey = IdentityKey.FromBytes(pub.Span.ToArray());
        return new RegisterMailboxRequest
        {
            OwnerIdentityId = ByteString.CopyFrom(ownerBytes),
            DeviceId = deviceId,
            RegistrationId = registrationId,
            DeliveryToken = ByteString.CopyFrom(ValidSecret16()),
            DrainToken = ByteString.CopyFrom(ValidSecret32()),
            IdentityKey = ByteString.CopyFrom(pub.Span.ToArray()),
            PopSignature = ByteString.CopyFrom(signature)
        };
    }

    private static AuthenticatedRelayEndpoint CreateSut(
        RelayHostingPolicy? policy = null,
        StubPendingRegRepo? pendingRepo = null,
        FakeRelayMailboxCapabilityStore? capabilityStore = null)
    {
        var time = new FixedTime();
        var engine = new SignalCryptoEngine(new CryptographyOptions());
        var policyProvider = new StubPolicyProvider(policy ?? RelayHostingPolicy.Default);
        var broker = new Percolator.Infrastructure.Transport.InMemoryMailboxNotificationBroker(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Percolator.Infrastructure.Transport.InMemoryMailboxNotificationBroker>.Instance);
        return new AuthenticatedRelayEndpoint(
            capabilityStore ?? new FakeRelayMailboxCapabilityStore(broker),
            broker,
            new UnauthenticatedDeliveryEndpointTestsFakes.StubPreKeyRepo(),
            engine,
            policyProvider,
            new StubLocalAssociationRepo(),
            pendingRepo ?? new StubPendingRegRepo(),
            new StubRateLimiter(),
            new RelayEphemeralTokenStore(time),
            new NativeSealedSenderAdapter(),
            time,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AuthenticatedRelayEndpoint>.Instance,
            PublicIdentityId.New(),
            new StubSigningKeyProvider(engine),
            new InMemoryPreAuthRateLimiter(new PreAuthRateLimiterOptions(), time),
            new RelayEndpointRateLimiters(policyProvider, time));
    }

    [Test]
    public async Task RegisterMailbox_InvalidRegistrationId_ThrowsInvalidArgument()
    {
        var sut = CreateSut();
        var request = new RegisterMailboxRequest
        {
            OwnerIdentityId = ByteString.CopyFrom(PublicIdentityId.New().ToByteArray()),
            DeviceId = 1,
            RegistrationId = 0, // Must be 1..16383
            DeliveryToken = ByteString.CopyFrom(ValidSecret16()),
            DrainToken = ByteString.CopyFrom(ValidSecret32())
        };

        Func<Task> act = () => sut.RegisterMailbox(request, new SimpleCallContext());

        await act.Should().ThrowAsync<RpcException>()
            .Where(ex => ex.StatusCode == StatusCode.InvalidArgument);
    }

    [Test]
    public async Task RegisterMailbox_WrongLengthDeliveryToken_ThrowsInvalidArgument()
    {
        var sut = CreateSut();
        var request = new RegisterMailboxRequest
        {
            OwnerIdentityId = ByteString.CopyFrom(PublicIdentityId.New().ToByteArray()),
            DeviceId = 1,
            RegistrationId = 42,
            DeliveryToken = ByteString.CopyFrom(new byte[32]), // Must be 16-byte UAK
            DrainToken = ByteString.CopyFrom(ValidSecret32())
        };

        Func<Task> act = () => sut.RegisterMailbox(request, new SimpleCallContext());

        await act.Should().ThrowAsync<RpcException>()
            .Where(ex => ex.StatusCode == StatusCode.InvalidArgument);
    }

    [Test]
    public async Task RegisterMailbox_WhenClosedRegistration_ThrowsUnavailable()
    {
        var policy = new RelayHostingPolicy(registrationStrategy: RelayRegistrationStrategy.Closed);
        var sut = CreateSut(policy);
        var request = ValidPopClaimRequest(PublicIdentityId.New(), out _);

        Func<Task> act = () => sut.RegisterMailbox(request, new SimpleCallContext());

        await act.Should().ThrowAsync<RpcException>()
            .Where(ex => ex.StatusCode == StatusCode.Unavailable);
    }

    [Test]
    public async Task RegisterMailbox_WhenApprovalRequired_ReturnsPendingApproval()
    {
        var policy = new RelayHostingPolicy(registrationStrategy: RelayRegistrationStrategy.ApprovalRequired);
        var pendingRepo = new StubPendingRegRepo();
        var sut = CreateSut(policy, pendingRepo);
        var request = ValidPopClaimRequest(PublicIdentityId.New(), out _);

        var response = await sut.RegisterMailbox(request, new SimpleCallContext());

        response.Success.Should().BeTrue();
        response.RegistrationStatus.Should().Be(RegistrationStatusProto.RegistrationStatusPendingApproval);
        pendingRepo.Saved.Should().ContainSingle()
            .Which.Status.Should().Be(RegistrationModerationStatus.PendingApproval);
    }

    [Test]
    public async Task RegisterMailbox_WhenPendingQueueAtCap_ThrowsResourceExhausted()
    {
        var policy = new RelayHostingPolicy(
            registrationStrategy: RelayRegistrationStrategy.ApprovalRequired,
            maxPendingRegistrations: 5);
        var pendingRepo = new StubPendingRegRepo { PendingCount = 5 };
        var sut = CreateSut(policy, pendingRepo);
        var request = ValidPopClaimRequest(PublicIdentityId.New(), out _);

        Func<Task> act = () => sut.RegisterMailbox(request, new SimpleCallContext());

        await act.Should().ThrowAsync<RpcException>()
            .Where(ex => ex.StatusCode == StatusCode.ResourceExhausted);
        pendingRepo.Saved.Should().BeEmpty("a flooded queue must not grow");
    }

    [Test]
    public async Task SendInitialHandshake_WhenRecipientQuotaExhausted_ThrowsResourceExhausted()
    {
        // Per-envelope size gate passes (64 <= 96); the second send crosses the
        // recipient's cumulative mailbox bytes, exercising the store-driven
        // MAILBOX_QUOTA_EXCEEDED → ResourceExhausted mapping.
        var policy = new RelayHostingPolicy(maxMailboxBytes: 96);
        var capabilityStore = new FakeRelayMailboxCapabilityStore();
        var sut = CreateSut(policy, capabilityStore: capabilityStore);
        var callerId = PublicIdentityId.New();
        var recipientId = PublicIdentityId.New();
        var callerDrain = ValidSecret32();
        await capabilityStore.RegisterDeviceAsync(
            new RelayDeviceAccountId(callerId, DeviceId.Primary),
            new RegistrationId(7),
            DeliveryToken.FromSpan(ValidSecret16()),
            DrainToken.FromSpan(callerDrain));
        await capabilityStore.RegisterDeviceAsync(
            new RelayDeviceAccountId(recipientId, DeviceId.Primary),
            new RegistrationId(42),
            DeliveryToken.FromSpan(ValidSecret16()),
            DrainToken.GenerateRandom());

        SendInitialHandshakeRequestProto MakeRequest() => new()
        {
            OwnerIdentityId = ByteString.CopyFrom(callerId.ToByteArray()),
            DeviceId = 1,
            DrainToken = ByteString.CopyFrom(callerDrain),
            RecipientIdentityId = ByteString.CopyFrom(recipientId.ToByteArray()),
            RecipientDeviceId = 1,
            RecipientRegistrationId = 42,
            EnvelopePayload = ByteString.CopyFrom(new byte[64])
        };

        var first = await sut.SendInitialHandshake(MakeRequest(), new SimpleCallContext());
        first.Success.Should().BeTrue();

        Func<Task> act = () => sut.SendInitialHandshake(MakeRequest(), new SimpleCallContext());
        await act.Should().ThrowAsync<RpcException>()
            .Where(ex => ex.StatusCode == StatusCode.ResourceExhausted);
    }

    [Test]
    public async Task RegisterMailbox_WhenPendingQueueOneBelowCap_AcceptsNewPendingRow()
    {
        var policy = new RelayHostingPolicy(
            registrationStrategy: RelayRegistrationStrategy.ApprovalRequired,
            maxPendingRegistrations: 5);
        var pendingRepo = new StubPendingRegRepo { PendingCount = 4 };
        var sut = CreateSut(policy, pendingRepo);
        var request = ValidPopClaimRequest(PublicIdentityId.New(), out _);

        var response = await sut.RegisterMailbox(request, new SimpleCallContext());

        response.RegistrationStatus.Should().Be(RegistrationStatusProto.RegistrationStatusPendingApproval);
        pendingRepo.Saved.Should().ContainSingle();
    }

    [Test]
    public async Task RegisterMailbox_WhenApprovedButIdentityKeyDiffers_ThrowsPermissionDenied()
    {
        var policy = new RelayHostingPolicy(registrationStrategy: RelayRegistrationStrategy.ApprovalRequired);
        var ownerId = PublicIdentityId.New();
        var pendingRepo = new StubPendingRegRepo
        {
            ByApplicant = new PendingMailboxRegistration(
                PublicIdentityId.New(), ownerId,
                IdentityKey.FromBytes(Enumerable.Range(1, 32).Select(i => (byte)(i + 100)).ToArray()),
                RegistrationModerationStatus.Approved,
                DateTimeOffset.UtcNow.AddMinutes(-1),
                DateTimeOffset.UtcNow)
        };
        var sut = CreateSut(policy, pendingRepo);
        // Valid PoP under a *different* IK than the one the approval was staged for.
        var request = ValidPopClaimRequest(ownerId, out _);

        Func<Task> act = () => sut.RegisterMailbox(request, new SimpleCallContext());

        await act.Should().ThrowAsync<RpcException>()
            .Where(ex => ex.StatusCode == StatusCode.PermissionDenied);
    }

    [Test]
    public async Task RegisterMailbox_WhenApprovedAndIdentityKeyMatches_Provisions()
    {
        var policy = new RelayHostingPolicy(registrationStrategy: RelayRegistrationStrategy.ApprovalRequired);
        var ownerId = PublicIdentityId.New();
        var request = ValidPopClaimRequest(ownerId, out var identityKey);
        var pendingRepo = new StubPendingRegRepo
        {
            ByApplicant = new PendingMailboxRegistration(
                PublicIdentityId.New(), ownerId,
                identityKey,
                RegistrationModerationStatus.Approved,
                DateTimeOffset.UtcNow.AddMinutes(-1),
                DateTimeOffset.UtcNow)
        };
        var sut = CreateSut(policy, pendingRepo);

        var response = await sut.RegisterMailbox(request, new SimpleCallContext());

        response.RegistrationStatus.Should().Be(RegistrationStatusProto.RegistrationStatusApproved);
    }

    [Test]
    public async Task PublishPreKeyBundle_WhenPreKeysFeatureDisabled_ThrowsPermissionDenied()
    {
        var policy = new RelayHostingPolicy(enabledFeatures: RelayFeatureFlags.None);
        var sut = CreateSut(policy);
        var request = new PublishPreKeyBundleRequest
        {
            OwnerIdentityId = ByteString.CopyFrom(PublicIdentityId.New().ToByteArray()),
            DeviceId = 1,
            RegistrationId = 42,
            DrainToken = ByteString.CopyFrom(ValidSecret32())
        };

        Func<Task> act = () => sut.PublishPreKeyBundle(request, new SimpleCallContext());

        await act.Should().ThrowAsync<RpcException>()
            .Where(ex => ex.StatusCode == StatusCode.PermissionDenied);
    }
}
