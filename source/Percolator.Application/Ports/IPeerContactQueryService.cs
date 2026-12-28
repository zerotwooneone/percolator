using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Ports;

public sealed record PeerContactSummaryReadModel(
    PublicIdentityId IdentityId,
    string DisplayName,
    PeerTrustLevel TrustLevel,
    ContactState State,
    DateTimeOffset AddedAtUtc,
    bool IsOnline);

public sealed record PeerContactDetailReadModel(
    PublicIdentityId IdentityId,
    string DisplayName,
    PeerTrustLevel TrustLevel,
    ContactState State,
    IdentityKey PrimaryPublicKey,
    IReadOnlyList<DeviceId> RegisteredDevices,
    DateTimeOffset AddedAtUtc,
    DateTimeOffset LastSeenAtUtc);

public sealed record PeerVerificationReadModel(
    PublicIdentityId PeerId,
    IdentityKey? PinnedPublicKey,
    IdentityVerificationStatus VerificationStatus,
    bool NeedsApproval,
    DateTimeOffset? VerifiedAtUtc,
    Domain.Security.SafetyNumber? SafetyNumber,
    bool PinMalformed = false);

public interface IPeerContactQueryService
{
    Task<IReadOnlyList<PeerContactSummaryReadModel>> GetContactSummariesAsync(PublicIdentityId ownerId, CancellationToken ct = default);
    Task<PeerContactDetailReadModel?> GetContactDetailAsync(PublicIdentityId ownerId, PublicIdentityId contactId, CancellationToken ct = default);
    Task<PeerVerificationReadModel> GetPeerVerificationAsync(PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct = default);
}
