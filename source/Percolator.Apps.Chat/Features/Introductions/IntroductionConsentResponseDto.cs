using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Apps.Chat.Features.Introductions;

public sealed record IntroductionConsentResponseDto(
    IntroductionConsentId RequestId,
    bool Allowed,
    PeerInvitationWireDto? Invitation,
    string? DeclineReason,
    ulong RespondedAtUnixMs);
