using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Egress;
using Percolator.Application.Handshake;
using Percolator.Application.Hosting;
using Percolator.Application.Ingress;
using Percolator.Application.Invitations;
using Percolator.Application.Profiles;
using Percolator.Application.Routing;
using Percolator.Application.Services;
using Percolator.Application.Session;
using Percolator.Application.Session.Ports;
using Percolator.Application.Sessions;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Domain.Delivery.Hosting;
using Percolator.PluginSdk.Profiles;

namespace Percolator.Infrastructure.DependencyInjection;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Percolator.Application.Ports;
using Percolator.PluginSdk.Events;
using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Apps.Chat.Features.Messaging;

using Percolator.Apps.Chat.Ingress;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Security.Ports;
using Percolator.Infrastructure.Adapters;
using Percolator.Infrastructure.Common;
using Percolator.Infrastructure.Events;
using Percolator.Infrastructure.Maintenance;
using Percolator.Application.Connections;
using Percolator.Application.Identities;
using Percolator.Infrastructure.Channels;
using Percolator.Infrastructure.Plugins.BlobStorage;
using Percolator.Infrastructure.Plugins.FileTransfer;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Serialization;
using Percolator.Infrastructure.Transport;
using Percolator.Infrastructure.Transport.Endpoints;
using Percolator.Infrastructure.Transport.Workers;
using Percolator.Infrastructure.Vault;
using Percolator.PluginSdk;

public static class InfrastructureServiceCollectionExtensions
{




