using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Apps.Chat.Features.Introductions;

public sealed record PeerIntroductionCardDto(
    IntroductionConsentId RequestId,
    PublicIdentityId IntroducedPeerId,
    string IntroducedDisplayName,
    PeerInvitationWireDto Invitation,
    string? Note,
    ulong TimestampUnixMs);
