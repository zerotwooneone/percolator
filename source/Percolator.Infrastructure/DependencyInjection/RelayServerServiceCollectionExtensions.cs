namespace Percolator.Infrastructure.DependencyInjection;

using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Security.Ports;
using Percolator.Infrastructure.Plugins.BlobStorage;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Serialization;
using Percolator.Infrastructure.Transport;
using Percolator.Infrastructure.Transport.Endpoints;
using Percolator.Infrastructure.Transport.Relay;

/// <summary>
/// Canonical DI composition root for Percolator relay servers. Shared by
/// <c>SimulatedRelayHost</c>, <c>TestRelayServer</c>, and standalone relay hosts.
/// </summary>
public static class RelayServerServiceCollectionExtensions
{
    public static IServiceCollection AddPercolatorRelayServer(
        this IServiceCollection services,
        PublicIdentityId relayIdentityId)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!relayIdentityId.IsValid)
        {
            throw new ArgumentException("Relay server requires a valid PublicIdentityId.", nameof(relayIdentityId));
        }

        // Default identity registration for hosts that did not pre-register one;
        // relay endpoints require a non-nullable PublicIdentityId at construction.
        services.TryAddSingleton(typeof(PublicIdentityId), _ => relayIdentityId);

        services.TryAddSingleton<RelayEphemeralTokenStore>();
        services.TryAddSingleton<NativeSealedSenderAdapter>();
        services.TryAddSingleton<InMemorySwarmTrackerRegistry>();
        services.TryAddSingleton<InMemoryTransferPipeBroker>();
        services.TryAddSingleton<IMailboxNotificationBroker, InMemoryMailboxNotificationBroker>();
        services.TryAddSingleton<PreAuthRateLimiterOptions>();
        services.TryAddSingleton<IPreAuthRateLimiter>(sp =>
            new InMemoryPreAuthRateLimiter(
                sp.GetRequiredService<PreAuthRateLimiterOptions>(),
                sp.GetRequiredService<IDateTimeProvider>()));

        services.TryAddSingleton<ZkgroupCryptographyService>();
        services.TryAddSingleton<IZkGroupVerifier>(sp => sp.GetRequiredService<ZkgroupCryptographyService>());
        services.TryAddSingleton<IZkProofEngine>(sp => sp.GetRequiredService<ZkgroupCryptographyService>());
        services.TryAddSingleton<IZkGroupCryptoOperations>(sp => sp.GetRequiredService<ZkgroupCryptographyService>());

        services.TryAddSingleton<IGroupWireCodec, ProtobufGroupWireCodec>();

        // Upload staging defaults to the LocalFileChunkStore root; compositions
        // with an explicit blob root register their own earlier and TryAdd yields.
        services.TryAddSingleton(new BlobStagingOptions(LocalFileChunkStore.DefaultStorageDirectory));

        // Endpoint rate limiters are process-wide: endpoints activate per call inside a
        // fresh DI scope, so limiter state must live on the container as a singleton.
        services.TryAddSingleton<RelayEndpointRateLimiters>();

        services.TryAddScoped<AuthenticatedRelayEndpoint>();
        services.TryAddScoped<UnauthenticatedDeliveryEndpoint>();
        services.TryAddScoped<AnonymousGroupRelayEndpoint>();
        services.TryAddScoped<ExchangeSwarmTrackerEndpoint>();
        services.TryAddScoped<ExchangeTransferPipeEndpoint>();

        return services;
    }
}