    /// <summary>
    /// Transport singletons, the singleton mailbox provisioner, ingress/dispatcher scoped
    /// services, relay endpoints, and the mailbox/group stream workers.
    /// </summary>
    public static IServiceCollection AddTransportInfrastructure(this IServiceCollection services)
    {
        // Transport Singletons
        services.TryAddSingleton<PortReservationService>();
        services.TryAddSingleton<IPortReservationService>(sp => sp.GetRequiredService<PortReservationService>());
        services.TryAddSingleton<ISimulatedPortReservationService>(sp => sp.GetRequiredService<PortReservationService>());
        services.AddSingleton<ITransportCertificateProvider, InMemoryTransportCertificateProvider>();
        services.AddSingleton<PeerGrpcChannelFactoryOptions>();
        services.AddSingleton<IPeerGrpcChannelFactory, PeerGrpcChannelFactory>();
        services.AddSingleton<ITransportClientInvoker, GrpcTransportClientInvoker>();
        services.AddSingleton<IRelayHostingPolicyProvider, Percolator.Domain.Delivery.Hosting.RelayHostingPolicyHolder>();
        services.AddSingleton<IAuthenticatedMemberRateLimiter, InMemoryAuthenticatedMemberRateLimiter>();
        services.AddSingleton<PeerTransportServerOptions>();
        services.AddSingleton<KestrelPeerTransportServer>();
        services.AddSingleton<IPeerTransportServer>(sp => sp.GetRequiredService<KestrelPeerTransportServer>());

        // Session-bound: opens one scope per mailbox drain to resolve the per-node
        // ISealedEnvelopeUnwrapper/IInboundIngressPipeline (CTX-02 lifetime audit).
        services.AddSingleton<IRelayMailboxProvisioner, GrpcRelayMailboxProvisioner>();
        services.AddSingleton<IRelayPortProbe, TcpRelayPortProbe>();
        services.AddSingleton<IRelayMailboxClient, GrpcRelayMailboxClient>();
        services.AddSingleton<IAnonymousGroupRelayClient, GrpcAnonymousGroupRelayClient>();
        services.AddSingleton<IRelayAuthCredentialClient, GrpcRelayAuthCredentialClient>();

        services.AddScoped<RelayAciProofOfPossessionService>();

        // Transport & ingress scoped services
        services.AddSingleton<NativeSealedSenderAdapter>();
        services.AddSingleton<Percolator.Infrastructure.Transport.Relay.RelayEphemeralTokenStore>();
        services.AddSingleton<IDeliveryCertificateStore, InMemoryDeliveryCertificateStore>();
        services.AddSingleton<IGroupSendEndorsementStore, InMemoryGroupSendEndorsementStore>();
        services.AddSingleton<DeliveryCertificateProvider>();
        services.AddScoped<GroupSendEndorsementCoordinator>();
        services.AddSingleton<Percolator.Application.Ingress.DecryptionErrorReceiptRateLimiter>();
        services.AddSingleton<Percolator.Application.Ingress.ShareBackRateLimiter>();
        services.AddSingleton<IUploadFormClient, GrpcUploadFormClient>();
        services.AddSingleton<IRelayDeliveryCertificateClient, GrpcRelayDeliveryCertificateClient>();
        services.AddSingleton<IRelayAnonymousPreKeyClient, GrpcRelayAnonymousPreKeyClient>();
        services.AddSingleton<IUnauthenticatedRelayClient, GrpcUnauthenticatedRelayClient>();
        services.AddSingleton<IRelayAccountManagementClient, GrpcRelayAccountManagementClient>();
        services.AddScoped<IDecryptionErrorReceiptSender, GrpcDecryptionErrorReceiptSender>();
        services.AddSingleton<Percolator.Apps.FileTransfer.Ports.IRelayTransferCredentialClient, GrpcRelayTransferCredentialClient>();
        services.AddSingleton<IngressFilterOptions>();
        services.AddScoped<IIngressFilterService, IngressFilterService>();
        services.AddScoped<ITransportDispatcher, TransportDispatcher>();
        // ISealedEnvelopeUnwrapper is recipient-parameterized since DRAIN-04 — shared by
        // every persona; callers pass the recipient PublicIdentityId per call.
        services.AddScoped<ISealedEnvelopeUnwrapper, SealedEnvelopeUnwrapper>();

        // Inbound ingress chain + mailbox drain (DRAIN-05). Sim hosts re-register the
        // same services after this slice with their decorators — last registration wins,
        // so per-host overrides still apply. IAppPayloadHandler/IAppIngressFilter are
        // contributed by the vertical app registrations (AddChatApp/AddFileTransferApp).
        services.AddSingleton<IChannelLockService, KeyedSemaphoreLockService>();
        services.AddSingleton<IHandshakeReplayFilter, MemoryHandshakeReplayFilter>();
        services.AddSingleton<IPreKeyMaintenanceService, PreKeyMaintenanceService>();
        services.AddScoped<IContactRequestCoordinator, ContactRequestCoordinator>();
        services.AddScoped<IRoutingCoordinator, RoutingCoordinator>();
        services.AddSingleton<ILocalDeviceContext, PrimaryLocalDeviceContext>();
        services.AddScoped<IPairwisePayloadSender, PairwisePayloadSender>();
        services.AddScoped<IPayloadSender, OutboundEgressPipeline>();
        services.AddScoped<IGroupKeyDistributionService, GroupKeyDistributionService>();
        services.AddScoped<IPeerInvitationService, PeerInvitationService>();
        services.AddScoped<AppRouter>();
        services.AddScoped<IAppRouter>(sp =>
        {
            var router = sp.GetRequiredService<AppRouter>();
            foreach (var handler in sp.GetServices<IAppPayloadHandler>())
            {
                router.RegisterHandler(handler);
            }
            foreach (var filter in sp.GetServices<IAppIngressFilter>())
            {
                router.RegisterFilter(filter);
            }
            return router;
        });
        services.AddScoped<IHandshakeInitiator, HandshakeInitiator>();
        services.AddScoped<IHandshakeResponder, HandshakeResponder>();
        services.TryAddScoped<Percolator.PluginSdk.Profiles.IInitialHandshakePayloadProvider, Percolator.Application.Handshake.NullInitialHandshakePayloadProvider>();
        services.AddScoped<IInboundIngressPipeline, InboundIngressPipeline>();
        services.AddScoped<IGroupStateSynchronizer, Percolator.Application.Groups.GroupStateSynchronizer>();
        services.AddSingleton<Percolator.Application.Groups.IGroupReconcileGate, Percolator.Application.Groups.GroupReconcileGate>();
        services.AddScoped<Percolator.Application.Groups.PendingGroupMembershipConfirmer>();
        services.AddScoped<MismatchedDeviceHealer>();
        services.AddScoped<Percolator.Application.Egress.IPairwiseDeviceEncryptor, Percolator.Application.Egress.PairwiseDeviceEncryptor>();
        services.AddScoped<OutboxWorker>();
        services.AddScoped<MailboxDrainService>();
        services.AddSingleton<PendingIngressProcessingCoordinator>();

        services.AddScoped<IPreKeyBundleProvider, PreKeyBundleProviderAdapter>();
        services.AddScoped<IProfileDeliveryClient, GrpcProfileDeliveryClient>();
        services.AddScoped<IProfileManager, ProfileManager>();

        services.AddSingleton<ISelfHostedRelayIdentityContext, SelfHostedRelayIdentityContext>();
        // Relay endpoints require a non-nullable PublicIdentityId at construction; resolve it
        // from the self-hosted context and fail fast when no exchange has established one.
        services.AddScoped(typeof(Percolator.Domain.Identities.PublicIdentityId), sp =>
            sp.GetRequiredService<ISelfHostedRelayIdentityContext>().RelayIdentityId
            ?? throw new InvalidOperationException(
                "Self-hosted relay identity is not set — an exchange must be launched before relay endpoints resolve."));

        // Upload staging defaults to the LocalFileChunkStore root; hosts with an
        // explicit blob root register their own earlier and TryAdd yields.
        services.TryAddSingleton(new BlobStagingOptions(LocalFileChunkStore.DefaultStorageDirectory));
        // Endpoint rate limiters are process-wide: endpoints activate per call inside a
        // fresh DI scope, so limiter state must live on the container as a singleton.
        services.TryAddSingleton<RelayEndpointRateLimiters>();
        services.AddScoped<UnauthenticatedDeliveryEndpoint>();
        services.AddScoped<AuthenticatedRelayEndpoint>();
        services.AddSingleton<InMemorySwarmTrackerRegistry>();
        services.AddSingleton<InMemoryTransferPipeBroker>();
        services.AddSingleton<UdpStunResponderOptions>();
        services.AddSingleton<UdpStunResponderService>();
        services.AddSingleton<IUdpStunEndpointProvider>(sp => sp.GetRequiredService<UdpStunResponderService>());
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<UdpStunResponderService>());
        services.AddScoped<ExchangeSwarmTrackerEndpoint>();
        services.AddScoped<ExchangeTransferPipeEndpoint>();
        services.AddScoped<AnonymousGroupRelayEndpoint>();

