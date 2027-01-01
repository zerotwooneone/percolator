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
    /// none. Every call resolves the group profile (a cheap local read) and compares the
    /// serialized-reference hash — cached bytes are served only when the reference is
    /// unchanged, so an avatar edit can never be shadowed by a stale entry.
    /// </summary>
    Task<byte[]?> GetAvatarAsync(ChannelId channelId, CancellationToken ct = default);
}
