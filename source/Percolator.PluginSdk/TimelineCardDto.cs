using Percolator.Domain.Channels.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.PluginSdk;

public sealed record TimelineCardDto(
    Guid CardId,
    ChannelId ChannelId,
    PublicIdentityId AuthorId,
    DateTimeOffset TimestampUtc,
    AppId SourceAppId,
    string Title,
    string Summary,
    TimelineCardMetadata Metadata,
    IReadOnlyList<TimelineActionDto> Actions,
    byte[] CustomPayload);
