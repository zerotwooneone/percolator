using Percolator.Domain.Identities;

namespace Percolator.Apps.Chat.Features.Introductions;

/// <summary>
/// CQRS read service for peer-introduction consents — keeps the repository behind
/// the per-persona scope so facades and inspectors resolve a query port, not a store.
/// </summary>
public interface IPeerIntroductionConsentQueryService
{
    /// <summary>Pending inbound introduction requests for the given persona.</summary>
    Task<IReadOnlyList<PeerIntroductionConsent>> GetPendingInboundRequestsAsync(
        PublicIdentityId localIdentityId, CancellationToken ct = default);
}
