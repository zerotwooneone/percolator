# Simulator Avatar Retrieval — Implementation Plan

**Status**: `⬜ Tickets refined — pending review gate`
**Worktree**: `percolator\sim-avatars` (branch `sim-avatars`, cut from `beff5a46`)
**Owner**: TBD — merged to `main` ONLY with explicit user approval.

## Intent

Surface retrieved peer profile pictures in the Simulator UI. The production pipeline is already
end-to-end, INCLUDING local persistence of downloaded avatar ciphertext in `LocalFileChunkStore`.
The remaining gaps are (a) no read model exposes avatar bytes to hosts, (b) the Simulator has no
avatar surface for remote peers, and (c) `ChatPayloadHandler` downloads avatar blobs without the
endpoint-trust gate the group-roster path applies.

## Current State (verified on `sim-avatars`)

**Pipeline that already works:**
- Publish: `ProfileSyncWorkflow` encrypts avatar PNG via `IBlobCryptoService.EncryptAndPackageAsync`,
  uploads the blind blob, and stores `BlobReference` in `ProfileMetadata` (`avatar_bytes` /
  `avatar_reference` in `profile.proto`). `SimulatedPersonaHost` uploads its identicon as a blind
  avatar blob at revision 1.
- Retrieve: `ChatPayloadHandler` (`ChatPayloadHandler.cs:388-398`, 1:1 ProfileCapability) and
  `GroupRosterProfileSyncService` (`GroupRosterProfileSyncService.cs:193-230`, group rosters)
  decrypt `ProfileMetadata`, persist `PeerProfileRecord` + `PeerProfileSourceSnapshot`, and call
  `IBlobStorageService.DownloadBlobAsync` for `AvatarReference`.
- **Downloaded ciphertext is already persisted**: `BlobStorageService.DownloadBlobAsync`
  (`BlobStorageService.cs:199-223`) fast-paths through `ILocalChunkStore` and saves every fetched
  ciphertext blob via `_localChunkStore.SaveBlobAsync`. `LocalFileChunkStore`
  (`Infrastructure/Plugins/BlobStorage/LocalFileChunkStore.cs`) is a durable file-backed cache
  keyed by content-hash `BlobId`, registered singleton in
  `InfrastructureServiceCollectionExtensions.cs:432`. The integration harness already consumes this
  read-side pattern (`DirectChatScenarioDriver.cs:323-339`: `IsCachedLocally` → `DownloadBlobAsync`
  → stream → bytes).
- `BlobDownloadResult` (`BlobTransferModels.cs:27-30`) is `(Stream ContentStream, string MimeType,
  long ContentLength)` — plaintext is a stream, not `byte[]`.

**Corrections to the original plan draft:**
1. ~~"Blob-downloaded bytes are discarded"~~ — false. The decrypted *stream* is discarded, but the
   ciphertext is durably cached by `DownloadBlobAsync` itself. No new persistence layer is needed.
2. ~~"with `TrustedEndpointValidator` gating" at both retrieve sites~~ — only
   `GroupRosterProfileSyncService.cs:202` validates. `ChatPayloadHandler.cs:388-398` downloads
   unconditionally inside a bare try/catch.
3. ~~`RelayEndpointFallback.Canonical` in the share path~~ — the fallback lives in ingress
   (`HandshakeResponder.cs:270`, `InboundIngressPipeline.cs:367,480`). The actual defect in
   `PersonaNodeFacade.ApproveInboundRequestAsync` is `ShareProfileWithPeerAsync(relayEndpoint: null)`
   → `ProfileSyncWorkflow.cs:305` falls back to `GetDirectByPeerAsync`, which is ambiguous on
   multi-relay topologies and can target a channel keyed to the wrong relay identity.
4. `IPeerProfileQueryService` is already registered for simulator hosts at
   `SimulatedPersonaHost.cs:255` (`AddScoped<IPeerProfileQueryService, PeerProfileQueryService>`);
   the Application root registers the concrete type (`ApplicationServiceCollectionExtensions.cs:62`).

