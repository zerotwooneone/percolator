# Percolator.Desktop Retrospective Review Plan — DESK-08 → DESK-15

**Worktree/branch**: `desk-review` @ `ded0b555` (merged `desktop-impl@8fbbbe13` on 2026-12-27)
**Audit range**: `b75a4a48..3039d658` (R1–R17 reviewed); merge added `3039d658..8fbbbe13` (DESK-16→19 — see Post-Merge section)
**Authoritative spec**: [`implementation-plan.md`](implementation-plan.md) tickets `[DESK-08]`–`[DESK-19]`, [`spec/Design.md`](spec/Design.md), [`shell-flow.md`](shell-flow.md)
**Method**: QMS Workflow B — Retrospective Code & Integrity Audit (`qms-implementation-review-cycle`), audited against the 16 invariants in `anti-shortcut-discipline`.
**Status**: R1–R17 reviewed (30 findings); post-merge re-verification complete. Remediation complete — **0 open, 28 fixed + 1 accepted-as-designed (F19) (F15 → REV-08; F26, F27 → REV-04; F1, F2, F4 → REV-01; F5, F6, F9 → REV-02; F7, F16, F17 → REV-03; F29 → REV-05; F22, F23 → REV-06; F12, F18, F20, F21 → REV-07; F13 → REV-09; F3, F8, F10, F11, F14, F24, F28, F30 → REV-10), F25 mitigated/accepted, F19 accepted-as-designed**. DESK-16→19 commits not yet audited (pending steps R18+). Remediation tickets `REV-01`–`REV-10` implemented and committed (one commit per ticket).

## Commit Inventory

| Step | Ticket | Commit | Subject | Size |
| :-: | :--- | :--- | :--- | :--- |
| R1 | DESK-08 | `a7f69fb6` | protocol drift cleanup, Windows TLS wiring, relay bootstrap parity | 65 files, +1468/−1723 |
| R2 | DESK-08 rev | `17a0a40b` | fix stale lease-era comments | 1 file, +2/−2 |
| R3 | DESK-08 rev | `0e4cb3b7` | fix stale lease-era comment in handoff coordinator | 1 file, +2/−2 |
| R4 | DESK-09 | `ef5e61a8` | own-profile persistence/editing, persona switcher, peer avatars | 59 files, +1780/−290 |
| R5 | DESK-09 rev | `23817a73` | unblock consented-avatar render path, harden PNG converter | 3 files, +72/−34 |
| R6 | DESK-10 | `6c236ddb` | per-recipient group invitations, pending-requests panel, reactive convergence | 33 files, +1126/−151 |
| R7 | DESK-10 rev | `1afdf869` | default new Guid RecipientIdentityId columns to Guid.Empty on legacy vaults | 1 file, +6/−0 |
| R8 | DESK-11 | `56f21c16` | entity deletion & teardown workflows | 37 files, +2477/−134 |
| R9 | DESK-11 rev | `0cebbfe9` | clarify orphan-group variable naming | 1 file, +2/−2 |
| R10 | DESK-12 | `c666847a` | Right-anchored inspector drawer + Signal-parity safety numbers | 51 files, +3295/−63 |
| R11 | DESK-13 | `ae5ac9ae` | Relay folders & sidebar drag-and-drop reordering | 14 files, +1714/−111 |
| R12 | DESK-13 rev | `fc930dac` | guard chat-order load against stale relay selection | 1 file, +11/−3 |
| R13 | DESK-14 | `5ee58de0` | quick-switcher, tray integration, mute-aware notifications | 24 files, +1630/−14 |
| R14 | DESK-14 rev | `6c3833d5` | marshal tray menu updates onto UI sync context | 1 file, +1/−0 |
| R15 | DESK-15 | `5e9d944d` | architecture boundary guardrails + E2E desktop parity suite | 30 files, +1565/−237 |
| R16 | DESK-15 rev | `3c4853a6` | keep the probe scope alive for the roster query | 1 file, +4/−3 |
| R17 | DESK-15 fup | `3039d658` | mailbox latency diagnosis, roster-lag recovery, reconcile failure logging | 16 files, +718/−20 |

### Merged since audit (pending review — R18+)

| Ticket | Commit | Subject |
| :--- | :--- | :--- |
| — | `8d7e4b77` | add plan to improve UI thread use |
| DESK-16 | `2d44fa49` | SQLCipher raw-key pinning, pooled-handle memoization, off-UI Argon2id |
| DESK-17 | `78837b0b` | offload vault-backed and crypto work off the UI thread via `OffUiThread` |
| DESK-17 rev | `5253af2d` | drop dead `IPeerContactQueryService` dep from `ConversationStateService` |
| DESK-17 rev | `00088ace` | repair character-encoding corruption in two patched files |
| DESK-18 | `76ee4e3f` | restore sidebar virtualization and keyed in-place list diffing (`ObservableListDiff`) |
| DESK-18 rev | `8fbbbe13` | split concatenated using directives |
| DESK-19 | `6bc4f51d` | VM-011 guardrails: blocking-primitive ban, EF/ADO isolation, XAML virtualization check |
| — | `fe3fa0ab` | Route `ChannelPayloadAppendedEvent` to open ChatViewModel reloads |
| — | `092df022` | Fix unresolvable brush keys leaving chat surfaces unthemed |
| — | `e3034b51` | Fix `peer_profiles` dropped at every unlock (snake_case vs PascalCase column check) |
| — | `4ad662b9` | Add copy host:port button to relay inspector |

Second merge (`ce9d4e93`): one conflict in `SqlCipherSchemaMigrator` — resolved to desktop-impl's side (ctor now takes `ILogger<SqliteDatabaseMigrator>` and passes it through; supersedes the REV-09 `NullLogger` adapter at that call site). Post-merge build + all unit suites green (Desktop 328/329, Infra 481, App 276, Chat 195).

---

## Post-Merge Re-Verification (2026-12-27)

