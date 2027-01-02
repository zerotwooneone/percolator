using Percolator.Domain.Identities;

namespace Percolator.Apps.Chat.Features.Introductions;

/// <summary>
/// Scoped <see cref="IPeerIntroductionConsentQueryService"/> — ctor-injected repository
/// resolved inside the persona scope; read-only, never drives writes.
/// </summary>
public sealed class PeerIntroductionConsentQueryService : IPeerIntroductionConsentQueryService
{
    private readonly IPeerIntroductionConsentRepository _repository;

    public PeerIntroductionConsentQueryService(IPeerIntroductionConsentRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    public Task<IReadOnlyList<PeerIntroductionConsent>> GetPendingInboundRequestsAsync(
        PublicIdentityId localIdentityId, CancellationToken ct = default)
        => _repository.GetPendingInboundRequestsAsync(localIdentityId, ct);
}
