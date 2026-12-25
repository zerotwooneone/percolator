namespace Percolator.Application.Delivery;

using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;

public enum DeliveryRouteType
{
    RelayedOneToOne = 2,
    RelayedGroup = 3
}

/// <summary>
/// Delivery route for an outbox job. Post-PROTO routing tokens are gone: recipients are
/// addressed by account identity (<see cref="TargetIdentityId"/>) on a single relay, and the
/// account-wide 16-byte delivery UAK (<see cref="TargetDeliveryToken"/>) authorizes the
/// unauthenticated enqueue.
/// </summary>
public readonly record struct DeliveryRoute(
    DeliveryRouteType Type,
    PublicIdentityId? TargetIdentityId,
    RelayEndpoint RelayEndpoint,
    PublicIdentityId RelayIdentityId,
    DeliveryToken? TargetDeliveryToken = null)
{
    public static DeliveryRoute RelayedOneToOne(
        PublicIdentityId targetIdentityId,
        RelayEndpoint relayEndpoint,
        PublicIdentityId relayIdentityId,
        DeliveryToken? targetDeliveryToken = null) =>
        new(DeliveryRouteType.RelayedOneToOne, targetIdentityId, relayEndpoint, relayIdentityId, targetDeliveryToken);

    /// <summary>
    /// Creates a group fan-out route. Carries zero recipient tokens: fan-out targets are
    /// resolved at drain time from the current active membership (session-flow §8.3), so the
    /// persisted outbox never embeds routing tokens and roster changes between enqueue and
    /// drain are honored.
    /// </summary>
    public static DeliveryRoute RelayedGroup(
        ChannelId groupChannelId,
        RelayEndpoint relayEndpoint,
        PublicIdentityId relayIdentityId) =>
        new(
            DeliveryRouteType.RelayedGroup,
            null,
            relayEndpoint,
            relayIdentityId,
            null);
}