**Remaining gaps:**
1. **No byte-level read path** — `IPeerProfileQueryService.GetProfileAsync` returns
   `PeerProfileReadModel` with `HasAvatar` (bool) only; no `GetAvatarAsync` equivalent.
2. **No Simulator surface** — `ConversationSummaryReadModel`, `PendingInboundRequestReadModel`,
   `ChatMessageReadModel`, and the PersonaInspector tabs carry no peer-avatar field;
   `PngBytesToBitmapConverter` exists and binds `IdenticonPng` (the local identicon, not retrieved
   avatars).
3. **`ChatPayloadHandler` avatar download is ungated** (see correction 2).
4. **`ApproveInboundRequestAsync` relay-endpoint ambiguity** (see correction 3).

## Decisions (locked)

- **AV-1 storage shape**: **Option C — reuse the existing blob cache.** No `AvatarBytes` column on
  `peer_profiles`, no `IPeerAvatarStore`. `PeerProfileRecord.AvatarReference` + `IBlobStorageService`
  + durable `LocalFileChunkStore` already provide persistence; blobs are content-addressed so bytes
  are inherently tied to the `AvatarReference` stored atomically with `Revision` — stale-revision
  overwrite is impossible because the reference IS the address. Inline-only avatars
  (`AvatarReference == null`, `Metadata.AvatarBytes != null`) are already persisted in
  `PeerProfileSnapshotEntity.MetadataBlob` and served via a snapshot fallback in the query service.
- **Endpoint gate**: add `TrustedEndpointValidator` gating to `ChatPayloadHandler`'s avatar download
  (mirroring `GroupRosterProfileSyncService.cs:195-209`), AND re-validate `RelayEndpointUri` at
  query time before any fetch — a stored `BlobReference` is peer-supplied and must never be dialed
  unless `AllowedTrusted`.