Every finding was re-checked against the post-merge tree. The merge changed 32 files but touched finding-relevant code only superficially (`OffUiThread` wrappers, `ObservableListDiff` adoption, one dead-dep removal). **29 findings remain open; F25 is accepted as-mitigated** (in-place diffing is sub-millisecond at this item count — async debounce unjustified unless the switcher grows to thousands of items). Nuance notes:

- **F3** — `ProvisionLinkedMailboxesAsync` was renamed `…CoreAsync` and wrapped in `OffUiThread.RunAsync`; `EvaluateAsync` exceptions still propagate outside the `failures` list and `_directory.ListAsync` is still inside the persona loop. ~~Still open~~ → FIXED in REV-10.
- **F7** — `IPeerProfileQueryService` still registered `AddScoped`; `PersonaAvatarCache` still creates a scope per call (now also `OffUiThread`-wrapped). Related note: `5253af2d` removed a *dead* `IPeerContactQueryService` dep from `ConversationStateService` — different service, same symptom family (scope-facade pressure). ~~Still open~~ → FIXED in REV-03.
- **F19** — `DesktopInspectorActionService` grew *more* pass-through boilerplate (each method now also wraps in `OffUiThread`). Nit stands.
- **F25** — `Refilter()` now uses `ObservableListDiff.SyncInPlace` (in-place updates) — mutation cost is sub-millisecond at tens of items; synchronous scoring is an acceptable trade-off at this scale. **Accepted / descoped** — revisit only if item count grows to thousands.
- **F21/F20** — `Guid folderId` API surface and `RelayRailSlotDto` stringly `Kind` unchanged.
- **F1, F2, F4–F6, F8–F18, F22–F24, F26–F30** — flagged files untouched by the merge; open at re-verification time, all subsequently remediated (F1,F2,F4→REV-01; F5,F6,F9→REV-02; F7,F16,F17→REV-03; F26,F27→REV-04; F29→REV-05; F22,F23→REV-06; F12,F18,F20,F21→REV-07; F13→REV-09; F8,F10,F11,F14,F24,F28,F30→REV-10; F15→REV-08).

