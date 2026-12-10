namespace Percolator.Application.Delivery.Ports;

using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Driven port for retrieving the relay-issued delivery certificate used when creating
/// sealed-sender shipments. Implementations authenticate the account/device with its drain token.
/// </summary>
public interface IRelayDeliveryCertificateClient
{
    Task<DomainResult<SenderCertificateBytes>> GetDeliveryCertificateAsync(
        RelayEndpoint endpoint,
        RelayDeviceAccountId accountId,
        DrainToken drainToken,
        CancellationToken ct);
}
