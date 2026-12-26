using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.PluginSdk.Profiles;

namespace Percolator.Application.Routing;

public enum DeliveryRoutingMode
{
    Relayed = 2
}

/// <summary>
/// Resolved relay route for a peer: the target account identity plus the account-wide
/// 16-byte delivery UAK authorizing unauthenticated enqueue. Routing tokens no longer exist —
/// recipients are addressed by identity on a single relay.
/// </summary>
public readonly record struct ResolvedDeliveryRoute(
    DeliveryRoutingMode Mode,
    PublicIdentityId TargetPeerId,
    RelayEndpoint TargetRelayEndpoint,
    DeliveryToken? TargetDeliveryToken = null);

public interface IRoutingCoordinator
{
    ValueTask<DomainResult<ResolvedDeliveryRoute>> ResolveRouteAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId targetPeerId,
        PublicIdentityId? relayIdentityId = null,
        CancellationToken ct = default);
}

public sealed class RoutingCoordinator : IRoutingCoordinator
{
    private readonly IPeerMailboxRoutingRepository _routingRepo;
    private readonly IDateTimeProvider _timeProvider;

    public RoutingCoordinator(
        IPeerMailboxRoutingRepository routingRepo,
        IDateTimeProvider timeProvider)
    {
        _routingRepo = routingRepo ?? throw new ArgumentNullException(nameof(routingRepo));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async ValueTask<DomainResult<ResolvedDeliveryRoute>> ResolveRouteAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId targetPeerId,
        PublicIdentityId? relayIdentityId = null,
        CancellationToken ct = default)
    {
        PeerMailboxRoutingCapability? route = null;

        if (relayIdentityId != null)
        {
            route = await _routingRepo.GetRouteForExchangeAsync(localOwnerId, targetPeerId, relayIdentityId.Value, _timeProvider.UtcNow, ct).ConfigureAwait(false);
        }
        else
        {
            route = await _routingRepo.GetBestRouteAsync(localOwnerId, targetPeerId, _timeProvider.UtcNow, ct).ConfigureAwait(false);
        }

        if (route != null)
        {
            return DomainResult<ResolvedDeliveryRoute>.Success(
                new ResolvedDeliveryRoute(
                    DeliveryRoutingMode.Relayed,
                    targetPeerId,
                    route.RelayEndpoint,
                    route.DeliveryToken));
        }

        return DomainResult<ResolvedDeliveryRoute>.Failure(new DomainError(
            "NO_RELAY_ROUTE_AVAILABLE", $"Unable to resolve available relay route for peer {targetPeerId}."));
    }
}
