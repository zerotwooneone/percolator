using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class FakePreKeyBundleProvider : IPreKeyBundleProvider
{
    public int FetchCount { get; private set; }
    public PreKeyBundle? BundleToReturn { get; set; }
    public DomainError? ErrorToReturn { get; set; }
    public bool MirrorRequestedDeviceId { get; set; }
    public List<DeviceId?> RequestedDeviceIds { get; } = [];

    public Task<DomainResult<PreKeyBundle>> FetchConsumableBundleAsync(
        PublicIdentityId requesterId,
        PublicIdentityId peerId,
        DeviceId? deviceId = null,
        RelayEndpoint? relayEndpoint = null,
        CancellationToken ct = default)
    {
        FetchCount++;
        RequestedDeviceIds.Add(deviceId);
        if (ErrorToReturn.HasValue)
        {
            return Task.FromResult(DomainResult<PreKeyBundle>.Failure(ErrorToReturn.Value));
        }

        return Task.FromResult(DomainResult<PreKeyBundle>.Success(ResolveBundle(deviceId)!));
    }

    public Task<DomainResult<PreKeyBundle>> FetchAuthenticatedAsync(
        PublicIdentityId callerOwnerId,
        RelayEndpoint relayEndpoint,
        PublicIdentityId targetPeerId,
        DeviceId? deviceId = null,
        CancellationToken ct = default)
    {
        FetchCount++;
        RequestedDeviceIds.Add(deviceId);
        if (ErrorToReturn.HasValue)
        {
            return Task.FromResult(DomainResult<PreKeyBundle>.Failure(ErrorToReturn.Value));
        }

        return Task.FromResult(DomainResult<PreKeyBundle>.Success(ResolveBundle(deviceId)!));
    }

    private PreKeyBundle? ResolveBundle(DeviceId? requestedDeviceId)
    {
        if (BundleToReturn is null)
        {
            return null;
        }

        return MirrorRequestedDeviceId && requestedDeviceId.HasValue
            ? BundleToReturn with { DeviceId = requestedDeviceId.Value }
            : BundleToReturn;
    }
}