        // Mailbox/group stream workers
        services.AddSingleton<DrainSchedulerOptions>();
        services.AddSingleton<DrainScheduler>();
        services.AddSingleton<RelayGroupStreamWorkerOptions>();
        services.AddHostedService<RelayMailboxDrainHost>();
        services.AddHostedService(sp => new RelayGroupStreamWorker(
            sp.GetService<Func<CancellationToken, Task>>() ?? (async ct => await Task.Delay(Timeout.InfiniteTimeSpan, ct)),
            sp.GetRequiredService<RelayGroupStreamWorkerOptions>()));

        // Outbox reactive pump
        services.AddSingleton<OutboxDispatchHostOptions>();
        services.AddHostedService<OutboxDispatchHost>();

        return services;
    }




    public static IServiceCollection AddBlobStorageInfrastructure(this IServiceCollection services)
    {
        services.AddSingleton<IBlobCryptoService, StreamingAesGcmCryptoService>();
        services.AddSingleton<ILocalChunkStore, LocalFileChunkStore>();
        services.AddScoped<IBlobStorageService, BlobStorageService>();
        services.AddScoped<IRelayBlobClient, RelayBlobClient>();
        services.AddSingleton<IChannelRelayResolver, ChannelRelayResolver>();
        services.TryAddSingleton<IChannelRelayLookup, ChannelRelayLookup>();

        services.AddHostedService<RelayBlobRetentionPruner>();

        return services;
    }

}
