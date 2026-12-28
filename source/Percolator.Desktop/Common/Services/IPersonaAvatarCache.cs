// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

using Percolator.Domain.Identities;

namespace Percolator.Desktop.Common.Services;

/// <summary>
/// Singleton UI-agnostic cache of peer avatar PNG bytes ([UISS-002]). A null return
/// means "no custom/peer PNG — fall back to PeerAvatar/IdenticonModel rendering".
/// </summary>
public interface IPersonaAvatarCache : IDisposable
{
    Task<byte[]?> GetPeerAvatarAsync(PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct = default);
}
