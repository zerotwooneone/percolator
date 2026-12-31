// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Services;

using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Channels.ValueObjects;

/// <summary>
/// Hash-keyed cache for decrypted group avatar PNGs ([UISS-011]) — the group-side
/// counterpart of <see cref="IPersonaAvatarCache"/>. Owned by
/// <c>ConversationStateService</c>, which seeds the bytes into
/// <c>ConversationSummaryModel.AvatarBytes</c> so every surface (sidebar, header,
/// inspector, dialogs) reads one canonical value.
/// </summary>
public interface IGroupAvatarCache : IDisposable
{
    /// <summary>
    /// Returns the decrypted PNG for a group's current avatar, or null when the group has
    /// none. <paramref name="avatarHashHint"/> is a pure fast-path hint (the read model's
    /// SHA256 of the serialized avatar reference): a matching hint returns cached bytes
    /// with no profile query or blob IO. It is never an eviction signal — null means
    /// "no hint", not "avatar cleared"; eviction happens only when the profile resolves
    /// to <c>GroupAvatarState.None</c>.
    /// </summary>
    Task<byte[]?> GetAvatarAsync(ChannelId channelId, string? avatarHashHint = null, CancellationToken ct = default);
}
