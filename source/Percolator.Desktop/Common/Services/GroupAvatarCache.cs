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
using Percolator.Domain.Delivery.Ports;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Security;

namespace Percolator.Desktop.Common.Services;

/// <summary>
/// <see cref="IGroupAvatarCache"/> backed by <see cref="IGroupProfileQueryService"/>,
/// <see cref="IGroupAvatarReferenceSerializer"/> and <see cref="IBlobStorageService"/>
/// (all scoped — resolved per call via a scope; the singleton must not capture scoped
/// dependencies). Entries are keyed by channel and carry both the caller's hint and the
/// reference hash computed from <see cref="EncryptedGroupAvatar.SerializedReference"/>:
/// a hint hit skips all IO, a ref-hash match skips the re-download, and
/// <c>GroupAvatarState.None</c> is the only eviction path.
/// </summary>
public sealed class GroupAvatarCache : IGroupAvatarCache
{
    private const int MaxEntries = 256;
    private readonly BoundedLruCache<Guid, (string? Hint, string RefHash, byte[] Bytes)> _cache = new(MaxEntries);
    private readonly IServiceScopeFactory _scopeFactory;

    public GroupAvatarCache(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
    }

    public Task<byte[]?> GetAvatarAsync(
        ChannelId channelId, string? avatarHashHint = null, CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => GetAvatarCoreAsync(channelId, avatarHashHint, t), ct);

    private async Task<byte[]?> GetAvatarCoreAsync(ChannelId channelId, string? hint, CancellationToken ct)
    {
        if (hint is not null
            && _cache.TryGet(channelId.Value, out var hinted)
            && hinted.Hint == hint)
        {
            return hinted.Bytes;
        }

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
            // Same avatar, new hint — refresh the fast-path key without re-downloading.
            _cache.Set(channelId.Value, (hint, refHash, cached.Bytes));
            return cached.Bytes;
        }

        var reference = scope.ServiceProvider.GetRequiredService<IGroupAvatarReferenceSerializer>()
            .Deserialize(custom.Avatar.SerializedReference);
        if (reference.IsFailure)
        {
            return null;
        }

        // Peer-supplied blob endpoint: this fetch auto-fires in the background with zero
        // user interaction, so it fails closed — only the channel's relay or a
        // persona-linked relay may be dialed.
        var ownerId = scope.ServiceProvider.GetRequiredService<ICurrentPersonaService>()
            .CurrentPersona?.IdentityId;
        var linkedRelays = (await scope.ServiceProvider.GetRequiredService<IRelayDirectory>()
                .ListAsync(ct).ConfigureAwait(false))
            .Where(e => ownerId is { } oid && e.LinkedOwnerIdentityIds.Contains(oid))
            .Select(e => e.Endpoint)
            .ToArray();
        if (TrustedEndpointValidator.Validate(
                reference.Value.RelayEndpointUri ?? string.Empty, profile.RelayEndpoint, linkedRelays)
                != EndpointValidationResult.AllowedTrusted)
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
        var chunk = new byte[81920];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > GroupAvatarImageRules.MaxAvatarImageBytes)
            {
                return null;
            }
            buffer.Write(chunk, 0, read);
        }

        var bytes = buffer.ToArray();
        _cache.Set(channelId.Value, (hint, refHash, bytes));
        return bytes;
    }

    // Session teardown (vault lock / persona switch) disposes the session container;
    // clearing drops decrypted avatar bytes rather than leaving them reachable until GC.
    public void Dispose() => _cache.Clear();
}
