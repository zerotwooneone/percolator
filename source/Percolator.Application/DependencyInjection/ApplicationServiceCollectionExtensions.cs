using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Percolator.Application.Connections;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Egress;
using Percolator.Application.Handshake;
using Percolator.Application.Ingress;
using Percolator.Application.Invitations;
using Percolator.Application.Ports;
using Percolator.Application.Profiles;
using Percolator.Application.Routing;
using Percolator.Application.Services;
using Percolator.PluginSdk;

namespace Percolator.Application.DependencyInjection;

/// <summary>
/// Canonical Application-layer composition root. Infrastructure registers the driven-port
/// implementations (repositories, crypto, relay clients); this method wires every
/// Application-internal driving service so consumers resolve <c>IHandshakeInitiator</c>,
/// <c>IHandshakeResponder</c>, pipelines, and workflow services from one place.
/// </summary>
public static class ApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddPercolatorApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Routing
        services.AddSingleton<AppRouter>();
        services.AddSingleton<IAppRouter>(sp => sp.GetRequiredService<AppRouter>());
        services.AddSingleton<IRoutingCoordinator, RoutingCoordinator>();

        // Handshake: initiator carries no IAppRouter dependency (DI-cycle break);
        // responder owns inbound payload dispatch and pending-handshake completion.
        services.AddScoped<IHandshakeInitiator, HandshakeInitiator>();
        services.AddScoped<IHandshakeResponder, HandshakeResponder>();
        // Plugin-contributed initial payload (e.g. chat ProfileCapability): TryAdd keeps
        // the app-layer registration authoritative; the null default yields SessionGreeting.
        services.TryAddScoped<Percolator.PluginSdk.Profiles.IInitialHandshakePayloadProvider, NullInitialHandshakePayloadProvider>();

        // Egress / ingress pipelines
        services.AddScoped<IPairwisePayloadSender, PairwisePayloadSender>();
        services.AddScoped<IPairwiseDeviceEncryptor, PairwiseDeviceEncryptor>();
        services.AddScoped<OutboundEgressPipeline>();
        services.AddScoped<IInboundIngressPipeline, InboundIngressPipeline>();
        services.AddSingleton<DecryptionErrorReceiptRateLimiter>();
        services.AddSingleton<ShareBackRateLimiter>();

        // Delivery
        services.AddScoped<OutboxWorker>();
        services.AddScoped<MismatchedDeviceHealer>();
        services.AddScoped<MailboxDrainService>();
        services.AddSingleton<PendingIngressProcessingCoordinator>();
        services.AddSingleton<DrainScheduler>();
        services.AddSingleton<IPreKeyMaintenanceService, PreKeyMaintenanceService>();
        services.AddSingleton<IDeliveryCertificateStore, InMemoryDeliveryCertificateStore>();
        services.AddScoped<DeliveryCertificateProvider>();
        services.AddSingleton<IGroupSendEndorsementStore, InMemoryGroupSendEndorsementStore>();
        services.AddScoped<GroupSendEndorsementCoordinator>();

        // Group key distribution and peer services
        services.AddScoped<IGroupKeyDistributionService, GroupKeyDistributionService>();
        services.AddScoped<IGroupStateSynchronizer, Percolator.Application.Groups.GroupStateSynchronizer>();
        services.AddSingleton<Percolator.Application.Groups.IGroupReconcileGate, Percolator.Application.Groups.GroupReconcileGate>();
        services.AddScoped<Percolator.Application.Groups.PendingGroupMembershipConfirmer>();
        services.AddScoped<IContactRequestCoordinator, ContactRequestCoordinator>();
        services.AddScoped<Percolator.Application.Identities.IPersonaProvisioningService, Percolator.Application.Identities.PersonaProvisioningService>();
        services.AddScoped<IRelayLinkWorkflow, RelayLinkWorkflow>();
        services.AddScoped<IOutboundConnectionWorkflow, OutboundConnectionWorkflow>();
        services.AddScoped<IInboundConnectionWorkflow, InboundConnectionWorkflow>();
        services.AddScoped<IPeerInvitationService, PeerInvitationService>();
        services.AddSingleton<IPeerInvitationCodec, PeerInvitationCodec>();

        return services;
    }
}
