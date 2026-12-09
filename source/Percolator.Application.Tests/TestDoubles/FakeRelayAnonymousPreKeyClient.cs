using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class FakeRelayAnonymousPreKeyClient : IRelayAnonymousPreKeyClient
{
    public PreKeyBundle? BundleToReturn { get; set; }
    public DomainError? ErrorToReturn { get; set; }
    public int FetchCount { get; private set; }
    public List<DeviceId?> RequestedDevices { get; } = new();

    public Task<DomainResult<PreKeyBundle>> FetchPreKeyBundleAnonymousAsync(
        RelayEndpoint endpoint,
        PublicIdentityId targetId,
        DeviceId? deviceId,
        DeliveryToken? uak,
        GroupSendFullTokenBytes? singleMemberGroupSendToken,
        CancellationToken ct = default)
    {
        FetchCount++;
        RequestedDevices.Add(deviceId);

        if (ErrorToReturn.HasValue)
        {
            return Task.FromResult(DomainResult<PreKeyBundle>.Failure(ErrorToReturn.Value));
        }

        return Task.FromResult(DomainResult<PreKeyBundle>.Success(BundleToReturn!));
    }
}
