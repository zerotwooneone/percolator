using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Apps.Chat.Features.Introductions;

public sealed record IntroductionConsentRequestDto(
    IntroductionConsentId RequestId,
    PublicIdentityId CandidatePeerId,
    string CandidateDisplayName,
    string? Note,
    ulong TimestampUnixMs);
