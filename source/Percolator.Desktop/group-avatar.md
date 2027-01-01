# Group avatar + group-invite enrichment — plan

Status: implemented. Scope: fix group-avatar rendering everywhere (sidebar list,
chat detail, inspector) and enrich the group-invite flyout with real profile
names + avatar pics. Working branch: `group-avatar` worktree off `main`
(65aa81a8).

## Refinement Status Gate

- [x] Lens 1: Scope & Feature Slice Framing — two narrow bug fixes only; no new
      features. A1/A3 are surgical repairs of merged code; A2 canonicalizes data
      written going forward; B reuses existing query services (no new ports).
- [x] Lens 2: Onion Architecture & Primitive Obsession — no new primitives:
      resolution produces a `Uri` consumed by the existing `BlobReference` VO;
      anchor stays `RelayEndpoint` VO; no flag args, no cast operators. Read
      paths stay on CQRS query services (rule 8); no new scoped-deps in
      singletons (A1 reuses the cache's per-call scope).
- [x] Lens 3: Threat Modeling & Security Posture — the fix *preserves* the
      `3000b4e8` SSRF intent: only path-absolute relative URIs
      (`/blobs/x`, no `//host` override) resolve, and only against the channel's
      own relay anchor; the resolved URI is re-validated by
      `TrustedEndpointValidator` before any dial. Absolute peer-supplied URIs
      still get full SSRF classification. Host/port equality re-checked
      post-resolution as defense-in-depth.
- [x] Lens 4: High-Value, Low-Brittle Unit Test Design — tests assert outcomes
      (bytes returned vs. null + no download), not call counts; the
      `//evil.example` override case proves the trust boundary; the
      non-canonical `RelayEndpoint` case proves fail-soft reads.
- [x] Lens 5: Cross-Layer Infrastructure Alignment — no port/schema changes;
      `RelayEndpoint.Create`/`ToUri`, `IBlobStorageService`,
      `IPeerProfileQueryService`, `IPersonaAvatarCache` are existing contracts.

Implementation Gate: UNLOCKED (user directed implementation of this plan).

## Issue A — group avatars broken everywhere (regression)

### Symptoms (user-reported)

- Group profile pic set at creation no longer renders in the unified
  conversation list, the chat-detail header, or the group inspector.
- "Change avatar" in the inspector appears to do nothing (set succeeds silently
  but the image never renders).

### Pipeline (verified end-to-end)

1. `GroupAvatarCache.GetAvatarCoreAsync` (session singleton, used by
   `ConversationStateService` for list/detail AND by
   `DesktopInspectorActionService.GetGroupAvatarBytesAsync` for the inspector):
   profile read → deserialize `EncryptedGroupAvatar.SerializedReference` →
   `TrustedEndpointValidator.Validate` → `IBlobStorageService.DownloadBlobAsync`
   → cache `(refHash, bytes)`.
2. `SqlGroupProfileQueryService` maps `ChatChannelEntity` via
   `SqliteChannelRepository.MapGroupProfileToDomain` — `GroupAvatarState.Custom`
   iff `GroupAvatarSerializedReference` non-empty. Write path
   (`MapGroupProfileToEntity`) verified: column written on insert+update.
3. `SetGroupAvatarAsync` → `CommitGroupMutationAsync` →
   `GroupChannel.SetAvatar` advances `CurrentEpoch` → relay commit + local
   `SaveGroupAndCredentialsAsync` → `GroupStateChangedApplicationEvent` →
   conversation reload. Persistence verified sound in code; the dev relay's
   Postgres DB was inspected and *does* contain `encrypted_avatar` /
   `encrypted_description` (pre-squash DB with all three migration rows), so the
   `8fea6fd4` migration squash is NOT implicated here (see Hazards).

### Root cause — `TrustedEndpointValidator` vs. path-relative `BlobUri`

`UnauthenticatedDeliveryEndpoint.UploadBlindBlob` returns
`BlobUri = $"/blobs/{blobId}"` — a **path-relative** URI (unchanged since
`c06912c3`, Nov 2026; a relay rebuild does not change it). That string is stored
verbatim in `BlobReference.RelayEndpointUri` inside the group's serialized
avatar reference.

Before the merge, `BlobStorageService.DownloadBlobAsync` served the uploader's
own avatar from its **local chunk store** fast path
(`_localChunkStore.HasBlobAsync`) — `RelayEndpointUri` was never consulted on a
local hit, so avatars rendered.

Commit `3000b4e8` (security hardening, arrived via the code-review merge)
inserted `TrustedEndpointValidator.Validate(...)` into `GroupAvatarCache`
*before* the download. `Validate` requires `UriKind.Absolute`; `"/blobs/x"`
fails parsing → `BlockedSsrf` → `null` — the local fast path is never reached.
Every avatar surface funnels through the one cache → broken everywhere.

### Latent bug this exposes (pre-existing, remote members)

Even without the gate, `DownloadBlobAsync` rejects a relative `RelayEndpointUri`
(`INVALID_RELAY_URI`) — so a **remote** member could never download a group
avatar. Group avatars have only ever rendered on the uploader's own device via
the local chunk cache. Fixing the gate alone restores only the old behavior;
resolving the relative URI against the channel's relay anchor additionally makes
remote-member fetches work.

### Fix A1 — resolve relative blob URIs against the channel relay anchor (cache)

In `GroupAvatarCache.GetAvatarCoreAsync`, after deserializing the reference:

- If `RelayEndpointUri` parses `UriKind.Absolute` → keep as-is.
- Else if it is a *path-absolute* form (`/blobs/x` — single leading `/`,
  **reject `//host/x`** which would override the host) and
  `profile.RelayEndpoint` is non-null → resolve
  `new Uri(anchor.ToUri(), rawUri)`; verify the resolved host (and port when the
  anchor carries one) still equals the anchor — resolution can never escape the
  trusted anchor by construction.
- Else → `null` (fail closed, unchanged).
- Then run `TrustedEndpointValidator.Validate` on the **resolved absolute** URI
  (uniform gate), and pass `reference with { RelayEndpointUri = resolved }` into
  `DownloadBlobAsync` so its absolute-URI check and remote dial both work.
  Old + new references are repaired — no data migration needed.

### Fix A2 — canonicalize `RelayEndpointUri` at upload (storage hygiene)

In `BlobStorageService.UploadBlobAsync`, the composed `BlobReference` currently
stores `response.BlobUri` verbatim. Store
`new Uri(relayUri, uploadResult.Value)` — relative responses become the
canonical absolute `percolator://host:port/blobs/id`. New references are then
absolute for remote members' payload-path fetches
(`ChatPayloadHandler`, `GroupRosterProfileSyncService` — both validator-gated).

### Fix A3 — `RelayEndpoint.Parse` must not kill the profile read

`SqlGroupProfileQueryService` builds the read model inline with
`RelayEndpoint.Parse(entity.RelayEndpoint)` — `Parse` **throws**
`ArgumentException` on a non-canonical stored value, which would fault
`GetGroupProfileAsync` (and `LoadGroupAsync` — hiding the *entire* group
inspector section). Use `RelayEndpoint.Create` → null fallback: a bad stored
endpoint degrades the anchor to null, not the whole read.

### Verification (tests)

- `GroupAvatarCacheTests`:
  - relative `/blobs/x` + anchor → resolves, downloads, returns bytes;
    `DownloadBlobAsync` receives the rewritten absolute reference.
  - `//evil.example/x` (scheme-relative host override) → null, no download.
  - absolute `percolator://attacker...` → still `BlockedSsrf`, no download
    (existing test keeps passing).
- `BlobStorageService` tests: upload stores absolute
  `percolator://host:port/blobs/id` when the relay returns a relative URI;
  absolute responses preserved.
- `SqlGroupProfileQueryService`: non-canonical stored `RelayEndpoint` →
  read model `RelayEndpoint == null`, no throw.

## Issue B — group-invite flyout lacks profile names and pics

### Findings (research)

`LoadInviteCandidatesAsync` (unchanged since `39997811`, pre-merge) builds
candidates as `PeerInviteCandidateModel(c.IdentityId, c.DisplayName,
avatarByPeer[...])` where:

- `c.DisplayName` = `PeerContactSummaryReadModel.DisplayName` ←
  `PeerContacts.Nickname`. In production `Nickname` is only ever set to
  `envelope.SenderIdentityId.ToString()` — a GUID string — by
  `HandshakeResponder` (`ContactRequestCoordinator`); no production path calls
  `PeerContact.SetNickname`. So names render as GUIDs, never profile names.
- `AvatarBytes` is read off `_conversations.Conversations` direct rows, which
  only exist for peers with a direct channel — a contact reachable only via
  groups gets no pic even when a cached avatar blob exists.

The **group-creation** contact picker already does the right thing:
`GroupCreationDialogViewModel.RefreshContactsForSelectedRelay` resolves
`enriched.DisplayName` (nickname → profile → truncated id) + `AvatarBytes` via
the conversation-state enrichment (`PeerProfiles` + `IPersonaAvatarCache`).

### Fix B — enrich invite candidates with profile data

In `ProfileInspectorViewModel.LoadInviteCandidatesAsync`:

- Fetch `IInspectorActionService.GetPeerProfilesAsync(personaId, candidateIds)`
  (same call `LoadGroupAsync` already makes for members) → use
  `profile.DisplayName` when non-empty, else the contact's `DisplayName`
  fallback.
- Fetch `IPersonaAvatarCache.GetPeerAvatarAsync(personaId, c.IdentityId)` per
  candidate (mirroring `LoadGroupAsync`'s member-avatar loop; cache is
  revision-keyed, reads local blob cache + inline-avatar fallback) — replaces
  the direct-conversations-only `avatarByPeer` map so pics work for
  group-only contacts too.
- `PeerInviteCandidateModel` already carries `AvatarBytes` — no model/view
  changes needed. `ShowInviteEmptyState` behavior unchanged.

### Verification (tests)

- `ProfileInspectorViewModelTests`: candidates show profile `DisplayName` over
  the GUID nickname; `AvatarBytes` populated from the avatar cache; member
  exclusion and `ShowInviteEmptyState` preserved.

## Hazards / notes (not blocking)

- `8fea6fd4` squashed the two incremental Postgres migrations into
  `InitialRelaySchema`. Existing relay DBs (like the dev compose stack, verified
  via psql) already have the columns — but any DB created between
  `InitialRelaySchema` and the squashed incrementals *and* later rebuilt would
  be fine too; only a DB whose history predates `InitialRelaySchema` and never
  applied the incrementals would lack them (impossible in practice — the
  incrementals can't apply without the base). Real hazard is only conceptual:
  deleted applied-migration rows are ignored by EF — harmless.
- `473f131d` (`IAvatarImageProcessor` extraction) was fully reverted by merge
  `792fc2d3` — dead code path, unrelated.
- `GroupAvatarChangedApplicationEvent` exists but has no desktop subscriber;
  `SetGroupAvatarAsync` still publishes `GroupStateChangedApplicationEvent`
  which drives the reload — sufficient for now.
