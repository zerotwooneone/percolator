using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Apps.Chat.Features.Reactions;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Apps.Chat.Features.Messaging;

public interface IChatService
{
    ValueTask<DomainResult<PayloadId>> SendMessageAsync(SendMessageCommand command, CancellationToken ct = default);
    ValueTask<DomainResult> EditMessageAsync(EditMessageCommand command, CancellationToken ct = default);
    ValueTask<DomainResult> DeleteMessageAsync(DeleteMessageCommand command, CancellationToken ct = default);
    ValueTask<DomainResult> AddReactionAsync(AddReactionCommand command, CancellationToken ct = default);
    ValueTask<DomainResult> RemoveReactionAsync(RemoveReactionCommand command, CancellationToken ct = default);
    ValueTask<DomainResult> MarkAsReadAsync(MarkAsReadCommand command, CancellationToken ct = default);
    ValueTask<DomainResult> SetDisappearingTimerAsync(ChannelId channelId, uint? timerSeconds, CancellationToken ct = default);
    ValueTask<DomainResult> ShareProfileCapabilityAsync(ShareProfileCapabilityCommand command, CancellationToken ct = default);
    ValueTask<DomainResult<IntroductionConsentId>> RequestIntroductionConsentAsync(RequestIntroductionConsentCommand command, CancellationToken ct = default);
    ValueTask<DomainResult> RespondToIntroductionConsentAsync(RespondToIntroductionConsentCommand command, CancellationToken ct = default);
    ValueTask<DomainResult> ForwardIntroductionCardAsync(ForwardIntroductionCardCommand command, CancellationToken ct = default);
    ValueTask<DomainResult> AcceptPeerIntroductionCardAsync(AcceptPeerIntroductionCardCommand command, CancellationToken ct = default);
}

