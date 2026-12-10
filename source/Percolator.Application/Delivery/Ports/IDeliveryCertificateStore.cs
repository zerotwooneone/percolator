namespace Percolator.Application.Delivery.Ports;

using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

public sealed record CachedDeliveryCertificate(
    SenderCertificateBytes Certificate,
    DateTimeOffset FetchedAtUtc,
    DateTimeOffset ExpiresAtUtc);

/// <summary>
/// Process-local cache for relay-issued delivery certificates. Entries expire 24 hours
/// after they are fetched; consumers refresh them once fewer than six hours remain.
/// </summary>
public interface IDeliveryCertificateStore
{
    bool TryGet(
        RelayEndpoint endpoint,
        RelayDeviceAccountId accountId,
        out CachedDeliveryCertificate? entry);

    void Set(
        RelayEndpoint endpoint,
        RelayDeviceAccountId accountId,
        CachedDeliveryCertificate entry);

    void Remove(RelayEndpoint endpoint, RelayDeviceAccountId accountId);
}