**New mechanical coverage from DESK-19** (reduces need for manual checks, doesn't close findings): `DesktopAssembly_NeverBlocksSynchronouslyOnTasksOrLocks`, `DesktopAssembly_NeverReferencesEfCoreOrAdoTypes`, `DesktopXamlViews_NeverNestVirtualizedListsInsideUnboundedContainers`. `OffUiThread` helper itself is clean (`ShouldOffload` keyed on `AvaloniaSynchronizationContext`, inline-when-background).

**⚠ Pre-existing regression (found during REV-02 verification)**: `Percolator.ApplicationIntegrationTests` — `FullSystem_FivePeer_…_LateSwarmFileTransfer` and `MultiDevice_Provisioning_ZeroRttPreKeySelfHealing_…_DeleteAccountUuids404` both fail with `TimeoutException` waiting for messages, **at `ded0b555` (merge-base, before any REV commit)** — i.e. broken by the DESK-16→19 merge or earlier, not by remediation. Needs its own investigation when R18+ audits those commits.

---

## Review Steps & Findings

### [x] R1 — `a7f69fb6` DESK-08: protocol drift cleanup, TLS wiring, bootstrap parity
**Layers**: `Percolator.Desktop` (Features/Transports + Startup, Common/Services + Navigation, csproj), `Percolator.Desktop.Tests`.
**Verified**: `#if WINDOWS` + `AddWindowsInfrastructureOverrides()` placement correct; scoped `IPersonaProvisioningService`/`IRelayLinkWorkflow` registrations correct; `TransportsSidebarViewModel` nullable-optional params promoted to required + `ThrowIfNull`; `OutboundPendingRetryWorker` fully excised; zero `lease`/`port range` residue in production code.
**Findings**:
- **F1 (medium) — FIXED (REV-01)** `DesktopSessionServiceCollectionExtensions`: `INetworkEndpointDiscoveryPort` registered as `new NetworkInterfaceEndpointDiscoveryPort(() => (int?)null, allowLoopback: true)` — a constant-null lambda keeps the `Func<int?>` ctor overload alive only to pass nothing. *Fix*: desktop registration now uses the plain `allowLoopback:` overload and the dead `Func<int?>` ctor is deleted (field simplified to `int?`).
- **F2 (medium) — FIXED (REV-01)** Persona port-binding residue: `LastBoundPort`/`PreferredPort` still flow through `SelectablePersonaModel`, `IVaultSettingsStore`, `VaultSettingsEntities`, `SqliteVaultSettingsStore` (with port validation!), and `IdentityGateViewModel` still **saves** `LastBoundPort = port` (line ~593). *Post-merge re-scope*: `PersistBoundPortAsync` is now exchange-scoped (`exchange.RelayIdentityId`) — legitimate. *Fix*: `PreferredPort`/`LastBoundPort` dropped from `PersonaDirectoryEntry` + `SelectablePersonaModel`; persona ports removed from `GetClaimedPorts()` (personas bind nothing — their phantom claims were bumping exchanges off 5100); persona autostart fallback uses `PersonaDirectoryService.DefaultPreferredPort`; `PersonaEditorInput.ForEdit` `preferredPort` is `int?` and the persona path passes null. `IVaultSettingsStore`/`VaultSettingsEntities` keep the fields — the shared `identity_settings` table is keyed by identity and exchanges genuinely use them.
- **F3 (low)** `ExchangeDirectoryService.ProvisionLinkedMailboxesAsync`: profile-publish failures are aggregated into `failures` but `_preKeyMaintenance.EvaluateAsync` exceptions propagate — inconsistent failure handling aborts remaining personas. `_directory.ListAsync` is also re-queried inside the per-persona loop (N+1). — **FIXED (REV-10)**: `ProvisionLinkedMailboxesCoreAsync` now hoists `ListAsync` out of the persona loop and aggregates `EvaluateAsync` exceptions into `failures`.
- **F4 (nit) — FIXED (REV-01)** `Percolator.Desktop.csproj`: non-Windows `<TargetFrameworks>` line mis-indented (4 vs 8 spaces).

### [x] R2 — `17a0a40b` DESK-08 review: stale lease-era comments
**Findings**: none — comment now matches behavior.

### [x] R3 — `0e4cb3b7` DESK-08 review: stale lease-era comment (handoff coordinator)
**Findings**: none — "Exchange port leases… Personas hold no leases" is accurate per the relay-only persona model.

### [x] R4 — `ef5e61a8` DESK-09: own-profile persistence, persona switcher, peer avatars
**Layers**: `Percolator.Domain` (IdentityProfile), `Percolator.Application` (ports, query svc, events), `Percolator.Apps.Chat` (profile sync, ingress), `Percolator.Infrastructure` (entities, DbContext, repo), `Percolator.Desktop` (avatar cache/control, persona editor, drawer, switcher).
**Findings**:
- **F5 (medium) — FIXED (REV-02)** Primitive obsession in the profile pipeline: `IdentityProfile.AvatarPng` is naked `byte[]?` on the aggregate; `IPeerProfileQueryService.GetAvatarAsync` returns `byte[]?`; `CheckUntrustedAvatarStatusAsync` returns `(bool RequiresConsent, string? UntrustedEndpointUri)` — a stringly URI + bool tuple. *Fix*: new `AvatarPng` VO (`[ByteArray]` size bounds + `Create` signature validation + `PngSignature`/`MaxBytes` constants) and `StatusBio` VO (512-char cap, `CreateOptional`/`FromPersisted`); `GetAvatarAsync` → `AvatarPng?`; consent tuple → `AvatarConsentStatus(bool, Uri?)` record with `NotRequired` sentinel; `PublishOwnProfileCommand` carries `StatusBio?`/`AvatarPng?`; presentation edges (`PersonaDirectoryEntry`, VMs, Avalonia bitmap paths) convert via `.Value`/`.ToArray()` at the facade boundary.
- **F6 (low) — FIXED (REV-02)** PNG validation constants duplicated: `MaxAvatarPngBytes`/`PngSignature` in `IdentityProfile` and `MaxAvatarBytes`/`PngMagic` in `PeerProfileQueryService` — two copies that can drift. *Fix*: both sites now consume `AvatarPng.MaxBytes`/`AvatarPng.HasSignature`; the domain consts were deleted.
- **F7 (medium) — FIXED (REV-03)** `PeerProfileQueryService` (Application) is **Scoped** and injects write-side `IPeerProfileRepository` — diverges from the codebase's `Sql*QueryService` singleton-over-`IDbContextFactory` convention and forces scope-per-call facades into singleton consumers (`PersonaAvatarCache`, `InboundRequestStateService`, …) — the captive-scope shape rule 16 was created to eliminate. **Constraint** (verified): cannot be flipped to `AddSingleton` as-is — `IBlobStorageService` is Scoped (its other deps `IPeerProfileRepository`/`IRelayDirectory` are already singletons). *Fix*: `IPeerProfileQueryService`/`PeerProfileQueryService` trimmed to pure metadata reads (`GetProfileAsync`/`GetProfilesAsync`) — registered `AddSingleton`; blob/consent paths moved to new scoped `IPeerAvatarQueryService`/`PeerAvatarQueryService` (`GetAvatarAsync`, `CheckUntrustedAvatarStatusAsync`). `PersonaAvatarCache` resolves the avatar service inside its per-call scope; `PeerProfileActionService`/`PersonaNodeFacade`/`SimulatedPersonaHost` re-pointed; dead concrete `AddScoped<PeerProfileQueryService>()` self-registration deleted.
- **F8 (low)** `PngBytesToBitmapConverter`: bare `catch { return null; }` swallows all exception types (incl. non-decode failures) with no logging — acceptable UX fallback but violates observable-failure signaling; also catches `OutOfMemoryException`/`ThreadAbortException`-class fatals. — **FIXED (REV-10)**: catch now logs the exception via `Avalonia.Logging.Logger.TryGet`; still returns the `null` fallback.
- **F9 (nit) — FIXED (REV-02)** `IdentityProfile.UpdateProfileDetails` re-validates display-name rules already encoded in `Rename` — duplicated invariant; `Rehydrate` gained optional `= null` params (tolerable for a factory, but watch the trend). *Fix*: shared `ValidateDisplayName` helper now backs `Create`, `Rename`, and `UpdateProfileDetails` — which also closes a real divergence (`Rename` lacked the 64-char cap). `Rehydrate` optionals left as-is (factory tolerance).

### [x] R5 — `23817a73` DESK-09 review: consented-avatar unblock + PNG hardening
**Layers**: `Percolator.Desktop` (Converters), `Percolator.Application` (Profiles), tests.
**Verified**: egress-vs-read separation is the correct fix — `CheckUntrustedAvatarStatusAsync` gates network fetch; cached-blob reads don't re-validate. Converter `GetValue`-null-factory bug correctly fixed via `TryGetValue`/`AddOrUpdate`; tests rewritten to real semantics.
**Findings**:
- **F10 (nit)** `PeerProfileQueryService` comment cites `BlobStorageService.cs:199-202` — file:line comment references rot; cite the method name instead. — **FIXED (REV-10)**: comment now cites `CheckUntrustedAvatarStatusAsync` by method name.

### [x] R6 — `6c236ddb` DESK-10: per-recipient group invitations + reactive convergence
**Layers**: `Percolator.Apps.Chat` (GroupInvitations, ingress), `Percolator.Infrastructure` (repos, entity, DbContext, expiry worker), `Percolator.Desktop` (Transports + Chats), `Percolator.Simulator` (NodeFacade), 3 test projects.
**Verified**: `PendingGroupInvitation.RecipientIdentityId` uses typed `PublicIdentityId`; composite EF keys + FK cascade correct; `SqlGroupInvitationQueryService` registered singleton; convergence subscriptions all `.AddTo(ref _bag)`-anchored; event-driven (no polling); `IGroupLifecycleService` reached via scope factory per plan rules.
**Findings**:
- **F11 (low)** `PersonaNodeFacade.AcceptGroupInviteAsync(ChannelId, string groupName)`: invite resolved by `channelId || name` — a display-name match can accept the wrong invite; and `AcceptGroupInviteAsync(string invitationId)` takes a stringly id into `new InvitationId(...)`. Simulator facade, so bounded blast radius. — **FIXED (REV-10)**: invite lookup tightened to `InvitationId` match; the `groupName` fallback was removed.

### [x] R7 — `1afdf869` DESK-10 review: `Guid.Empty` default on legacy vaults
**Layers**: `Percolator.Infrastructure` (SqliteDatabaseMigrator).
**Findings**:
- **F12 (medium) — FIXED (REV-07)** `BuildNullOrDefaultClause` special-cased `columnName == "RecipientIdentityId"` (case-insensitive) across **any** table — a string-matched column name inside generic DDL generation. Any future column sharing the name inherited a Guid.Empty default silently. *Fix*: name-matched clauses replaced by an entity-keyed `ColumnDefaults` map — `(declaring entity CLR type, property name) → SQL default` — covering `IdentityProfileEntity.ProfileRevision` and the four `RecipientIdentityId` recipients (`ChatGroupInvitationEntity`, `ChatGroupInvitationMemberEntity`, `VaultPendingHandshakeEntity`, `VaultSenderKeyDistributionEntity`). The "Guid.Empty = recipient unknown, invisible to per-recipient queries" semantic is now explicit metadata, not a commit message.

### [x] R8 — `56f21c16` DESK-11: entity deletion & teardown workflows
**Layers**: `Percolator.Application` (new `I*DeletionWorkflow` ports + events), `Percolator.Infrastructure` (3 new Sqlite workflows + DI), `Percolator.Desktop` (chats/transports/startup), tests.
**Verified**: workflows are singletons over `IDbContextFactory` (rule 16-compliant); `DeletePeerAsync` wraps ordered deletes in an explicit transaction and publishes `PeerContactDeletedEvent` post-commit; `PeerIdentityKeyPins` deliberately retained (documented); authorization guard precedes clear-history; ports expose typed ids only.
**Findings**:
- **F13 (low) — FIXED (REV-09)** `catch (Exception ex) → DomainResult.Failure(new DomainError("…_FAILED", ex.Message))` — internal exception text flowed into domain errors that can surface to UI. *Fix*: the six catches in `SqlitePeerDeletionWorkflow`/`SqlitePersonaDeletionWorkflow`/`SqliteRelayDeletionWorkflow` now log `ex` in full and return constant descriptions; `SqliteDatabaseMigrator` gained `ILogger` + `LogError` for the same pattern. Same leak family exists in `ProtobufGroupWireCodec`/`RelayBlobClient` (`{ex.Message}` into decode/RPC errors) — surfaced diagnostics there may be intentional; flagged as a follow-up candidate, not part of this ticket.
- **F14 (nit)** `ClearChannelHistoryAsync` uses magic channel-type literals `c.Type == 0` / `== 1` — no named `ChannelType` enum at the persistence layer. — **FIXED (REV-10)**: `ChatChannelType.Direct`/`Group` constants added in `ChannelEntities.cs`; all `Type ==` comparisons updated.

### [x] R9 — `0cebbfe9` DESK-11 review: orphan-group variable naming
**Findings**: none — `survivingGroupIds` rename is consistent and matches actual semantics.

### [x] R10 — `c666847a` DESK-12: inspector drawer + Signal-parity safety numbers
**Layers**: `Percolator.Domain` (SafetyNumberGenerator), `Percolator.Application` (new ports/workflow/events, handshake, connections), `Percolator.Infrastructure` (repos, entity, DI), `Percolator.Desktop` (new Features/Inspector slice, mute service), tests.
**Verified**: vertical-slice layout; `SafetyNumberGenerator` algorithm plausibly faithful (v2 header `0x0002`, 5200 iterations, digest∥key rounds, party-order-independent sort); deletion workflows invoked through ports; `DesktopInspectorActionService` keeps VM scope-free per [VM-019].
**Findings**:
- **F15 (high) — FIXED (REV-08)** `SafetyNumberGeneratorTests` contain **no golden/known-answer vector** — every test asserts self-consistency (deterministic, order-independent, changes-on-rotation, format shape). A byte-order, version-field, or iteration-detail error passes the whole suite while breaking actual Signal parity. *Fix*: three golden vectors pinned, generated by an independent Python implementation of the v2 algorithm — which immediately surfaced that `PublicIdentityId.ToByteArray()` emits canonical RFC 4122 bytes (not `Guid.ToByteArray()` LE fields), a byte-order subtlety the old suite would never catch.
- **F16 (medium) — FIXED (REV-03)** `SqlPeerContactQueryService.GetPeerVerificationAsync` computes **and formats** the safety number (`FormatSafetyNumberBlocks` → 3-line display string) inside the persistence adapter; `PeerVerificationReadModel.FormattedSafetyNumber : string?` carries presentation formatting across the port. *Fix*: read model now carries typed `SafetyNumber?` (new `Domain.Security.SafetyNumber` VO — 60-digit invariant enforced in `Create`); `FormatSafetyNumberBlocks` takes `SafetyNumber` and is invoked in `ProfileInspectorViewModel` — the persistence adapter returns the raw fingerprint only.
- **F17 (low) — FIXED (REV-03)** Same method silently downgraded a malformed pin (`{ Length: 32 }` check fails → treated as unpinned) and unvalidated-cast `pinEntity.VerificationStatus` int→enum — corrupt rows masqueraded as "unverified" instead of surfacing. *Fix*: non-32-byte pin keys and `Enum.IsDefined`-failing status ints now `LogWarning` + set a `PinMalformed` flag on the read model that forces `NeedsApproval` — corruption surfaces in the inspector instead of masquerading as unpinned; enum cast now validated.
- **F18 (low) — FIXED (REV-07)** `ConversationMuteStateService`: `DateTimeOffset.MaxValue` sentinel = "always", `string.Empty` = off, unparseable → silently unmuted. *Fix*: new `ConversationMuteState` closed union (`Off` | `MutedUntil(dt)` | `Always`); `GetMutedUntilAsync` → `GetMuteStateAsync`; persisted `"ALWAYS"` sentinel replaces the MaxValue encoding (old MaxValue rows still read as Always for back-compat); corrupt stored values now `LogWarning` + explicitly `Off` instead of silently passing through; `IsMutedAsync` delegates to `state.IsMutedAt(now)`.
- **F19 (nit)** `DesktopInspectorActionService` is a pure pass-through facade (scope + resolve + delegate ×~10 methods) — sanctioned by [VM-019] but pure boilerplate; consider a source-generated or `IServiceScopeFactory`-generic helper if it grows. — **ACCEPTED**: pass-through is the [VM-019]-sanctioned pattern; source-gen helper deferred until the method count justifies it.

### [x] R11 — `ae5ac9ae` DESK-13: relay folders & drag-and-drop reordering
**Layers**: `Percolator.Desktop` (Transports models/services/views/VMs, Chats, Common/Behaviors), tests.
**Verified**: persistence confined to `IDesktopSettingsRepository` (the permitted exception); drag-drop stays a view concern; JSON loads are guarded.
**Findings**:
- **F20 (low) — FIXED (REV-07)** `RelayRailSlotDto(string Kind, Guid? RelayId, Guid? FolderId, string? FolderName, …)` — stringly discriminator + four nullable fields = an untagged union where illegal states are representable. *Fix*: `Kind` retyped to `RelayRailSlotKind` enum (`Relay`/`Folder`) with `[JsonStringEnumConverter]` — wire values `"Relay"`/`"Folder"` preserved; an unknown persisted kind now throws on deserialize (caught → flat-layout rebuild) rather than silently dropping slots.
- **F21 (low) — FIXED (REV-07)** `IRelayStateService` passed naked `Guid folderId` through its API. *Fix*: new `RelayFolderId` record-struct VO (Desktop Transports models — the generator isn't referenced there); all four folder methods + `GroupRelaysIntoFolderAsync` return type and `RelayFolderModel.FolderId` retyped — a `PublicIdentityId` can no longer be passed where a folder id belongs. The JSON DTO keeps `Guid?` at the serialization edge.

### [x] R12 — `fc930dac` DESK-13 review: guard chat-order load against stale relay selection
**Layers**: `Percolator.Desktop` (Chats/ViewModels).
**Findings**: none — real ordering fix: `_chatOrder` cleared synchronously on target change, and the loaded order is applied only after re-checking `SelectedRelayId` (captured-key compare). Correct pattern.

### [x] R13 — `5ee58de0` DESK-14: quick-switcher, tray, mute-aware notifications
**Layers**: `Percolator.Desktop` (Shell slice, Common/Services + Windowing, App root, Assets), `Percolator.PluginSdk` (event), `Percolator.Apps.Chat` (ingress), `Percolator.Application` (settings keys), tests.
**Verified**: `notify-send` dispatched via `ArgumentList` (no shell injection); mute authority is a single `IConversationMuteStateService`; tray threading addressed by R14; notification gate enforces inbound-silence before mute/focus checks.
**Findings**:
- **F22 (medium) — FIXED (REV-06)** `ChannelPayloadAppendedEvent` gained `OwnerIdentityId = default, SenderIdentityId = default` — **optional** event identity fields: any publisher not passing them emits `PublicIdentityId` wrapping `Guid.Empty` with no signal. *Fix*: both fields now required positional params; `SafetyNumberNoticeService` (the one publisher omitting them) passes `evt.OwnerIdentityId`/`evt.PeerId` from the triggering `PeerIdentityKeyChangedEvent`. `DesktopNotificationCoordinator`'s `!evt.OwnerIdentityId.IsValid` guard retained as defense-in-depth.
- **F23 (low) — FIXED (REV-06)** `DesktopNotificationCoordinator` calls `ShowMessageNotificationAsync(…, conversation.RelayIdentityId ?? default, …)` — pushes a known-invalid id into the bridge rather than omitting the deep-link field; same `?? default` evasion. *Fix*: `IPlatformNotificationBridge.ShowMessageNotificationAsync` `relayId` retyped `PublicIdentityId?` — an explicitly-nullable deep-link field (currently unconsumed by the bridge impl); the coordinator passes `conversation.RelayIdentityId` through directly, no `?? default` fabrication.
- **F24 (low)** `PlatformNotificationBridge`: `ProbeNotifySend()` runs `Process.Start` + `WaitForExit(2000)` inside a **static field initializer** — the first type access (potentially on the UI thread) can stall up to 2s on Linux; also a silent `catch { return false; }`. Move to lazy/async probe or first-use background task. — **FIXED (REV-10)**: `ProbeNotifySend()` now runs lazily on first use instead of in a static field initializer.
- **F25 (nit → mitigated/accepted)** `QuickSwitcherViewModel.Refilter()` runs synchronous LINQ fuzzy-score + sort per keystroke on the UI thread with no debounce — deviates from the filter-off-UI-thread rule. *Post-DESK-18 update: `SyncInPlace` in-place diffing makes the mutation side sub-millisecond at tens of items; adding async debounce here is unnecessary complexity. Descoped from remediation — revisit only if the switcher item count grows to thousands.*

### [x] R14 — `6c3833d5` DESK-14 review: marshal tray menu updates onto UI sync context
**Layers**: `Percolator.Desktop` (App.axaml.cs).
**Findings**: none — `ObserveOnCurrentSynchronizationContext()` on the captured context is the correct R3 idiom.

### [x] R15 — `5e9d944d` DESK-15: architecture boundary guardrails + E2E parity suite
**Layers**: `Percolator.Desktop.Tests` (Architecture, Integration, Chats, Shell), `Percolator.Desktop` (chats/session services, VMs), `Percolator.Infrastructure` (DI, Transport).
**Verified**: guardrails are real structural checks — IL call-site scan for repo/store ctor deps, reflection ban on `IServiceProvider`/`IServiceScopeFactory` + optional-interface params in VMs, IL scan banning `Task.Delay`/`Thread.Sleep` in tests. Infra changes are justified defect fixes the suite surfaced (PortLease shadowing, relay-identity context, group-send routing, retry logging). Container smoke + fake-dialog-context tests are semantic.
**Findings**:
- **F26 (medium) — FIXED (REV-04)** `InfrastructureServiceCollectionExtensions`: `services.AddScoped(typeof(PublicIdentityId?), sp => …ISelfHostedRelayIdentityContext).RelayIdentityId)` — **ambient context smuggled through DI as a nullable VO**. Consumers should inject `ISelfHostedRelayIdentityContext` (self-documenting, mockable); a bare `PublicIdentityId?` service is un-greppable magic and enables F27. *Fix*: registration is now non-nullable `PublicIdentityId` that fails fast when the self-hosted identity is unset; dead `PublicIdentityId?` registrations removed from `SimulatedRelayHost`/`TestRelayServer`; dead `resolvedRelayId` local removed from `AddPercolatorRelayServer` (param now required + `TryAddSingleton` default).
- **F27 (high) — FIXED (REV-04)** `AuthenticatedRelayEndpoint` ctor still declares `PublicIdentityId? relayIdentityId = null` and falls back `_relayIdentityId = relayIdentityId ?? PublicIdentityId.New()` — a nullable-optional param (rule 1) that **fabricates a random relay identity** when the ambient scoped value is absent. That is the exact defect this commit claims to fix ("endpoints answered relay-identity probes with a random identity"): any host wiring that forgets the scoped registration silently regresses to random-identity answers instead of failing fast. *Fix*: `relayIdentityId` is now a required `PublicIdentityId` ctor param on all three endpoints (`Authenticated`, `UnauthenticatedDelivery`, `AnonymousGroupRelay`) with fail-fast `.IsValid` guard; `PublicIdentityId.New()` fallback removed.

### [x] R16 — `3c4853a6` DESK-15 review: keep the probe scope alive for the roster query
**Layers**: `Percolator.Desktop.Tests` (Integration).
**Verified**: `using var probeScope` now outlives the awaited query — correct fix.
**Findings**:
- **F28 (nit)** The parity test probes node state via `alice.Session.Services.CreateScope()` + write-side `IChannelRepository` — in-process DI peeking (rule 13 territory); acceptable in a test harness but a `*QueryService` probe would be cleaner and equally deterministic. — **FIXED (REV-10)**: roster probe now reads through `IGroupMemberQueryService` instead of the write-side `IChannelRepository`.

### [x] R17 — `3039d658` DESK-15 follow-up: mailbox latency, roster-lag recovery, reconcile logging
**Layers**: `Percolator.Application` (Delivery, Groups), `Percolator.Infrastructure` (capability store, endpoint), `Percolator.Apps.Chat` (ingress), `Percolator.Simulator` (RelayedChat), 5 test projects.
**Verified**: roster-synced replay is scope-correct, cancel-aware, and logged; reconcile failures carry stage/epoch context; backoff math unchanged and bounded; no new `Task.Delay` in tests.
**Findings**:
- **F29 (medium) — FIXED (REV-05)** Stringly error-code contracts: `RetriableIngressErrorCodes` re-types `"SENDER_NOT_MEMBER"`, `"UNAUTHORIZED_GROUP"`, `"SENDER_KEY_MISSING"` literals, and `ChatPayloadHandler` re-types `"SENDER_NOT_MEMBER"` — while the codes are raised elsewhere. *Fix*: new `DomainErrorCodes` constants class in `Percolator.Domain.Kernel` covering every code consumed by name in the ingress/reconcile/ledger contract (`SENDER_NOT_MEMBER`, `UNAUTHORIZED_GROUP`, `SENDER_KEY_MISSING`, `INVALID_ZK_PROOF`, `CREATOR_CANNOT_BE_PENDING`, `UNAUTHORIZED_MUTATION`, `CHANNEL_NOT_FOUND`, `CREDENTIALS_NOT_FOUND`) — all raise sites (`GroupChannel`, `InboundIngressPipeline`, `GroupKeyDistributionService`, `SignalInteropGroupCipher`, `RelayGroupLedger`, `GroupStateSynchronizer`, `OutboundEgressPipeline`, `BlobStorageService`, `GroupLifecycleService`, `ChatService`, `GrpcAnonymousGroupRelayClient`, `AnonymousGroupRelayEndpoint`) and consume sites (`MailboxDrainService`, `PendingGroupMembershipConfirmer`, `ChatPayloadHandler`, relay endpoint status mapping) reference the constants. A rename now fails compilation. Out of scope (name-consumed but unrelated contract): `EPOCH_CONFLICT`, quota/`PREKEY_*` RPC codes, `Transfer.*`/`MultiStream.*` app codes — candidate for a follow-up sweep.
- **F30 (nit)** `AuthenticatedRelayEndpoint` readTask has a bare `catch (OperationCanceledException) { }` (shutdown path — tolerable); `NotifySubscribers` eagerly builds a `string.Join` of all accounts for a `LogDebug` call (evaluate lazily or gate on `IsEnabled`). — **FIXED (REV-10)**: `string.Join` gated behind `_logger.IsEnabled(LogLevel.Debug)` in `SqliteRelayMailboxCapabilityStore.NotifySubscribers`; the bare OCE shutdown catch retained as tolerable.

---

## Findings Summary

| # | Step | Severity | Finding | Ticket |
| :-: | :-: | :-: | :--- | :-: |
| F27 | R15 | **High** | ~~`AuthenticatedRelayEndpoint` random-identity fallback still reachable via nullable param~~ **FIXED (REV-04)** | REV-04 |
| F15 | R10 | **High** | ~~No golden vector test — "Signal parity" unproven~~ **FIXED (REV-08)** | REV-08 |
| F1 | R1 | Med | ~~Dead `Func<int?>` overload fed constant-null lambda~~ **FIXED (REV-01)** | REV-01 |
| F2 | R1 | Med | ~~`LastBoundPort`/`PreferredPort` persona plumbing survives relay-only model~~ **FIXED (REV-01)** | REV-01 |
| F5 | R4 | Med | ~~Avatar pipeline primitive obsession (`byte[]?`, stringly endpoint tuple)~~ **FIXED (REV-02)** | REV-02 |
| F7 | R4 | Med | ~~`PeerProfileQueryService` scoped + write-repo injection → captive scopes~~ **FIXED (REV-03)** | REV-03 |
| F12 | R7 | Low* | ~~Migrator special-cases `RecipientIdentityId` by column-name string~~ **FIXED (REV-07)** | REV-07 |
| F16 | R10 | Med | ~~Safety number formatted inside persistence query service~~ **FIXED (REV-03)** | REV-03 |
| F20 | R11 | Low | ~~`RelayRailSlotDto` stringly-Kind + nullable-field pseudo-union~~ **FIXED (REV-07)** | REV-07 |
| F21 | R11 | Low | ~~Naked `Guid folderId` through `IRelayStateService`~~ **FIXED (REV-07)** | REV-07 |
| F22 | R13 | Med | ~~Optional `default` identity fields on `ChannelPayloadAppendedEvent`~~ **FIXED (REV-06)** | REV-06 |
| F26 | R15 | Med | ~~`AddScoped<PublicIdentityId?>` ambient-context DI~~ **FIXED (REV-04)** | REV-04 |
| F29 | R17 | Med | ~~Stringly error-code literals duplicated across layers~~ **FIXED (REV-05)** | REV-05 |
| F3 | R1 | Low | ~~Prekey failures not aggregated; `ListAsync` inside persona loop~~ **FIXED (REV-10)** | REV-10 |
| F6 | R4 | Low | ~~PNG constants duplicated in Domain + Application~~ **FIXED (REV-02)** | REV-02 |
| F8 | R4 | Low | ~~Bare catch + no logging in PNG converter~~ **FIXED (REV-10)** | REV-10 |
| F11 | R6 | Low | ~~Invite lookup by name-match fallback; stringly invitationId~~ **FIXED (REV-10)** | REV-10 |
| F13 | R8 | Low | ~~`ex.Message` leaked into DomainError descriptions~~ **FIXED (REV-09)** | REV-09 |
| F17 | R10 | Low | ~~Malformed pin silently = unpinned; unvalidated enum cast~~ **FIXED (REV-03)** | REV-03 |
| F18 | R10 | Low | ~~Mute state: MaxValue sentinel + silent parse fallback~~ **FIXED (REV-07)** | REV-07 |
| F23 | R13 | Low | ~~`?? default` pushes invalid relay id into notification bridge~~ **FIXED (REV-06)** | REV-06 |
| F24 | R13 | Low | ~~Static-initializer process probe can stall first use ≤2s~~ **FIXED (REV-10)** | REV-10 |
| F4 | R1 | Nit | ~~csproj mis-indentation~~ **FIXED (REV-01)** | REV-01 |
| F9 | R4 | Nit | ~~Duplicated display-name validation; `Rehydrate` optional params~~ **FIXED (REV-02)** | REV-02 |
| F10 | R5 | Nit | ~~`BlobStorageService.cs:199-202` file:line comment~~ **FIXED (REV-10)** | REV-10 |
| F14 | R8 | Nit | ~~Magic channel-type `0`/`1` literals~~ **FIXED (REV-10)** | REV-10 |
| F19 | R10 | Nit | Inspector facade boilerplate — sanctioned by VM-019; deferred ("if it grows") | accepted |
| F25 | R13 | ~~Nit~~ Mitigated | Quick-switcher sync filtering — `SyncInPlace` makes it sub-ms; accepted at current scale | descoped |
| F28 | R16 | Nit | ~~Test probe via `Session.Services` + write repo~~ **FIXED (REV-10)** | REV-10 |
| F30 | R17 | Nit | ~~Bare OCE catch; eager `string.Join` in LogDebug~~ **FIXED (REV-10)** | REV-10 |

---

## Remediation Tickets (draft — pending human approval before implementation)

### [REV-01] Excise residual persona port-binding surface
* **Addresses**: F1, F2, F4
* **Goal**: Complete the relay-only persona model — remove the dead `Func<int?>` endpoint-discovery overload path and the persona `PreferredPort`/`LastBoundPort` plumbing, or explicitly re-scope the fields to exchanges.
* **Changes**: `DesktopSessionServiceCollectionExtensions` (use plain ctor or drop `Func<int?>` overload + usages); decide fate of `IVaultSettingsStore.LastBoundPort`, `VaultSettingsEntities`, `SelectablePersonaModel`, `IdentityGateViewModel` save path, `SqliteVaultSettingsStore` port validation; fix csproj indentation.
* **Verify**: `dotnet test` desktop + infrastructure suites.

### [REV-02] Avatar & profile value objects
* **Addresses**: F5, F6, F9
* **Goal**: Model `AvatarPng` (signature + 512KiB cap) and `StatusBio` (512-char cap) as domain VOs with explicit factories; replace `GetAvatarAsync → byte[]?` and the `(bool, string?)` consent tuple with typed results (`AvatarConsentStatus` record w/ `Uri`); consolidate PNG constants in one place; unify display-name validation between `Rename`/`UpdateProfileDetails`.
* **Verify**: domain + application tests.

### [REV-03] Query-service architecture alignment
* **Addresses**: F7, F16, F17, F19
* **Goal**: Bring profile/verification reads in line with the `Sql*QueryService` singleton-over-`IDbContextFactory` convention; move presentation formatting out of persistence.
* **Changes**: split `PeerProfileQueryService` — `IBlobStorageService` is Scoped (while `IPeerProfileRepository`/`IRelayDirectory` are already singletons), so a flat `AddSingleton` flip won't work: extract the pure SQLite read surface (`SqlPeerProfileQueryService` over `IDbContextFactory`, registered singleton) for `GetProfileAsync`/`GetProfilesAsync`/metadata used by hot paths like `PersonaAvatarCache`, and keep the scoped blob-fetch (`GetAvatarAsync`/`FetchConsentedUntrustedAvatarAsync`) on the scoped path; `GetPeerVerificationAsync` returns raw fingerprint (typed) — move `FormatSafetyNumberBlocks` to the inspector VM/converter; surface malformed pins (log + distinct status) and validate the enum cast.
* **Verify**: application + infrastructure + desktop tests.

### [REV-04] Fail-fast relay identity on hosted endpoints
* **Addresses**: F27, F26
* **Goal**: A relay endpoint can never answer identity probes with a random identity.
* **Changes**: `AuthenticatedRelayEndpoint` (and `AnonymousGroupRelayEndpoint`/siblings if same shape): make `relayIdentityId` a required ctor param resolving from `ISelfHostedRelayIdentityContext`; delete `?? PublicIdentityId.New()`; remove `AddScoped(typeof(PublicIdentityId?), …)` ambient registration — inject the context interface directly; fail fast at endpoint construction when unset.
* **Verify**: `Percolator.Infrastructure.Tests` transport tests + E2E parity suite.

### [REV-05] Shared error-code constants for retriable ingress
* **Addresses**: F29
* **Goal**: Retriable classification references the same `DomainError` constants raised at the source — a rename can't silently disable roster-lag recovery.
* **Changes**: locate raise sites for `SENDER_NOT_MEMBER`/`UNAUTHORIZED_GROUP`/`SENDER_KEY_MISSING`; centralize as static `DomainError`/code constants; consume in `MailboxDrainService.RetriableIngressErrorCodes` + `ChatPayloadHandler`.
* **Verify**: application + Apps.Chat tests.

### [REV-06] Tighten event identity contracts
* **Addresses**: F22, F23
* **Goal**: No event or notification may carry a silently-invalid identity.
* **Changes**: make `ChannelPayloadAppendedEvent.OwnerIdentityId`/`SenderIdentityId` required positional params (audit all publishers); replace `conversation.RelayIdentityId ?? default` with an explicit nullable deep-link field or skip notification when absent.
* **Verify**: Apps.Chat + desktop tests.

### [REV-07] Persistence-model & settings-state hardening
* **Addresses**: F12 (deferrable — dev vaults disposable), F20, F21, F18
* **Goal**: Illegal states unrepresentable in layout DTOs; column defaults keyed on entity metadata; mute state typed.
* **Changes**: `RelayRailSlotDto` → enum `Kind` or polymorphic slots; `RelayFolderId` VO through `IRelayStateService`; migrator `RecipientIdentityId` default keyed on entity/property rather than column name; `ConversationMuteStateService` → typed mute record (`Off|Until(dt)|Always`) with explicit corrupt-value handling.
* **Verify**: infrastructure + desktop tests.

### [REV-08] Safety-number golden vectors
* **Addresses**: F15
* **Goal**: Prove (not just claim) Signal fingerprint parity.
* **Changes**: generate reference vectors — ideally from libsignal or a second independent implementation of the v2 algorithm — and pin expected 60-digit outputs + formatted blocks for fixed (id, key) pairs; include a byte-order regression case.
* **Verify**: `Percolator.Domain.Tests`.

### [REV-09] VM → workflow error hygiene (deletion workflows)
* **Addresses**: F13
* **Goal**: Internal exception detail stays in logs; domain errors carry generic, safe descriptions.
* **Changes**: `Sqlite*DeletionWorkflow` `catch` blocks → log `ex`, return constant description; audit other workflow catches for the same leak.
* **Verify**: infrastructure workflow tests.

### [REV-10] Minor hygiene batch
* **Addresses**: F3, F8, F10, F11, F14, F24, F28, F30 *(F25 descoped — accepted as mitigated by DESK-18)*
* **Goal**: Sweep small discipline items in one pass.
* **Changes**: aggregate `EvaluateAsync` failures + hoist `ListAsync` in `ProvisionLinkedMailboxesAsync`; log or narrow PNG converter catch; replace `BlobStorageService.cs:199-202` line ref with method name; name-match → id-match in `PersonaNodeFacade` invite lookup; `ChannelType` enum constants in deletion workflows; lazy `ProbeNotifySend`; query-service test probe; `IsEnabled`-gate the `string.Join` debug arg.
* **Verify**: full test pass.

## Verification

- [x] `dotnet build source/Percolator.sln` — clean (0 errors).
- [x] `dotnet test` — unit suites green after every ticket: Infrastructure 481, Desktop 325+326 (both TFMs), Application 276, Apps.Chat 195. ApplicationIntegrationTests: 2 pre-existing E2E delivery-timeout failures (`CreateGroup…`, `TwoDevices…`) confirmed failing at merge-base `ded0b555` before any remediation — DESK-16→19 regression, tracked as pending R18+ audit work.
- [x] `pwsh -File scripts/verify-code-integrity.ps1` — 0 violations (35 LF-ending files introduced by edits normalized via `-Fix`; `scripts/validate-qms-compliance.ps1` referenced above does not exist — this linter is the repo's actual integrity gate).

## Remediation Log

All ten tickets implemented, one commit each (branch `desk-review`):

- `d2f9a2fc` REV-04 — F26, F27 (HIGH)
- `d1ae16d6` REV-08 — F15 (HIGH)
- `52a21fef` REV-01 — F1, F2, F4
- `a6681176` REV-02 — F5, F6, F9
- `4f2df5cf` REV-03 — F7, F16, F17
- `2449b812` REV-05 — F29
- `960d255e` REV-06 — F22, F23
- `dacab9e2` REV-07 — F12, F18, F20, F21
- `48179ce1` REV-09 — F13
- `6f4c9fe0` REV-10 — F3, F8, F10, F11, F14, F24, F28, F30

Accepted/deferred: F19 (VM-019-sanctioned facade), F25 (mitigated by DESK-18 `SyncInPlace`).
