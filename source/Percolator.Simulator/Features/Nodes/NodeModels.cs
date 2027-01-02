using System;
using System.Collections.Generic;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;

namespace Percolator.Simulator.Features.Nodes;

public sealed record LinkedExchangeReadModel(
    PublicIdentityId RelayId,
    RelayEndpoint Endpoint,
    string RoutingTokenHex,
    bool IsDrainStreamActive,
    int PendingEnvelopeCount);

public sealed record PendingInboundRequestReadModel(
    PublicIdentityId RequesterId,
    string DisplayName,
    DateTimeOffset RequestedAtUtc,
    byte[]? AvatarPng = null);

public sealed record ConversationSummaryReadModel(
    ChannelId ChannelId,
    string Title,
    bool IsGroup,
    int UnreadCount,
    string? LastMessageSnippet,
    DateTimeOffset? LastMessageTimeUtc,
    PublicIdentityId? RemotePeerId = null,
    byte[]? AvatarPng = null);

public sealed record ChatMessageReadModel(
    Guid MessageId,
    ChannelId ChannelId,
    PublicIdentityId SenderId,
    string SenderDisplayName,
    string Text,
    DateTimeOffset SentAtUtc,
    bool IsOutgoing,
    string CryptoBadgeText,
    IReadOnlyDictionary<string, int> Reactions,
    bool IsRead = false,
    bool IsEdited = false,
    byte[]? SenderAvatarPng = null);

public sealed record PersonaCryptoStateReadModel(
    string IdentityKeyHex,
    string SignedPreKeyHex,
    int SignedPreKeyId,
    int ActiveOneTimePreKeyCount,
    int TotalActiveSessions,
    int ActivePqOneTimePreKeyCount = 0,
    int PqSignedPreKeyId = 0);

public sealed record PendingRegistrationReadModel(
    string RoutingTokenHex,
    DateTimeOffset RequestedAtUtc);

public sealed record PendingGroupInviteReadModel(
    string InvitationId,
    ChannelId TargetGroupChannelId,
    string GroupName,
    PublicIdentityId InviterId,
    string InviterDisplayName,
    DateTimeOffset ExpiresAtUtc);

public sealed record IntroductionConsentReadModel(
    Percolator.Domain.Identities.ValueObjects.IntroductionConsentId RequestId,
    ChannelId ChannelId,
    PublicIdentityId RemotePeerId,
    PublicIdentityId CandidatePeerId,
    string CandidateDisplayName,
    string? Note,
    DateTimeOffset CreatedAtUtc);

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<IntroductionConsentDecision>))]
public enum IntroductionConsentDecision { Allow, Decline }

public abstract record PersonaDomainEvent(PublicIdentityId PersonaId, DateTimeOffset TimestampUtc);
public sealed record PersonaMessageReceivedEvent(PublicIdentityId PersonaId, ChannelId ChannelId, Guid MessageId, DateTimeOffset TimestampUtc) : PersonaDomainEvent(PersonaId, TimestampUtc);
public sealed record PersonaDrainStateChangedEvent(PublicIdentityId PersonaId, bool IsActive, DateTimeOffset TimestampUtc) : PersonaDomainEvent(PersonaId, TimestampUtc);
public sealed record PersonaInboundRequestReceivedEvent(PublicIdentityId PersonaId, DateTimeOffset TimestampUtc) : PersonaDomainEvent(PersonaId, TimestampUtc);
public sealed record PersonaInboundRequestResolvedEvent(PublicIdentityId PersonaId, PublicIdentityId RemotePeerId, bool IsApproved, DateTimeOffset TimestampUtc) : PersonaDomainEvent(PersonaId, TimestampUtc);
public sealed record PersonaExchangeBindingChangedEvent(PublicIdentityId PersonaId, PublicIdentityId RelayId, bool IsLinked, DateTimeOffset TimestampUtc) : PersonaDomainEvent(PersonaId, TimestampUtc);
public sealed record PersonaChannelUpdatedEvent(PublicIdentityId PersonaId, ChannelId ChannelId, DateTimeOffset TimestampUtc) : PersonaDomainEvent(PersonaId, TimestampUtc);
public sealed record PersonaGroupInvitationReceivedEvent(PublicIdentityId PersonaId, string InvitationId, ChannelId ChannelId, string GroupName, PublicIdentityId InviterId, DateTimeOffset TimestampUtc) : PersonaDomainEvent(PersonaId, TimestampUtc);
public sealed record PersonaProfileUpdatedEvent(PublicIdentityId PersonaId, string DisplayName, byte[] IdenticonPng, DateTimeOffset TimestampUtc) : PersonaDomainEvent(PersonaId, TimestampUtc);
public sealed record PersonaCryptoStateChangedEvent(PublicIdentityId PersonaId, DateTimeOffset TimestampUtc) : PersonaDomainEvent(PersonaId, TimestampUtc);
public sealed record PersonaIntroductionConsentRequestedEvent(PublicIdentityId PersonaId, ChannelId ChannelId, PublicIdentityId CandidatePeerId, string CandidateDisplayName, DateTimeOffset TimestampUtc) : PersonaDomainEvent(PersonaId, TimestampUtc);
public sealed record PersonaIntroductionConsentResolvedEvent(PublicIdentityId PersonaId, ChannelId ChannelId, PublicIdentityId ResponderPeerId, bool Allowed, DateTimeOffset TimestampUtc) : PersonaDomainEvent(PersonaId, TimestampUtc);

public abstract record ExchangeDomainEvent(PublicIdentityId RelayId, DateTimeOffset TimestampUtc);
public sealed record ExchangeEnvelopeEnqueuedEvent(PublicIdentityId RelayId, string RoutingTokenHex, int EnvelopeSizeBytes, DateTimeOffset TimestampUtc) : ExchangeDomainEvent(RelayId, TimestampUtc);
public sealed record ExchangeEnvelopeDrainedEvent(PublicIdentityId RelayId, string RoutingTokenHex, DateTimeOffset TimestampUtc) : ExchangeDomainEvent(RelayId, TimestampUtc);
public sealed record ExchangeMailboxRegisteredEvent(PublicIdentityId RelayId, string RoutingTokenHex, DateTimeOffset TimestampUtc) : ExchangeDomainEvent(RelayId, TimestampUtc);
public sealed record ExchangeRegistrationModerationChangedEvent(PublicIdentityId RelayId, string RoutingTokenHex, DateTimeOffset TimestampUtc) : ExchangeDomainEvent(RelayId, TimestampUtc);
public sealed record ExchangeOnlineStateChangedEvent(PublicIdentityId RelayId, bool IsOnline, DateTimeOffset TimestampUtc) : ExchangeDomainEvent(RelayId, TimestampUtc);
