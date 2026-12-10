namespace Percolator.Application.Delivery.Ports;

using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Driven port for relay operations authorized by anonymous tokens rather than account
/// mailbox credentials. Implemented by Infrastructure against the unauthenticated delivery service.
/// </summary>
public interface IUnauthenticatedRelayClient
{
    /// <summary>
    /// Sends one already-sealed multi-recipient message payload. The relay-visible request
    /// deliberately carries no plaintext channel identifier or group epoch.
    /// </summary>
    Task<DomainResult> SendMultiRecipientMessageAsync(
        RelayEndpoint endpoint,
        ReadOnlyMemory<byte> sealedMrmPayload,
        GroupSendFullTokenBytes groupSendToken,
        DeliveryFlags flags,
        CancellationToken ct);
}
