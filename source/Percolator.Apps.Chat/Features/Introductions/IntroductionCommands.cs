namespace Percolator.Apps.Chat.Features.Introductions;

using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

public sealed record RequestIntroductionConsentCommand(
    ChannelId ChannelId,
    PublicIdentityId RequesterId,
    PublicIdentityId CandidatePeerId,
    string CandidateDisplayName,
    ChannelId? ForwardChannelId = null,
    string? Note = null);

public sealed record RespondToIntroductionConsentCommand(
    IntroductionConsentId RequestId,
    bool Allowed,
    string? DeclineReason = null);

public sealed record ForwardIntroductionCardCommand(
    IntroductionConsentId RequestId,
    ChannelId ForwardChannelId,
    string? Note = null);

public sealed record AcceptPeerIntroductionCardCommand(
    IntroductionConsentId RequestId,
    PublicIdentityId LocalIdentityId);

