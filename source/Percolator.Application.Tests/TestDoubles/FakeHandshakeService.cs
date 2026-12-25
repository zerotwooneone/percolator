using Percolator.Application.Ingress;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class FakeHandshakeService : IHandshakeInitiator, IHandshakeResponder
{
    public int InitiateCount { get; private set; }
    public DomainError? ErrorToReturn { get; set; }
    public DirectRatchetSession? SessionToReturn { get; set; }

    public ValueTask<DomainResult<DirectRatchetSession>> InitiateHandshakeAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        RelayEndpoint relayEndpoint,
        PublicIdentityId relayIdentityId,
        PreKeyBundle remoteBundle,
        AppId? initialAppId = null,
        ReadOnlyMemory<byte>? initialPayload = null,
        Percolator.Domain.Channels.ValueObjects.ChannelId? groupChannelId = null,
        CancellationToken ct = default)
    {
        InitiateCount++;
        if (ErrorToReturn.HasValue)
        {
            return ValueTask.FromResult(DomainResult<DirectRatchetSession>.Failure(ErrorToReturn.Value));
        }

        return ValueTask.FromResult(DomainResult<DirectRatchetSession>.Success(SessionToReturn!));
    }

    public ValueTask<DomainResult> ReceiveInvitationAsync(
        InboundHandshakeEnvelope envelope,
        CancellationToken ct = default)
    {
        return ValueTask.FromResult(
            ErrorToReturn.HasValue ? DomainResult.Failure(ErrorToReturn.Value) : DomainResult.Success());
    }

    public ValueTask<DomainResult> CompletePendingHandshakeAsync(
        PublicIdentityId recipientId,
        PublicIdentityId senderId,
        CancellationToken ct = default)
    {
        return ValueTask.FromResult(DomainResult.Success());
    }
}
