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

        // The relay advertises a path-relative blob URI ("/blobs/{id}"). Resolve it
        // against the channel's own relay anchor: a path-only form can only ever
        // dial the anchor itself, so it inherits the anchor's trust. Host-carrying
        // relative forms ("//host/path") are rejected — they would let a peer
        // redirect the dial off-anchor.
        var effectiveReference = reference.Value;
        if (!Uri.TryCreate(effectiveReference.RelayEndpointUri, UriKind.Absolute, out var dialUri))
        {
            var rawUri = effectiveReference.RelayEndpointUri;
            if (profile.RelayEndpoint is not { } anchor
                || rawUri is not { Length: > 1 }
                || !rawUri.StartsWith('/')
                || rawUri.StartsWith("//"))
            {
                return null;
            }

            dialUri = new Uri(anchor.ToUri(), rawUri);
            if (!dialUri.Host.Equals(anchor.Host, StringComparison.OrdinalIgnoreCase)
                || (anchor.Port.HasValue && dialUri.Port != anchor.Port.Value))
            {
                return null;
            }

            effectiveReference = effectiveReference with { RelayEndpointUri = dialUri.AbsoluteUri };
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
                effectiveReference.RelayEndpointUri!, profile.RelayEndpoint, linkedRelays)
                != EndpointValidationResult.AllowedTrusted)
        {
            return null;
        }

        var download = await scope.ServiceProvider.GetRequiredService<IBlobStorageService>()
            .DownloadBlobAsync(new BlobDownloadRequest(effectiveReference), ct: ct).ConfigureAwait(false);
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
        _cache.Set(channelId.Value, (refHash, bytes));
        return bytes;
    }

    // Session teardown (vault lock / persona switch) disposes the session container;
    // clearing drops decrypted avatar bytes rather than leaving them reachable until GC.
    public void Dispose() => _cache.Clear();
}
