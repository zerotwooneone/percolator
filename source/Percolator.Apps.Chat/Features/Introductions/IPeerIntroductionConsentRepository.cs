using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Apps.Chat.Features.Introductions;

public interface IPeerIntroductionConsentRepository
{
    Task AddAsync(PeerIntroductionConsent consent, CancellationToken ct = default);
    Task UpdateAsync(PeerIntroductionConsent consent, CancellationToken ct = default);
    Task<PeerIntroductionConsent?> GetByIdAsync(IntroductionConsentId requestId, CancellationToken ct = default);
    Task<IReadOnlyList<PeerIntroductionConsent>> GetPendingInboundRequestsAsync(PublicIdentityId localIdentityId, CancellationToken ct = default);
    Task<IReadOnlyList<PeerIntroductionConsent>> GetAllAsync(PublicIdentityId localIdentityId, CancellationToken ct = default);
}