- **Surfaces**: conversation roster, inbound-request rows, and transcript senders. Persona rail
  unchanged (a persona's own avatar IS its `IdenticonPng`, already bound).
- **Limits**: avatar PNG hard cap = **512 KiB** (`MaxAvatarBytes`); PNG magic sniff
  (`89 50 4E 47 0D 0A 1A 0A`) in the query service; converter keeps try/catch → null fallback.
- **Avatar buffering**: **no UI state service.** `UiStateService.spec.md` [UISS-001] only
  justifies state services for mutable shared state coordinated across ≥2 ViewModels; avatar
  bytes are immutable content-addressed payloads already funneled through `IPersonaNodeFacade`,
  and no peer-profile-changed event exists to drive reactive invalidation. Instead:
  (a) a **bounded LRU byte cache** on `PersonaNodeFacade` — `PersonaAvatarPngCache`, max **64**
  entries per persona, keyed `peerId`, guarded by `Revision`, caches both hits and nulls;
  (b) a static `ConditionalWeakTable<byte[], Bitmap>` in `PngBytesToBitmapConverter` — entries
  die with their byte[] keys, so the decode cache is inherently bounded by the LRU above.

## Refinement Status Gate

- [x] Lens 1: Scope & Feature Slice Framing
- [x] Lens 2: Onion Architecture & Primitive Obsession
- [x] Lens 3: Threat Modeling & Security Posture
- [x] Lens 4: High-Value, Low-Brittle Unit Test Design
- [x] Lens 5: Cross-Layer Infrastructure Alignment

Implementation Gate: UNLOCKED (user-approved; merge-to-`main` gate still applies)

(All five lenses evaluated and decisions locked with the user; gate unlocks only on explicit
user approval — same hard gate as the merge-to-`main` rule.)

## Lens Passes (per `architectural-plan-refinement`)

### Scope
- IN: `GetAvatarAsync` query port + impl; `ChatPayloadHandler` avatar-endpoint gate; the
  `ApproveInboundRequestAsync` `relayEndpoint` fix; Simulator read-model fields + facade method +
  AXAML bindings with icon fallback.
- OUT: avatar editing/upload UX beyond the existing identicon flow; Desktop app avatar surfacing;
  new wire formats; new persistence schema of any kind.

### Onion Architecture
- No persistence-layer changes whatsoever (Option C).
- Query side: extend `IPeerProfileQueryService` with
  `Task<byte[]?> GetAvatarAsync(ownerId, peerId, ct)` — thin Application pass-through over
  `IPeerProfileRepository` + `IBlobStorageService` + `IRelayDirectory`; no domain logic in hosts.
- Write side: `ChatPayloadHandler` gains only the validation gate (uses existing
  `ValidatePeerEndpointAsync` + `GetChannelRelayEndpointAsync` helpers).
- Simulator: `IPersonaNodeFacade.GetPeerAvatarAsync` + `AvatarPng` fields on the three read models;
  views bind via existing `PngBytesToBitmapConverter`, falling back to existing emoji icons.

### Threat Modeling
- **Untrusted PNG bytes in UI decode**: cap ≤ 512 KiB at read (`PlaintextSizeBytes`/`ContentLength`
  pre-check + capped stream copy); PNG magic sniff before returning bytes; `Bitmap` decode remains
  inside converter try/catch.
- **Endpoint trust**: `TrustedEndpointValidator` gating at ingest (ChatPayloadHandler) AND at query
  time. The read path is additionally cache-only (`IsCachedLocally` gate — reads never dial the
  network); validation remains as defense-in-depth for the check/fetch race. A `RelayEndpointUri`
  that is not `AllowedTrusted` is never dialed — not even "for cache."
  NOTE: sim relays are `percolator://127.0.0.1:*` (loopback) — validation MUST pass the
  owner-linked `linkedRelays` set because trusted-relay matching is evaluated before the
  private-IP block (`TrustedEndpointValidator.cs:63-68`).
- **Revision monotonicity**: `AvatarReference` is written atomically with `Revision`; blob bytes are
  content-addressed; inline fallback ties by `Metadata.Revision == record.Revision`.
- **SSRF**: stored peer-supplied `RelayEndpointUri` is re-validated at fetch time; a reference that
  is `BlockedSsrf` or `RequiresUserConsent` yields null → icon fallback.
- **Resource bounds**: avatar memory is capped at `64 × ≤512 KiB ≈ 32 MiB` per persona via the LRU;
  the converter's `ConditionalWeakTable` cannot outlive the byte[] keys it decodes.

### Unit Testing
- `ProfileSecurityAndQueryTests`: update ctor; new `GetAvatarAsync` cases (cached blob, inline
  fallback, untrusted URI not fetched, oversized blob, absent profile).
- New `StubBlobStorageService` test double (call counter + settable result) in
  `Percolator.Application.Tests/TestDoubles`.
- `ChatPayloadHandlerTests`: gate regression — trusted avatar URI downloads once; untrusted URI
  does not call `DownloadBlobAsync` and does not fail ingestion. Extend `FakeBlobStorageService`
  with `DownloadCallCount` + settable `DownloadResult`.
- No test-only hooks or synthetic entities in production paths (anti-shortcut-discipline).

### Infrastructure Alignment
- No schema changes; no new DI registrations (`IPeerProfileQueryService` already scoped for sim
  hosts at `SimulatedPersonaHost.cs:255`; `IBlobStorageService`/`IRelayDirectory`/`IPeerProfileRepository`
  already registered via `AddBlobStorageInfrastructure` / `AddAuthenticatedInfrastructure`).

## Implementation Tickets

### T-1 — Query port: `GetAvatarAsync`

**`source/Percolator.Application/Ports/IPeerProfileQueryService.cs`** — add to `IPeerProfileQueryService`
(after `GetProfilesAsync`, line 23):

```csharp
    Task<byte[]?> GetAvatarAsync(PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default);
```

`PeerProfileReadModel` is unchanged.

### T-2 — `PeerProfileQueryService.GetAvatarAsync` implementation

**`source/Percolator.Application/Profiles/PeerProfileQueryService.cs`** — full replacement:

```csharp
using Microsoft.Extensions.Logging;
using Percolator.Application.Ports;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Profiles;
using Percolator.PluginSdk.Security;

namespace Percolator.Application.Profiles;

public sealed class PeerProfileQueryService : IPeerProfileQueryService
{
    private const int MaxAvatarBytes = 512 * 1024;
    private static readonly byte[] PngMagic = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    private readonly IPeerProfileRepository _repository;
    private readonly IBlobStorageService _blobStorage;
    private readonly IRelayDirectory _relayDirectory;
    private readonly ILogger<PeerProfileQueryService> _logger;

    public PeerProfileQueryService(
        IPeerProfileRepository repository,
        IBlobStorageService blobStorage,
        IRelayDirectory relayDirectory,
        ILogger<PeerProfileQueryService> logger)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _blobStorage = blobStorage ?? throw new ArgumentNullException(nameof(blobStorage));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // ... GetProfileAsync and GetProfilesAsync unchanged ...

    public async Task<byte[]?> GetAvatarAsync(PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        var record = await _repository.GetByPeerIdAsync(ownerIdentityId, peerId, ct).ConfigureAwait(false);
        if (record is null)
        {
            return null;
        }

        if (record.AvatarReference is { } avatarRef &&
            !string.IsNullOrWhiteSpace(avatarRef.RelayEndpointUri) &&
            avatarRef.PlaintextSizeBytes <= MaxAvatarBytes &&
            _blobStorage.IsCachedLocally(avatarRef.Id))
        {
            // Cache-only read path: IsCachedLocally guarantees DownloadBlobAsync takes the
            // local fast path (BlobStorageService.cs:199-202). A CQRS read must never dial the
            // network — cold misses rely on the ingest-time download having succeeded.
            var linkedRelays = (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
                .Where(entry => entry.LinkedOwnerIdentityIds.Contains(ownerIdentityId))
                .Select(entry => entry.Endpoint)
                .ToArray();

            if (TrustedEndpointValidator.Validate(avatarRef.RelayEndpointUri, channelRelayEndpoint: null, linkedRelays)
                == EndpointValidationResult.AllowedTrusted)
            {
                var download = await _blobStorage.DownloadBlobAsync(new BlobDownloadRequest(avatarRef), ct: ct).ConfigureAwait(false);
                if (download.IsSuccess)
                {
                    var bytes = await ReadCappedPngAsync(download.Value!, ct).ConfigureAwait(false);
                    if (bytes is not null)
                    {
                        return bytes;
                    }
                }
            }
            else
            {
                _logger.LogWarning(
                    "Skipped avatar fetch for {PeerId}: avatar RelayEndpointUri {Endpoint} is not trusted.",
                    peerId, avatarRef.RelayEndpointUri);
            }
        }

        // Inline-avatar fallback: snapshot metadata at the record's revision already persists
        // Metadata.AvatarBytes via PeerProfileMetadataStorageSerializer.
        var snapshots = await _repository.GetSourceSnapshotsAsync(ownerIdentityId, peerId, ct).ConfigureAwait(false);
        var inline = snapshots
            .Where(s => s.Metadata.Revision == record.Revision)
            .Select(s => s.Metadata.AvatarBytes)
            .FirstOrDefault(b => b is { Length: > 0 and <= MaxAvatarBytes } && HasPngMagic(b));

        return inline;
    }

    private static async Task<byte[]?> ReadCappedPngAsync(BlobDownloadResult result, CancellationToken ct)
    {
        await using var stream = result.ContentStream;

        if (result.ContentLength <= 0 || result.ContentLength > MaxAvatarBytes)
        {
            return null;
        }

        using var ms = new MemoryStream();
        var buffer = new byte[64 * 1024];
        var total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxAvatarBytes)
            {
                return null;
            }
            await ms.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }

        var bytes = ms.ToArray();
        return HasPngMagic(bytes) ? bytes : null;
    }

    private static bool HasPngMagic(byte[] bytes) =>
        bytes.Length >= PngMagic.Length && bytes.AsSpan(0, PngMagic.Length).SequenceEqual(PngMagic);
}
```

Notes for the implementor: keep the existing `GetProfileAsync`/`GetProfilesAsync` bodies verbatim.
`System.Linq` is needed for `Where`/`Select`/`FirstOrDefault`; `System.IO` for `MemoryStream`.

### T-3 — `ChatPayloadHandler`: gate avatar download on endpoint trust

**`source/Percolator.Apps.Chat/Ingress/ChatPayloadHandler.cs`** — replace lines 388-398 (the
`if (decrypted.AvatarReference != null) { try { await _blobStorage.DownloadBlobAsync(...) ... } }`
block) with:

```csharp
        if (decrypted.AvatarReference is { } avatarRef)
        {
            if (string.IsNullOrWhiteSpace(avatarRef.RelayEndpointUri))
            {
                _logger.LogWarning(
                    "Skipped avatar download for channel {ChannelId}: avatar RelayEndpointUri was empty.",
                    context.ChannelId);
            }
            else
            {
                var channelRelayEndpoint = await GetChannelRelayEndpointAsync(context.ChannelId, ct).ConfigureAwait(false);
                var avatarValidation = await ValidatePeerEndpointAsync(
                    avatarRef.RelayEndpointUri, channelRelayEndpoint, context.RecipientIdentityId, ct).ConfigureAwait(false);

                if (avatarValidation != EndpointValidationResult.AllowedTrusted)
                {
                    _logger.LogWarning(
                        "Skipped avatar download for channel {ChannelId}: avatar RelayEndpointUri {Endpoint} is not trusted.",
                        context.ChannelId, avatarRef.RelayEndpointUri);
                }
                else
                {
                    try
                    {
                        await _blobStorage.DownloadBlobAsync(new BlobDownloadRequest(avatarRef), ct: ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // Non-fatal: avatar blob fetch failure must not reject valid profile capability ingestion
                    }
                }
            }
        }
```

No other lines in this file change. `GetChannelRelayEndpointAsync` (line 135) and
`ValidatePeerEndpointAsync` (line 147) already exist.

### T-4 — `ApproveInboundRequestAsync`: pass requester route `RelayEndpoint`

**`source/Percolator.Simulator/Features/Nodes/PersonaNodeFacade.cs`** — inside
`ApproveInboundRequestAsync`, in the existing `try` block around `ShareProfileWithPeerAsync`
(lines 341-349), resolve the routing capability the accept path just required and pass its
endpoint:

```csharp
        try
        {
            var routingRepo = scope.ServiceProvider.GetRequiredService<IPeerMailboxRoutingRepository>();
            var route = await routingRepo.GetByPeerIdAsync(PublicIdentityId, requesterId, ct).ConfigureAwait(false);
            var profileSync = scope.ServiceProvider.GetRequiredService<IProfileSyncWorkflow>();
            var shareRes = await profileSync.ShareProfileWithPeerAsync(
                PublicIdentityId, requesterId, _personaHost.ProfileRevision,
                relayEndpoint: route?.RelayEndpoint, ct: ct).ConfigureAwait(false);
```

(`route` is guaranteed non-null on the success path — `InboundConnectionWorkflow.AcceptRequestAsync`
fails with `MISSING_RELAY_ENDPOINT` when no routing capability exists — but `route?.RelayEndpoint`
keeps the share attempt robust anyway; a null endpoint preserves today's fallback.)

### T-5 — Facade read method: `GetPeerAvatarAsync`

**`source/Percolator.Simulator/Features/Nodes/IPersonaNodeFacade.cs`** — add next to
`GetPeerProfileDisplayNameAsync` (line 93):

```csharp
    Task<byte[]?> GetPeerAvatarAsync(PublicIdentityId peerId, CancellationToken ct = default);
```

**`source/Percolator.Simulator/Features/Nodes/PersonaNodeFacade.cs`** — implement beside
`GetPeerProfileDisplayNameAsync` (lines 985-991):

```csharp
    public async Task<byte[]?> GetPeerAvatarAsync(PublicIdentityId peerId, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var profileQuery = scope.ServiceProvider.GetRequiredService<IPeerProfileQueryService>();
        return await GetAvatarPngCachedAsync(profileQuery, peerId, ct).ConfigureAwait(false);
    }
```

**`source/Percolator.Simulator/Features/Nodes/PersonaAvatarPngCache.cs`** (new file, `internal`,
same folder/namespace — `Percolator.Simulator.Features.Nodes`, `using Percolator.Domain.Identities;`):

```csharp
/// <summary>
/// Bounded LRU cache of decoded peer avatar PNG bytes for one persona. Keyed by peer and
/// guarded by profile revision so a newer profile never serves stale bytes. Caches both
/// hits and misses (null) — a null entry suppresses repeated queries for avatar-less peers.
/// </summary>
internal sealed class PersonaAvatarPngCache
{
    private const int MaxEntries = 64;

    private readonly object _lock = new();
    private readonly Dictionary<PublicIdentityId, Entry> _entries = new();
    private readonly LinkedList<PublicIdentityId> _mru = new();

    private sealed record Entry(uint Revision, byte[]? Png, LinkedListNode<PublicIdentityId> Node);

    public bool TryGet(PublicIdentityId peerId, uint revision, out byte[]? png)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(peerId, out var entry) && entry.Revision == revision)
            {
                _mru.Remove(entry.Node);
                _mru.AddFirst(entry.Node);
                png = entry.Png;
                return true;
            }

            png = null;
            return false;
        }
    }

    public void Set(PublicIdentityId peerId, uint revision, byte[]? png)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(peerId, out var existing))
            {
                _mru.Remove(existing.Node);
            }

            var node = _mru.AddFirst(peerId);
            _entries[peerId] = new Entry(revision, png, node);

            while (_entries.Count > MaxEntries && _mru.Last is { } tail)
            {
                _entries.Remove(tail.Value);
                _mru.RemoveLast();
            }
        }
    }
}
```

Add to `PersonaNodeFacade` (field beside `_events`, line 50):

```csharp
    private readonly PersonaAvatarPngCache _avatarCache = new();
```

Add private helper on `PersonaNodeFacade` (used by all three populate paths in T-6):

```csharp
    private async Task<byte[]?> GetAvatarPngCachedAsync(
        IPeerProfileQueryService profileQuery, PublicIdentityId peerId, CancellationToken ct)
    {
        var profile = await profileQuery.GetProfileAsync(PublicIdentityId, peerId, ct).ConfigureAwait(false);
        if (profile is null)
        {
            return null;
        }

        if (_avatarCache.TryGet(peerId, profile.Revision, out var cached))
        {
            return cached;
        }

        var png = await profileQuery.GetAvatarAsync(PublicIdentityId, peerId, ct).ConfigureAwait(false);
        if (png is not null || !profile.HasAvatar)
        {
            // Only negative-cache when the peer genuinely has no avatar. A transient
            // IsCachedLocally miss (blob still downloading / relay offline at ingest) must
            // not pin null for the whole revision — the next read retries the cache gate.
            _avatarCache.Set(peerId, profile.Revision, png);
        }

        return png;
    }
```

Cache lifetime = facade lifetime = persona lifetime (facades are created once per persona in
`SimulatorTopologyStateService` and destroyed on node removal) — teardown isolation is automatic.

### T-6 — Simulator read models + facade population

**`source/Percolator.Simulator/Features/Nodes/NodeModels.cs`** — add trailing optional fields:

- `PendingInboundRequestReadModel`: `byte[]? AvatarPng = null` (after `RequestedAtUtc`).
- `ConversationSummaryReadModel`: `byte[]? AvatarPng = null` (after `RemotePeerId`).
- `ChatMessageReadModel`: `byte[]? SenderAvatarPng = null` (after `IsEdited`).

**`source/Percolator.Simulator/Features/Nodes/PersonaNodeFacade.cs`**:

- `GetConversationsAsync` (line 376): after building `summaries`/`list`, resolve
  `var profileQuery = scope.ServiceProvider.GetService<IPeerProfileQueryService>();` and, when
  non-null, for each item with `RemotePeerId != null` replace it with
  `item with { AvatarPng = await GetAvatarPngCachedAsync(profileQuery, item.RemotePeerId.Value, ct) }`.
- `GetPendingInboundRequestsAsync` (line 316): resolve `IPeerProfileQueryService` in the same scope;
  map each contact with `AvatarPng = await GetAvatarPngCachedAsync(profileQuery, c.RemotePeerId, ct)`.
- `GetTranscriptAsync` (line 412): resolve `IPeerProfileQueryService`; collect distinct remote
  author ids (`m.AuthorId != PublicIdentityId`); fetch each once via `GetAvatarPngCachedAsync` into a
  `Dictionary<PublicIdentityId, byte[]?>`; set
  `SenderAvatarPng = m.AuthorId == PublicIdentityId ? IdenticonPng : map.GetValueOrDefault(m.AuthorId)`.
  (`IdenticonPng` is a direct member of `PersonaNodeFacade` at line 55, delegating to
  `_personaHost.IdenticonPng` — usable unqualified.)

### T-7 — AXAML surfaces + converter decode cache (icon fallback)

**`source/Percolator.Simulator/Converters/PngBytesToBitmapConverter.cs`**: cache decoded
`Bitmap`s per byte-array instance so repeated binding evaluations and multiple bound Images
referencing the same `byte[]` (e.g. transcript senders sharing an author's array) decode once.
`ConditionalWeakTable` keys are weak — entries are GC'd with their byte[] keys, so the cache
is inherently bounded by the live read-model bytes (themselves bounded by `PersonaAvatarPngCache`):

```csharp
using System.Runtime.CompilerServices;

public sealed class PngBytesToBitmapConverter : IValueConverter
{
    public static readonly PngBytesToBitmapConverter Instance = new();

    private readonly ConditionalWeakTable<byte[], Bitmap> _decoded = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is byte[] bytes && bytes.Length > 0)
        {
            try
            {
                return _decoded.GetValue(bytes, static b =>
                {
                    using var ms = new MemoryStream(b, writable: false);
                    return new Bitmap(ms);
                });
            }
            catch
            {
                return null;
            }
        }

        return null;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
```

Views use `IsVisible="{Binding X, Converter={x:Static ObjectConverters.IsNotNull}}"`.

- **`PersonaConversationsTabView.axaml`** (conversation item template, line 28-47): add
  `xmlns:converters="using:Percolator.Simulator.Converters"` and a `UserControl.Resources` block
  declaring `<converters:PngBytesToBitmapConverter x:Key="PngBytesToBitmapConverter" />`. In the
  roster item `Grid ColumnDefinitions="Auto,*"`, add a 20x20 rounded `Border`+`Image` bound to
  `AvatarPng` (same grid cell as the emoji `TextBlock`s, declared AFTER them so it renders on top),
  `IsVisible` = `AvatarPng IsNotNull`. The existing 👥/💬 emoji TextBlocks stay — they show
  whenever `AvatarPng` is null (including all group rows).
- **`PersonaConversationsTabView.axaml`** (message item template, line 105+): header grid
  `ColumnDefinitions` `Auto,*,Auto` → `Auto,Auto,*,Auto`; insert 20x20 avatar `Border`+`Image`
  bound to `SenderAvatarPng` (`IsVisible` IsNotNull) at column 0; `SenderDisplayName` moves to
  column 1, timestamp to 2, badge to 3.
- **`PersonaInboundRequestsTabView.axaml`** (request item template, line 59-66): same converters
  xmlns + resource; overlay a 24x24 avatar `Image` bound to `AvatarPng` (IsNotNull) in
  `Grid.Column="0"` after the existing 👤 `TextBlock` so the emoji remains the fallback.
- `TopologyRailView.axaml` / `PersonaSummary` / `PersonaRailItemViewModel`: **no change** — the
  rail shows the persona's own avatar, which is `IdenticonPng` (already bound at line 177).

### T-8 — Tests + test-double updates

- **`Percolator.Application.Tests/TestDoubles/StubBlobStorageService.cs`** (new): `IBlobStorageService`
  impl with `public int DownloadCallCount`, `public bool CachedResult { get; set; }` returned from
  `IsCachedLocally`, and `public DomainResult<BlobDownloadResult>? NextDownloadResult`,
  default `Failure(new DomainError("BLOB_STORAGE_UNAVAILABLE", ...))` — mirror the shape of
  `Percolator.Apps.Chat.Tests/TestDoubles/FakeBlobStorageService.cs`.
- **`Percolator.Apps.Chat.Tests/TestDoubles/FakeBlobStorageService.cs`**: add
  `public int DownloadCallCount { get; private set; }` (increment in `DownloadBlobAsync`) and
  `public DomainResult<BlobDownloadResult>? NextDownloadResult { get; set; }` returned when set.
- **`ProfileSecurityAndQueryTests.cs:24`**: `new PeerProfileQueryService(_profileRepo, _blobStorage,
  _relayDirectory, NullLogger<PeerProfileQueryService>.Instance)` with `_blobStorage = new
  StubBlobStorageService()` and `_relayDirectory = new FakeRelayDirectory()` in `SetUp`.
- New tests in `ProfileSecurityAndQueryTests`:
  1. `GetAvatarAsync` returns bytes when record has trusted `AvatarReference`, the stub reports
     `CachedResult = true`, and stub returns a PNG stream (seed `FakeRelayDirectory` entry linked to owner matching
     `RelayEndpoint.Create("percolator://relay.example.com")`; `RelayDirectoryEntry` ctor shape at
     `InboundConnectionWorkflowTests.cs:60-65`).
  2. Returns null and `DownloadCallCount == 0` when `RelayEndpointUri` is not a linked relay.
  3. Returns null and `DownloadCallCount == 0` on cache miss (`CachedResult = false`) even for a
     trusted URI — the read path never dials the network.
  4. Returns inline `Metadata.AvatarBytes` (PNG-magic, ≤ cap) from a revision-matching snapshot
     when `AvatarReference == null` OR when the blob is not cached.
  5. Returns null for absent profile and for `ContentLength > MaxAvatarBytes`.
- **`ChatPayloadHandlerTests`**: model on
  `HandleInboundAsync_ProfileCapability_NewerRevision_FetchesDecryptsAndPersistsProfile` (line 801).
  Set `_profileManager.OnDecryptProfile` to return `ProfileMetadata` with an `AvatarReference`
  whose `RelayEndpointUri` equals the seeded relay → assert `blobStorage.DownloadCallCount == 1`.
  Variant with `RelayEndpointUri = "percolator://untrusted.example.com"` (NOT seeded) → assert
  `DownloadCallCount == 0` and `result.IsSuccess` (ingestion not rejected).
- **`Percolator.Simulator.Tests/PersonaAvatarPngCacheTests.cs`** (new, NUnit + FluentAssertions,
  same style as `PngBytesToBitmapConverterTests`; `PersonaAvatarPngCache` is `internal` so add
  `[assembly: InternalsVisibleTo("Percolator.Simulator.Tests")]` to the Simulator project if not
  already present — check `source/Percolator.Simulator/Properties/AssemblyInfo.cs` first):
  1. `TryGet` returns cached bytes after `Set` (hit promotes entry to MRU).
  2. `TryGet` misses when stored `Revision` differs (stale entry never served).
  3. `Set` with `png: null` still caches — `TryGet` hits and returns `out png == null`
     (suppresses repeat queries for avatar-less peers).
  4. After `Set`-ing 65 distinct peers, the first-inserted peer is evicted (miss) and the
     most-recently-used entries survive.
- **`PngBytesToBitmapConverterTests`**: existing tests must stay green (same `byte[]` instance
  now returns the *same* `Bitmap` instance — add a test asserting reference equality across two
  `Convert` calls on one array; distinct-but-equal arrays each get their own decode).
- `GroupRosterProfileSyncServiceTests`, `SqlitePeerProfileRepositoryTests`,
  `PeerProfileMetadataStorageSerializerTests`: **no changes**.

## Verification Gate (before merge)

- `dotnet build source/Percolator.sln` clean.
- `dotnet test` on `Percolator.Application.Tests`, `Percolator.Apps.Chat.Tests`,
  `Percolator.Simulator.Tests`, `Percolator.Infrastructure.Tests`; `ApplicationIntegrationTests`
  8/8 green.
- Self-review vs. `anti-shortcut-discipline` invariants + QMS Workflow B findings report.
- Manual sim check: 1 exchange + 2 personas, approve inbound request → peer avatar visible in
  conversation roster, inbound-request row, and transcript messages (identicon/emoji otherwise).
- **HARD GATE: stop and ask for explicit approval before merging to `main`.**
