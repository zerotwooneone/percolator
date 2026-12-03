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
    DeliveryToken? TargetDeliveryToken = null,
    IReadOnlyList<BlindedRoutingToken>? GroupTargetTokens = null)
{
    public static DeliveryRoute RelayedOneToOne(
        BlindedRoutingToken targetToken,
        RelayEndpoint relayEndpoint,
        DeliveryToken? targetDeliveryToken = null) =>
        new(DeliveryRouteType.RelayedOneToOne, targetToken, relayEndpoint, targetDeliveryToken);

    /// <summary>
    /// Creates a transient group fan-out route carrying the explicit routing tokens of the
    /// group's active members. The relay enqueues the dispatch into each target mailbox and
    /// immediately discards the tokens (session-flow §8.3); they are never persisted relay-side.
    /// </summary>
    public static DeliveryRoute RelayedGroup(
        ChannelId groupChannelId,
        RelayEndpoint relayEndpoint,
        IReadOnlyList<BlindedRoutingToken> targetTokens) =>
        new(
            DeliveryRouteType.RelayedGroup,
            BlindedRoutingToken.FromGuid(groupChannelId.Value),
            relayEndpoint,
            null,
            targetTokens);
}
