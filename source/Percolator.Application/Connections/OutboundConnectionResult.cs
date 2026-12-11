using Percolator.Application.Invitations;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Application.Connections;

public sealed record OutboundConnectionResult(
    OutboundConnectionStatus Status,
    PublicIdentityId PeerId,
    PeerInvitationPayload Invitation,
    Uri? ResolvedEndpoint = null,
    DeviceId? RemoteDeviceId = null);
