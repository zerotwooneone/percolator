namespace Percolator.Application.Delivery;

using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;

public enum DeliveryRouteType
{
    RelayedOneToOne = 2,
    RelayedGroup = 3
}

public readonly record struct DeliveryRoute(
    DeliveryRouteType Type,
    BlindedRoutingToken TargetToken,
    RelayEndpoint RelayEndpoint,
    DeliveryToken? TargetDeliveryToken = null)
{
    public static DeliveryRoute RelayedOneToOne(
        BlindedRoutingToken targetToken,
        RelayEndpoint relayEndpoint,
        DeliveryToken? targetDeliveryToken = null) =>
        new(DeliveryRouteType.RelayedOneToOne, targetToken, relayEndpoint, targetDeliveryToken);

    /// <summary>
    /// Creates a group fan-out route. Carries zero recipient tokens: fan-out targets are
    /// resolved at drain time from the current active membership (session-flow §8.3), so the
    /// persisted outbox never embeds routing tokens and roster changes between enqueue and
    /// drain are honored.
    /// </summary>
    public static DeliveryRoute RelayedGroup(
        ChannelId groupChannelId,
        RelayEndpoint relayEndpoint) =>
        new(
            DeliveryRouteType.RelayedGroup,
            BlindedRoutingToken.FromGuid(groupChannelId.Value),
            relayEndpoint,
            null);
}
