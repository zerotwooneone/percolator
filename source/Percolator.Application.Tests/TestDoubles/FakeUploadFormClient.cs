using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class FakeUploadFormClient : IUploadFormClient
{
    public int CallCount { get; private set; }
    public RelayEndpoint? LastEndpoint { get; private set; }
    public RelayDeviceAccountId LastAccountId { get; private set; }
    public DrainToken? LastDrainToken { get; private set; }
    public long LastMaxBytes { get; private set; }
    public UploadFormToken TokenToReturn { get; set; } = UploadFormToken.FromBytesOwned(new byte[32]);
    public DomainResult<UploadFormToken>? ResultOverride { get; set; }

    public Task<DomainResult<UploadFormToken>> GetUploadFormAsync(
        RelayEndpoint endpoint,
        RelayDeviceAccountId accountId,
        DrainToken drainToken,
        long maxBytes,
        CancellationToken ct = default)
    {
        CallCount++;
        LastEndpoint = endpoint;
        LastAccountId = accountId;
        LastDrainToken = drainToken;
        LastMaxBytes = maxBytes;
        return Task.FromResult(ResultOverride ?? DomainResult<UploadFormToken>.Success(TokenToReturn));
    }
}
