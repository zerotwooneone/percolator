using Percolator.Application.Invitations;
using Percolator.Domain.Identities;

namespace Percolator.Desktop.Features.Transports.Models;

public enum OutboundConnectionStatus
{
    Connected = 0,
    PendingOffline = 1,
    RelayAdded = 2,
    Cancelled = 3
}

/// <summary>Which tab the Add Connection dialog opens on — mirrors the TabControl order.</summary>
public enum AddConnectionTab
{
    ConnectToPeer = 0,
    AddRelay = 1,
}

/// <summary>Launch parameters for the Add Connection dialog.</summary>
public sealed record AddConnectionDialogParams(
    PublicIdentityId ActivePersonaId,
    AddConnectionTab InitialTab = AddConnectionTab.ConnectToPeer);

public sealed record AddConnectionDialogResult(
    OutboundConnectionStatus Status,
    PeerInvitationPayload? Invitation = null,
    PublicIdentityId? PeerId = null,
    string? RelayEndpoint = null);
