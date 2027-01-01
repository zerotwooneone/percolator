// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Desktop.Common.Collections;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Threading;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.PluginSdk;

namespace Percolator.Desktop.Common.Services;

/// <summary>
/// <see cref="IGroupAvatarCache"/> backed by <see cref="IGroupProfileQueryService"/>,
/// <see cref="IGroupAvatarReferenceSerializer"/> and <see cref="IBlobStorageService"/>
/// (all scoped — resolved per call via a scope; the singleton must not capture scoped
/// dependencies). Entries are keyed by channel and carry the reference hash computed
/// from <see cref="EncryptedGroupAvatar.SerializedReference"/>: every call resolves the
/// profile (a cheap local read) so a changed reference always re-downloads, a matching
/// reference hash skips the download, and <c>GroupAvatarState.None</c> is the only
/// eviction path.
/// </summary>
public sealed class GroupAvatarCache : IGroupAvatarCache
{
    private const int MaxEntries = 256;
    private readonly BoundedLruCache<Guid, (string RefHash, byte[] Bytes)> _cache = new(MaxEntries);
    private readonly IServiceScopeFactory _scopeFactory;

    public GroupAvatarCache(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
    }

    public Task<byte[]?> GetAvatarAsync(ChannelId channelId, CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => GetAvatarCoreAsync(channelId, t), ct);

    private async Task<byte[]?> GetAvatarCoreAsync(ChannelId channelId, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var profile = await scope.ServiceProvider.GetRequiredService<IGroupProfileQueryService>()
            .GetGroupProfileAsync(channelId, ct).ConfigureAwait(false);

        if (profile?.Avatar is not GroupAvatarState.Custom custom)
        {
            _cache.Remove(channelId.Value);
            return null;
        }

        var refHash = Convert.ToHexString(SHA256.HashData(custom.Avatar.SerializedReference));
        if (_cache.TryGet(channelId.Value, out var cached) && cached.RefHash == refHash)
        {
            return cached.Bytes;
        }

        var reference = scope.ServiceProvider.GetRequiredService<IGroupAvatarReferenceSerializer>()
            .Deserialize(custom.Avatar.SerializedReference);
        if (reference.IsFailure)
        {
            return null;
        }

        var download = await scope.ServiceProvider.GetRequiredService<IBlobStorageService>()
            .DownloadBlobAsync(new BlobDownloadRequest(reference.Value), ct: ct).ConfigureAwait(false);
        if (download.IsFailure)
        {
            return null;
        }

        await using var stream = download.Value.ContentStream;
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct).ConfigureAwait(false);
        var bytes = buffer.ToArray();
        _cache.Set(channelId.Value, (refHash, bytes));
        return bytes;
    }

    // Session teardown (vault lock / persona switch) disposes the session container;
    // clearing drops decrypted avatar bytes rather than leaving them reachable until GC.
    public void Dispose() => _cache.Clear();
}
