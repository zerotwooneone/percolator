using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.Application.Delivery.Ports;

/// <summary>
/// Authenticated relay control-plane port that mints a short-lived, bounded upload bearer token
/// for the caller's account-device before blind blob or profile bytes are uploaded.
/// </summary>
public interface IUploadFormClient
{
    Task<DomainResult<UploadFormToken>> GetUploadFormAsync(
        RelayEndpoint endpoint,
        RelayDeviceAccountId accountId,
        DrainToken drainToken,
        long maxBytes,
        CancellationToken ct = default);
}
