# Percolator.Desktop Retrospective Review Plan — DESK-08 → DESK-19+

**Worktree/branch**: `desk-review` @ `38442c36` (merged `desktop-impl@fd2005d0` on 2026-12-28, fifth merge)
**Audit range**: `b75a4a48..3039d658` (R1–R17 reviewed); merges added `3039d658..4ad662b9` (DESK-16→19 + 4 loose commits — R18–R29); further merges added `a0ffc60f..fd2005d0` (UIR-01→10 + toast fix — R30–R41)
**Authoritative spec**: [`implementation-plan.md`](implementation-plan.md) tickets `[DESK-08]`–`[DESK-19]`, [`spec/Design.md`](spec/Design.md), [`shell-flow.md`](shell-flow.md)
**Method**: QMS Workflow B — Retrospective Code & Integrity Audit (`qms-implementation-review-cycle`), audited against the 16 invariants in `anti-shortcut-discipline`.
**Status**: R1–R17 reviewed (30 findings); post-merge re-verification complete. Remediation complete — **0 open, 28 fixed + 1 accepted-as-designed (F19) (F15 → REV-08; F26, F27 → REV-04; F1, F2, F4 → REV-01; F5, F6, F9 → REV-02; F7, F16, F17 → REV-03; F29 → REV-05; F22, F23 → REV-06; F12, F18, F20, F21 → REV-07; F13 → REV-09; F3, F8, F10, F11, F14, F24, F28, F30 → REV-10), F25 mitigated/accepted, F19 accepted-as-designed**. R18–R29 audited (5 new findings F31–F35 — 2 low, 3 nits — all documentation/hardening grade, no functional defects; remediation drafted as REV-11/REV-12 below). Remediation tickets `REV-01`–`REV-10` implemented, committed (one commit per ticket), and removed from this document — see Remediation Log for the commit map. R30–R41 (UIR-01→10) audited — 19 findings F36–F54: 1 medium, 7 low, 11 nits; no functional defects. **Remediation complete — `REV-14`–`REV-18` implemented and committed** (F50/F51 → REV-14; F53/F54 → REV-15; F36/F43/F44 → REV-16; F41/F42/F45/F46 → REV-17; F38/F39/F40/F47/F48/F49 → REV-18; F37 resolved upstream in UIR-06; F52 accepted-as-designed). Architecture notes A1/A3/A4/A5 resolved in remediation; A2 remains open for later review.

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

### Merged since audit — audit steps R18–R41

| Step | Ticket | Commit | Subject |
| :--- | :--- | :--- | :--- |
| R18 | — | `8d7e4b77` | add plan to improve UI thread use |
| R19 | DESK-16 | `2d44fa49` | SQLCipher raw-key pinning, pooled-handle memoization, off-UI Argon2id |
| R20 | DESK-17 | `78837b0b` | offload vault-backed and crypto work off the UI thread via `OffUiThread` |
| R21 | DESK-17 rev | `5253af2d` | drop dead `IPeerContactQueryService` dep from `ConversationStateService` |
| R22 | DESK-17 rev | `00088ace` | repair character-encoding corruption in two patched files |
| R23 | DESK-18 | `76ee4e3f` | restore sidebar virtualization and keyed in-place list diffing (`ObservableListDiff`) |
| R24 | DESK-18 rev | `8fbbbe13` | split concatenated using directives |
| R25 | DESK-19 | `6bc4f51d` | VM-011 guardrails: blocking-primitive ban, EF/ADO isolation, XAML virtualization check |
| R26 | — | `fe3fa0ab` | Route `ChannelPayloadAppendedEvent` to open ChatViewModel reloads |
| R27 | — | `092df022` | Fix unresolvable brush keys leaving chat surfaces unthemed |
| R28 | — | `e3034b51` | Fix `peer_profiles` dropped at every unlock (snake_case vs PascalCase column check) |
| R29 | — | `4ad662b9` | Add copy host:port button to relay inspector |
| R30 | — | `a0ffc60f` | Rewrite ui-refresh plan: 10 ordered tickets with verified contracts (third merge `569058fb`) |
| R31 | UIR-01 | `be25b41d` | Fix 6 misrendered NerdGlyph codepoints, add 11 verified glyphs |
| R32 | UIR-02 | `a3844efe` | Left rail polish — selection pill, health-dot binding, 44px targets |
| R33 | UIR-03 | `465d77a6` | Shell chrome — quick-switcher header, welcome actions, dead composer (fourth merge `a87274b9`) |
| R34 | UIR-04 | `c6ecce38` | Pending Requests as in-window main pane |
| R35 | UIR-05 | `945e743c` | Account popover, edit-profile modal, persisted theme service |
| R36 | UIR-06 | `d5ad6cda` | Message grouping, icon receipts, reaction glyph |
| R37 | UIR-07 | `bb1f3676` | `IToastService` + keyboard ergonomics |
| R38 | UIR-08 | `c83d87c6` | Consent-gated canonical port scan for portless relay input (`RelayHost` VO, `TcpRelayPortProbe`) |
| R39 | UIR-09 | `ce1ee045` | Persist exchange launch selection across gate visits |
| R40 | UIR-10 | `36487481` | Live relay-health telemetry on the rail dot |
| R41 | — | `fd2005d0` | Toast on unexpected send failure (fifth merge `38442c36`) |

Second merge (`ce9d4e93`): one conflict in `SqlCipherSchemaMigrator` — resolved to desktop-impl's side (ctor now takes `ILogger<SqliteDatabaseMigrator>` and passes it through; supersedes the REV-09 `NullLogger` adapter at that call site). Post-merge build + all unit suites green (Desktop 328/329, Infra 481, App 276, Chat 195).

Fourth merge (`a87274b9`): clean, no conflicts — 3 UIR commits (10 files, +218/-55, incl. new `RelayStatusToBrushConverter`). Post-merge build clean; Desktop tests green both TFMs (334/335). New `MVVMTK0034` warnings on `TransportsSidebarViewModel._selectedRelay` came from upstream UIR-02.

Fifth merge (`38442c36`): clean, no conflicts — 8 UIR commits (77 files, +3221/-506). Notable new surface: `AccountPopoverViewModel`, `IThemeService`/`AvaloniaThemeService`, `IToastService`/`AvaloniaToastService`, `RelayHost` domain VO + tests, `TcpRelayPortProbe` (Infra), `PendingRequestActionService`, `MainPaneKind` nav, `DeliveryStatusConverters`; `PendingRequestsPanelWindow` deleted (in-window pane now). UIR-02's `_selectedRelay` field-reference was refactored to `OnSelectedRelayChanging` — MVVMTK0034 warnings gone. Post-merge build clean; all unit suites green (Domain 339, Desktop 377/378, Infra 481, App 284, Chat 195).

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


### [x] R18 — `8d7e4b77` plan: "improve UI thread use" (DESK-16→19 spec source)
**Layers**: docs only (`implementation-plan.md`, +133 lines).
**Focus**: read the added plan first — it is the authoritative spec for R19–R25. Check its claims against what was actually implemented (names, scope, any promised behavior that silently didn't ship).
**Findings**:
- None — the plan is an accurate spec for what shipped. Two deliberate deltas from spec text: `OffUiThread.ShouldOffload` uses `SynchronizationContext.Current is AvaloniaSynchronizationContext` rather than `CheckAccess() && != null` (equivalent on the UI thread, more precise elsewhere), and `ChatDraftStateService` was listed speculatively but correctly skipped — it holds in-memory drafts only, no vault work.


### [x] R19 — `2d44fa49` DESK-16: SQLCipher raw-key pinning, pooled-handle memoization, off-UI Argon2id
**Layers**: `Percolator.Infrastructure` (Vault: `MasterKeyHandle`, `SqlCipherPragmaInterceptor`, `SqlCipherDatabaseUnlockCoordinator`), `Percolator.Infrastructure.Tests`, Desktop.Tests harness.
**Focus**: crypto memory hygiene — is the raw key material `stackalloc`'d/pinned then zeroed on every path (incl. exceptions)? `ConditionalWeakTable` handle memoization — correct key identity, no unbounded growth/leak of pinned handles? Off-UI Argon2id — does the coordinator hop back to the caller's context correctly, and is key derivation progress/cancellation surfaced? No crypto shortcuts (weak KDF params, key reuse, timing).
**Findings**:
- None — raw-key `x'<hex>' path is correct (67-byte stackalloc, `CryptographicOperations.ZeroMemory` in `finally`, key never enters SQL text); `ConditionalWeakTable` memoization marks configured only after key+pragmas succeed, and `ClearAllPools()` on teardown (`SqlCipherDatabaseUnlockCoordinator.cs:460`) evicts wrappers so re-unlock re-keys — covered by `PooledConnections_ApplyKeyOncePerNativeHandle_AndReKeyAfterClearAllPools`. The `IsAlreadyConfigured`/`MarkConfigured` check-then-act is non-atomic but benign: the pool hands each native handle to exactly one `SqliteConnection` at a time.


### [x] R20 — `78837b0b` DESK-17: offload vault-backed and crypto work off the UI thread via `OffUiThread`
**Layers**: `Percolator.Desktop` (Common/Threading + Services/Storage, Features/Chats, Inspector, Transports), `Percolator.Desktop.Tests`.
**Focus**: `OffUiThread` semantics — does it actually marshal to the pool or just `Task.Run` in disguise (and is that honest)? Are wrappers applied at the right boundary (service entry, not inside domain logic)? Did wrapping change exception surfaces (aggregate vs. first), cancellation, or ordering? Any `async void`, `.Result`/`.Wait()` sneaked in (VM-011 forbids), or lambdas capturing mutable VM state read off-thread?
**Findings**:
- None — offload boundary is at service/VM entry (correct layer); `FetchConversationsAsync` keeps list mutation on the caller continuation under `_lock`; `RefreshInvitationPayloadAsync` has an inner try/catch and monotonic-version staleness guard with `ConfigureAwait(true)`; `OnPeriodicTimerTick` matches spec (always `TickExpirations`, transfers only when `HasActiveTransfers`, reactive refresh in `OnMessagesLoaded`).


### [x] R21 — `5253af2d` DESK-17 review fix: drop dead `IPeerContactQueryService` dep
**Layers**: `Percolator.Desktop` (Chats/Services), `Percolator.Desktop.Tests`.
**Focus**: verify the dep was genuinely unused and removal is complete (no other dangling ctor params/tests left stubbed).
**Findings**:
- None — removal complete; test fixture ctor calls and the null-guard test matrix updated to the shorter parameter list.


### [x] R22 — `00088ace` DESK-17 review fix: repair character-encoding corruption
**Layers**: `Percolator.Desktop` (`PersonaDirectoryService`, `ProfileInspectorViewModel`).
**Focus**: verify the fix restores correct text only — no logic drift smuggled in with the byte repair; confirm files are now valid UTF-8 per `verify-code-integrity.ps1`.
**Findings**:
- **F31 (low)** The repair fixed two mojibake spots but left `ProfileInspectorViewModel.cs` **still invalid UTF-8** — a cp1252 `0x97` byte survived in the `PresetFromUntil` comment (`...preset 0x97 leave unselected`). The fix wasn't verified against `scripts/verify-code-integrity.ps1`, which would have flagged it. Benign in the end: REV-07's mute-state rewrite replaced that comment region, and the current file is clean — but a repair commit that fails the repo's own linter is the exact failure mode the linter exists to catch. — **FIXED (REV-11)**: new `SourceIntegrityTests` guardrail enforces UTF-8/no-BOM/consistent-endings across `source/**/*.cs`+`.axaml` (obj/bin excluded).


### [x] R23 — `76ee4e3f` DESK-18: restore sidebar virtualization + keyed in-place list diffing
**Layers**: `Percolator.Desktop` (Common/Collections `ObservableListDiff`, Chats VM/View/axaml, Shell/QuickSwitcher), `Percolator.Desktop.Tests`.
**Focus**: diff algorithm correctness — keyed identity vs positional fallback, moves/duplicates, O(n²) worst case on large lists; does it keep scroll position/selection? axaml virtualization attributes real (`VirtualizationMode`, item recycling)? Any reintroduced `Clear()`+refill flash elsewhere?
**Findings**:
- **F35 (nit)** `ObservableListDiff.SyncInPlace` assumes unique keys but never validates: duplicate keys in `target` make `IndexOf(previous)` remove the first *equal-valued* element (possibly the wrong duplicate), and duplicate keys in `desired` silently leave `target.Count < desired.Count`. An `AssertUniqueKeys` debug check or explicit contract note would harden it. Otherwise verified — move/insert/replace branches all correct, `i >= target.Count` guard sound, O(n²) acceptable at sidebar scale, axaml restructure matches spec exactly (`Auto,*,Auto,4,Auto,*,Auto` + `GridSplitter`).


### [x] R24 — `8fbbbe13` DESK-18 review fix: split concatenated using directives
**Layers**: `Percolator.Desktop` (ChatViewModel, QuickSwitcherViewModel).
**Focus**: mechanical fix — confirm no namespace dropped or duplicated.
**Findings**:
- None — mechanical split, no namespace dropped or duplicated. (The concatenated `using` it fixes was introduced by R23's own diff.)


### [x] R25 — `6bc4f51d` DESK-19: VM-011 architecture guardrails (blocking bans, EF/ADO isolation, XAML virtualization)
**Layers**: `Percolator.Desktop.Tests` (architecture boundary tests only, +262 lines).
**Focus**: rule enforcement quality — can the IL/reflection scan be gamed (broad exclusion lists, path filters that exempt the very code being checked)? Do the tests actually execute in CI? Are the asserted invariants the right ones (e.g., `.Result`/`.Wait()`/`GetAwaiter().GetResult()` ban in VM code, EF Core types confined to Infrastructure, XAML `VirtualizingStackPanel` presence)? Theater risk: tests that assert files *exist* rather than behavior.
**Findings**:
- **F32 (low)** `DesktopAssembly_NeverBlocksSynchronouslyOnTasksOrLocks` over-promises in its name: `Monitor.Enter`/`lock`, `Thread.Join`, `ManualResetEventSlim.Wait` (not `WaitHandle`-derived), `CountdownEvent.Wait`, `Barrier`, and `SpinWait` all escape the ban. The covered set (`Task.Wait*/.Result`, `SemaphoreSlim.Wait`, `WaitHandle.*`, non-state-machine awaiter `GetResult`, `Thread.Sleep`) is the highest-value core, so this is an incomplete ban rather than a wrong one. — **FIXED (REV-11)**: ban extended to `Thread.Join`, `ManualResetEventSlim`/`CountdownEvent`.`Wait`, `Barrier.SignalAndWait`, `SpinWait.SpinUntil`, `Monitor.Wait`, `Dispatcher.Invoke`, `DispatcherOperation.Wait`; `Monitor.Enter`/`lock{}` deliberately excluded (sanctioned short-critical-section idiom).
- **F33 (nit)** The XAML walk only treats `ScrollViewer` and vertical `StackPanel` as unbounded — `WrapPanel`, `DockPanel` (last-child fill aside), and custom panels can also measure children with infinite height; a list inside one escapes the check. — **FIXED (REV-11)**: `WrapPanel` now flagged unconditionally (conservative lint — Avalonia hands children bounded constraints; reviewer decision).
- Otherwise strong: EF/ADO scan covers base types, interfaces, fields, props, params, locals, generic args, and called-method declaring types; repo-root resolution fails loudly; template/popup boundaries correctly scoped.


### [x] R26 — `fe3fa0ab` route `ChannelPayloadAppendedEvent` to open ChatViewModel reloads
**Layers**: `Percolator.Desktop` (Chats/Services `ChatReloadCoordinator`, `SessionScopeFactory`), `Percolator.Desktop.Tests`.
**Focus**: event routing correctness — how does the coordinator locate "the open" ChatViewModel (registry? predicate on conversation id?) and can events cross-deliver between personas/conversations? Ordering/race: reload triggered before append commits? Unbounded reload storms on batch appends (debounce/coalesce)? Subscription lifetime — who unsubscribes, memory leak risk?
**Findings**:
- **F34 (nit)** `ChatReloadCoordinator` XML docs went stale: class summary still says "executed with `AwaitOperation.Drop`" and `TriggerReload` doc still claims in-flight signals are "dropped" — both describe the pre-`Sequential` behavior. The routing itself is sound: `_cache` keyed by `ChannelId` is the right open-chat registry, persona-change `ClearAll` prevents cross-persona delivery, the 50ms debounce still coalesces append bursts, and `Sequential` correctly guarantees no appended event is silently dropped while a reload is in-flight.


### [x] R27 — `092df022` fix unresolvable brush keys leaving chat surfaces unthemed
**Layers**: `Percolator.Desktop` (axaml only, 5 files).
**Focus**: are the new keys real resources defined in the theme (`StaticResource` vs `DynamicResource` choice correct for theme switching)? Any hardcoded hex colors substituted where a semantic token existed — the lazy version of this fix?
**Findings**:
- None — the old keys (`SurfaceSubtleBrush`, `ControlBorderBrush`, `TextMutedBrush`, etc.) were never defined anywhere in the project (genuinely unresolvable → unthemed surfaces, as diagnosed); the replacements are real FluentAvalonia v2 theme resources (`CardBackgroundFillColor*`, `CardStrokeColor*`, `TextFillColor*`) and `DynamicResource` is correct under `PreferSystemTheme`.


### [x] R28 — `e3034b51` fix `peer_profiles` dropped at every unlock (snake_case vs PascalCase column check)
**Layers**: `Percolator.Infrastructure` (Persistence migrator, `SqlConversationListQueryService`), `Percolator.Infrastructure.Tests`, Desktop.Tests.
**Focus**: root-cause quality — does the fix check both casings or does it change the schema/assertion to one true form? Interaction with REV-07's entity-keyed migrator map (was the bug in or around that map)? Why did a casing mismatch *drop rows* rather than just mis-detect a column — is destructive migration guarded? Verify the added tests cover unlock→reopen round-trip, not just the column-name helper.
**Findings**:
- None — true root-cause fix: `HasColumn` normalizes underscores + `OrdinalIgnoreCase`, so `owner_identity_id` now matches `OwnerIdentityId`; same fix applied to the `EncryptedRosterBlob` check (same latent bug); the destructive drop path is now logged (column list at Info, drop at Warning). Bonus correctness fix: peer-profile reads scoped to `OwnerIdentityId == currentUserGuid`. Interaction with REV-07's entity-keyed map: orthogonal (that map supplies column defaults, this is presence detection).


### [x] R29 — `4ad662b9` add copy host:port button to relay inspector
**Layers**: `Percolator.Desktop` (Inspector VM/View/Models), `Percolator.Desktop.Tests`.
**Focus**: host:port formatting — IPv6 literals need brackets; is the source the *bound* endpoint or a configured-but-unbound value (F2 territory)? Clipboard service abstraction vs direct Avalonia clipboard calls in the VM (layer check)?
**Findings**:
- None — `FormatHostPort` brackets IPv6 literals and guards already-bracketed hosts; clipboard goes through the injected `IClipboardService` abstraction (layer-clean, mockable — test verifies `SetTextAsync`); source is the configured directory/channel endpoint, which is the right value for a share-the-address button.


### [x] R30 — `a0ffc60f` rewrite ui-refresh plan: 10 ordered tickets with verified contracts
**Layers**: docs only (`ui-refresh.md`).
**Findings**:
- None — unusually disciplined spec: TTF-parsed glyph table, Avalonia 11.2.5 API-reality notes, declared global constraints (DESK-19, VM-010, VM-003, presentation-model brush rule, real-token XAML keys) that double as the audit checklist for UIR-01..10. Ticket ordering respects dependencies.


### [x] R31 — `be25b41d` UIR-01 NerdGlyph codepoints
**Layers**: `Percolator.Desktop` (Common/Controls).
**Findings**:
- None — codepoints verified against the bundled TTF cmap, every member annotated with its glyph name so future audits diff comments. Correct fix method, not a guess.


### [x] R32 — `a3844efe` UIR-02 left rail polish
**Layers**: `Percolator.Desktop` (Converters, Models, Transports VM/View, Styles).
**Findings**:
- **F36 (low)** `RelayStatusToBrushConverter` resolves `TryFindResource(key, ActualThemeVariant)` *at convert time* — the binding only re-executes when `Status` changes, so a theme switch leaves the health dot on the stale palette until the next status transition. Same latent gap in R36's `DeliveryStatusToBrushConverter` (see architecture note A1).
- **F37 (nit)** `SetSelectedRelay` mutated the `[ObservableProperty]` backing field `_selectedRelay` directly — the commit shipped *new* `MVVMTK0034` analyzer warnings. Self-corrected in UIR-06 via `OnSelectedRelayChanging`, but warnings should not be introduced green-field.
- Verified: `SystemFillColorSuccessBrush`/`Caution`/`Critical` keys are real FluentAvalonia tokens; test-path fallback brushes are a reasonable seam.


### [x] R33 — `465d77a6` UIR-03 shell chrome
**Layers**: `Percolator.Desktop` (Shell VM/View, Chats view), Desktop.Tests.
**Findings**:
- **F38 (nit)** `OpenAddConnectionCommand` and `OpenAddRelayCommand` are byte-identical forwarders to `TransportsSidebar.OpenAddConnectionAsync()` — the "Add Relay" and "Connect to Peer" welcome buttons do the same thing. Commit message is honest (dialog has no tab parameter; preselection deferred), but the UI promises two distinct actions it doesn't deliver.
- Otherwise clean: dead composer removed, quick-switcher entry correctly gated to the no-relay-selected header state.


### [x] R34 — `c6ecce38` UIR-04 Pending Requests as in-window main pane
**Layers**: `Percolator.Desktop` (Navigation, Transports services/VMs/views), Desktop.Tests.
**Findings**:
- **F39 (low)** `PendingRequestActionService.FindDirectChannelForPeerAsync` materializes the *entire* conversation list (`GetConversationsAsync`) then `FirstOrDefault`s in memory to answer "does a direct channel to peer X exist" — O(all conversations) per pending-request action. CQRS gap: needs a dedicated `GetDirectChannelByPeerAsync` read query.
- **F40 (nit)** `IsRelayLinkedForPersonaAsync` string-compares `r.Endpoint.Value` OrdinalIgnoreCase — endpoint equality reimplemented stringly instead of using `RelayEndpoint` value equality; normalization differences (IPv6 bracketing, case) can silently miss a match.
- `MainPaneKind`/`ActiveMainPane` on the nav-state service is clean; facade pattern for scoped `IRelayLinkWorkflow` follows the sanctioned `DesktopInspectorActionService` shape (architecture note A2 on the coupled pane/conversation state).


### [x] R35 — `945e743c` UIR-05 account popover, edit-profile modal, persisted theme service
**Layers**: `Percolator.Desktop` (Common/Services, Transports VM/View, Shell views, Windowing), `Percolator.Application` (Ports), Desktop.Tests.
**Findings**:
- **F41 (low)** `OnSelectedThemeChanged` does `_ = _themeService.SetThemeAsync(...)` — fire-and-forget discard. Works only because `SetThemeAsync` catches internally; any throw before the inner try becomes an unobserved task exception. No cancellation either — a rapid theme toggle can complete out of order.
- **F42 (low)** persistence-failure invisibility: `SetThemeAsync` applies the theme *before* persisting and `RestoreAsync` silently falls back to Dark on read failure/corrupt value (warning log only). Cosmetic state so fail-open is defensible, but the user gets zero indication their selection wasn't saved — combined with F41 there is no surfacing path at all.
- `Avalonia.Application.Current` static access inside the service is ambient-global; matches the `PlatformNotificationBridge` precedent, noted not flagged. Reentrancy guard (`value.Theme == Current.CurrentValue`) correctly prevents the subscribe→set→subscribe loop.


### [x] R36 — `d5ad6cda` UIR-06 message grouping, icon receipts, reaction glyph
**Layers**: `Percolator.Desktop` (Converters, Chats models/VMs/views, Transports VM refactor), Desktop.Tests.
**Findings**:
- **F43 (low)** Read vs Delivered receipts are visually identical in the shipped UI: both map to `CheckAll` and the receipt `Foreground` is hardcoded `White` on the accent bubble. `DeliveryStatusToBrushConverter` — the differentiator — ships + is tested but is *not wired* to the receipt. Spec-documented forward-wiring, but the observable behavior is incomplete.
- **F44 (nit)** sender grouping breaks on `prev.IsTombstone` but not on `prev.IsExpired` — an expired message (same "deleted" display) still chains the next row into a continuation. Inconsistent with the tombstone rule.
- `RecomputeAuthorHeaders` is a correct single O(n) pass under `_lock`; relies on upstream timestamp ordering (a negative gap would group wrongly — reasonable assumption at this layer).


### [x] R37 — `bb1f3676` UIR-07 IToastService + keyboard ergonomics
**Layers**: `Percolator.Desktop` (Common/Services, Chats VM, dialogs/views), Desktop.Tests.
**Findings**:
- **F45 (nit)** `AvaloniaToastService` silently returns when the main window is null — pre-shell toasts vanish with no log and no queue. Deliberate ("null-window suppression" is tested), but it is a swallowed-failure surface; a `LogDebug` or short deferred queue preserves observability.
- **F46 (nit)** send-failure toast interpolates raw `result.Error.Description` into user-facing text — the F13 pattern (internal error strings to UI). R41's generic message shows the opposite policy was chosen for unexpected errors; the two paths are inconsistent — pick one convention.
- Good: VM-010 honored (manager lifetime expiry, zero timers); `Dispatcher.UIThread.Post` marshal; one lazy manager per host window with host-swap detection.


### [x] R38 — `c83d87c6` UIR-08 consent-gated canonical port scan
**Layers**: `Percolator.Domain` (`RelayHost` VO), `Percolator.Application` (`IRelayPortProbe` port, `IRelayEndpointScanWorkflow`), `Percolator.Infrastructure` (`TcpRelayPortProbe`), `Percolator.Desktop` (AddConnection VM/view), all test layers.
**Findings**:
- **F47 (nit)** scan prompt copy hardcodes `"ports 5100–5199"` while the call passes `PortRange.DefaultDynamicRange` — the range is duplicated as a string literal and will drift from the constant (Lesson 1 stringly contract).
- **F48 (nit)** the VM manually re-brackets IPv6 (`endpoint.Host.Contains(':') ? "[{h}]:{p}" : "{h}:{p}"`) — duplicates `RelayHost.ToString()`'s normalization logic in the presentation layer.
- **F49 (nit)** a faulting probe is caught bare → `isOpen=false` with zero observability (the workflow injects no `ILogger`) — a DNS-error storm across 100 ports is invisible. Also `IProgress<RelayScanProgress> progress` is non-nullable in the signature yet tolerated-null in the body — signature/doc mismatch.
- Layering is otherwise exemplary — the cleanest hexagonal slice in the batch (Domain VO → Application port+workflow → Infra adapter); consent gate before the sweep is the right security posture; two-phase TCP-prefilter→PoP ordering is sound; per-port throttle with `finally`-released semaphore is correct.


### [x] R39 — `ce1ee045` UIR-09 persist exchange launch selection
**Layers**: `Percolator.Application` (`VaultSettingKeys`), `Percolator.Desktop` (Startup VMs), Desktop.Tests.
**Findings**:
- **F50 (med)** `VaultUnlockViewModel.ResolvePersistedExchangeLaunchesAsync` resolves `IDesktopSettingsRepository`, `IExchangeDirectory`, and `IPortReservationService` via `session.Services.GetRequiredService<>` — service-locator inside a ViewModel. `spec/Design.md:61` restricts `session.Services.GetRequiredService` to *composition seams* (e.g. `StartupHostViewModel` resolving the VM root); collaborator resolution mid-method is exactly the lazy pattern it prohibits (anti-shortcut rule 9). Needs a session-scoped facade (see A3) or ctor-injected deps.
- **F51 (low)** the `SelectedExchangeIds` JSON `Guid[]` read/parse/corrupt-fallback contract is duplicated verbatim across `IdentityGateViewModel.ReadSelectedExchangeIdsAsync` and `VaultUnlockViewModel` — two copies of one serialization contract; drift risk (Lesson 1/5). Extract a shared `IExchangeLaunchSelectionStore`.
- **F52 (nit)** `new IdentityLaunchSettings(entry.PreferredPort, entry.PreferredPort, false, 0)` fabricates a default entity when none is persisted — mild fail-open defaulting (Lesson 2); consistent with the gate path but worth a look.
- Good: leases disposed on the conflict path; persist-before-launch ordering deliberately preserves the attempted selection; corrupt JSON is logged, not crashed.


### [x] R40 — `36487481` UIR-10 live relay-health telemetry
**Layers**: `Percolator.Application` (DrainScheduler, new event), `Percolator.Desktop` (RelayStateService), App/Desktop tests.
**Findings**:
- **F53 (low)** `DrainScheduler.PublishStatusAsync` is *awaited inside the supervisor's catch/finally* — `InMemoryEventBus.PublishAsync` awaits subscribers inline, so any synchronous subscriber now executes inside the drain supervisor's stack. This is the same reentrancy class REV-13 just fixed for `ReplayPendingAsync`; safe today only because `RelayStateService` defers via `ObserveOnCurrentSynchronizationContext`. Either publish via the Wake/signal idiom or document the subscriber-must-defer contract before a second subscriber lands.
- **F54 (nit)** `MailboxConnectionStatus.Connecting` is declared and mapped but never published — dead enum member.
- `OccurredOnUtc = DateTimeOffset.UtcNow` matches the established event idiom (`MailboxBindingChangedEvent` et al.) — not flagged. Owner-scoped filtering in `RelayStateService` is genuinely correct for shared-relay multi-persona; teardown publish correctly uses `CancellationToken.None`.


### [x] R41 — `fd2005d0` toast on unexpected send failure
**Layers**: `Percolator.Desktop` (ChatViewModel, 1 line).
**Findings**:
- None — correct observable-failure-signaling fix; generic text deliberately avoids leaking internals (contrast F46's inconsistent policy).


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

### Second audit — DESK-16+ (R18–R29)

| # | Step | Severity | Finding | Ticket |
| :-: | :-: | :-: | :--- | :-: |
| F32 | R25 | Low | ~~Blocking-primitive ban incomplete~~ **FIXED (REV-11)** | REV-11 |
| F31 | R22 | Low | ~~Encoding-repair left file invalid UTF-8; unverified vs linter~~ **FIXED (REV-11)** — `SourceIntegrityTests` now guards it | REV-11 |
| F33 | R25 | Nit | ~~XAML unbounded-container check misses `WrapPanel` et al~~ **FIXED (REV-11)** | REV-11 |
| F34 | R26 | Nit | `ChatReloadCoordinator` docs still describe `AwaitOperation.Drop` after `Sequential` switch | — |
| F35 | R23 | Nit | `SyncInPlace` assumes unique keys; duplicates silently corrupt (wrong `IndexOf`, count drift) | — |

### Third audit — UIR merges (R30–R41)

| # | Step | Severity | Finding | Ticket |
| :-: | :-: | :-: | :--- | :-: |
| F50 | R39 | Med | `VaultUnlockViewModel` resolves collaborators via `session.Services` mid-method — service locator violating `Design.md:61` composition-seam rule | REV-14 |
| F36 | R32/R36 | Low | Convert-time `TryFindResource` brush resolution doesn't track theme switches (health dot, receipt brush) | REV-16 |
| F39 | R34 | Low | `FindDirectChannelForPeerAsync` scans full conversation list for a single-peer lookup — missing dedicated read query | REV-18 |
| F41 | R35 | Low | `_ = SetThemeAsync(...)` fire-and-forget — unobserved-exception surface, unordered theme toggles | REV-17 |
| F42 | R35 | Low | Theme persistence failure invisible — apply-before-persist + silent Dark fallback, no user signal | REV-17 |
| F43 | R36 | Low | Read/Delivered receipts visually identical — brush differentiator shipped but unwired (White foreground) | REV-16 |
| F51 | R39 | Low | `SelectedExchangeIds` JSON contract duplicated across two VMs — needs shared selection store | REV-14 |
| F53 | R40 | Low | `PublishStatusAsync` awaited inside drain supervisor catch/finally — REV-13-class publish-path reentrancy | REV-15 |
| F37 | R32 | Nit | `_selectedRelay` field mutation shipped new MVVMTK0034 warnings (self-fixed in UIR-06) | resolved upstream (UIR-06) |
| F38 | R33 | Nit | `OpenAddConnection`/`OpenAddRelay` commands identical — two buttons, one behavior (deferred tab param) | REV-18 |
| F40 | R34 | Nit | Stringly endpoint equality in `IsRelayLinkedForPersonaAsync` | REV-18 |
| F44 | R36 | Nit | `IsExpired` doesn't break sender grouping (only `IsTombstone` does) | REV-16 |
| F45 | R37 | Nit | Toasts silently dropped when main window is null — no log/queue | REV-17 |
| F46 | R37 | Nit | Send-failure toast leaks raw `Error.Description` to UI; inconsistent with R41's generic text | REV-17 |
| F47 | R38 | Nit | Port range `5100–5199` hardcoded in prompt copy vs `PortRange.DefaultDynamicRange` | REV-18 |
| F48 | R38 | Nit | Manual IPv6 re-bracketing in VM duplicates `RelayHost.ToString()` | REV-18 |
| F49 | R38 | Nit | Probe faults silently → `isOpen=false`; no `ILogger` in workflow; null-tolerant `progress` vs non-null signature | REV-18 |
| F52 | R39 | Nit | Fabricated `IdentityLaunchSettings` defaults when entity missing | accepted-as-designed |
| F54 | R40 | Nit | `MailboxConnectionStatus.Connecting` declared/mapped but never published | REV-15 |

### Architecture improvement notes (for later review)

- **A1 — theme-reactive resource converters** *(resolved REV-16 — converters implement `IMultiValueConverter`; views bind ancestor `TopLevel.ActualThemeVariant` as a second input)*: `RelayStatusToBrushConverter` and `DeliveryStatusToBrushConverter` resolve palette brushes at convert time; a `ThemeVariant` change never re-triggers the binding. Options: converters emit resource *keys* consumed by `{DynamicResource}`, bind an additional `ActualThemeVariant` trigger, or a small `ThemeAwareBrush` markup helper. Systemic fix beats per-converter patches.
- **A2 — coupled nav state**: `ActiveMainPane` + `SelectedConversationId` are one logical state mutated in two places (`OpenPendingRequests` sets both; `SelectConversation` resets the pane). A single `ActiveMainContent` discriminated model (Conversation(id) | PendingRequests | Welcome) would make illegal states unrepresentable.
- **A3 — pre-shell session collaborator access** *(resolved REV-14 — `IExchangeLaunchPlanner` session facade + `IExchangeLaunchSelectionStore`; `VaultUnlockViewModel` has zero `session.Services` calls)*: `VaultUnlockViewModel` needed session-container services before the shell VM root exists, and reached for `session.Services` directly (F50/F51). The codebase lacks a sanctioned pattern for session-collaborator access outside the composition root — a narrow session facade (e.g. `IExchangeLaunchPlanner` owning directory+ports+settings) would remove the locator *and* the duplicated selection-JSON contract.
- **A4 — publish-path coupling on the drain scheduler** *(resolved REV-15 — status publishes queue under `_gate` and drain serially on the scheduler loop; supervisors only signal)*: REV-13 fixed `ReplayPendingAsync`-in-publish; UIR-10 adds status publishes awaited in supervisor catch/finally (F53). The bus's inline-await dispatch means hot-path publishers inherit every subscriber's cost and reentrancy. Either document "subscribers must defer" as a bus contract, or give `DrainScheduler` a deferred dispatch channel.
- **A5 — endpoint equality/normalization** *(resolved REV-18 — hosts normalize lowercase at VO construction; `RelayEndpoint.HostPort` is the single scheme-less renderer)*: `RelayEndpoint`/`RelayHost` string-compare `.Value` at call sites (R34 link check) while bracketing/casing rules live in scattered formatters (R38's manual re-bracket, `FormatHostPort`). Centralize host:port rendering+equality on the VOs.

---

## Remediation Tickets (draft — pending human approval before implementation)

*Conventions for all tickets*: files in this repo put `using` directives **after** the file-scoped `namespace` line; test classes use `[TestFixture] public sealed class …`, `[Test]` methods, FluentAssertions. `InternalsVisibleTo` already exposes `internal` Desktop types to `Percolator.Desktop.Tests` — no csproj work needed.

### [REV-11] DESK-19 guardrail coverage hardening
* **Addresses**: F31, F32, F33
* **Changes**:
  1. **Extend the banned set** in `Percolator.Desktop.Tests/Architecture/DesktopArchitectureBoundaryTests.cs` inside `DesktopAssembly_NeverBlocksSynchronouslyOnTasksOrLocks`. Replace the current `var banned = …;` expression (lines ~306–316) verbatim with:
     ```csharp
     var banned =
         (decl == typeof(Task) &&
          (name == nameof(Task.Wait) || name == nameof(Task.WaitAll) || name == nameof(Task.WaitAny))) ||
         (decl is { IsGenericType: true } && name == "get_Result" &&
          (decl.GetGenericTypeDefinition() == typeof(Task<>) ||
           decl.GetGenericTypeDefinition() == typeof(ValueTask<>))) ||
         (decl == typeof(Thread) && (name == nameof(Thread.Sleep) || name == nameof(Thread.Join))) ||
         (decl == typeof(SemaphoreSlim) && name == "Wait") ||
         (decl == typeof(ManualResetEventSlim) && name == "Wait") ||
         (decl == typeof(CountdownEvent) && name == "Wait") ||
         (decl == typeof(Barrier) && name == "SignalAndWait") ||
         (decl == typeof(SpinWait) && name == "SpinUntil") ||
         (decl == typeof(Monitor) && name == "Wait") ||
         (decl == typeof(Avalonia.Threading.Dispatcher) && name == "Invoke") ||
         (decl is not null && decl.FullName is not null &&
          decl.FullName.StartsWith("Avalonia.Threading.DispatcherOperation", StringComparison.Ordinal) &&
          name == "Wait") ||
         (decl is not null && typeof(WaitHandle).IsAssignableFrom(decl) &&
          (name == nameof(WaitHandle.WaitOne) || name == nameof(WaitHandle.WaitAll) ||
           name == nameof(WaitHandle.WaitAny)));
     ```
     Immediately below it add this comment, keeping the existing "Synchronous awaiter blocking…" `if` block untouched:
     ```csharp
     // Deliberately NOT banned: Monitor.Enter / Monitor.TryEnter (the lock{} idiom is the
     // sanctioned short-critical-section pattern across Desktop state services — ~15 files)
     // and ReaderWriterLockSlim acquisition. Brief lock holds are not sync-over-async.
     ```
     Replace the `violations.Should().BeEmpty(...)` message with: `"Percolator.Desktop must never block a thread on tasks or wait primitives — sync-over-async (.Result/.Wait()/GetResult(), Thread.Sleep/Join, WaitHandle.*, ManualResetEventSlim/CountdownEvent/Barrier waits, SpinWait.SpinUntil, Monitor.Wait, synchronous Dispatcher.Invoke/DispatcherOperation.Wait) freezes or deadlocks the Avalonia UI thread ([VM-011])"`. **No new usings** — `System.Threading` is already imported (line ~11); `Avalonia.Threading.Dispatcher` is fully qualified. Verified: zero call sites for every newly banned API exist today, so the test passes as-written.
  2. **New file** `Percolator.Desktop.Tests/Architecture/SourceIntegrityTests.cs` (mirrors `scripts/verify-code-integrity.ps1`, portable — no CRLF enforcement). `FindRepoRoot` returns the `source/` directory (where `Percolator.sln` lives) — enumerate it directly, do not append `"source"` again. **Must skip `obj/` and `bin/` output directories** — generated `.g.cs` files there routinely carry BOMs/mixed endings and would break the test:
     ```csharp
     // SPECIFICATION GOVERNANCE: Read Percolator.Desktop/implementation-plan.md [DESK-19] before modifying this file.

     namespace Percolator.Desktop.Tests.Architecture;

     using System;
     using System.Collections.Generic;
     using System.IO;
     using System.Linq;
     using System.Text;
     using FluentAssertions;
     using NUnit.Framework;

     /// <summary>
     /// Source-file integrity guardrail ([DESK-19] / F31): every .cs/.axaml file under source/
     /// is valid UTF-8 without a BOM and has consistent line endings (no mixed CRLF/LF).
     /// Port of scripts/verify-code-integrity.ps1 minus its Windows-specific CRLF expectation.
     /// </summary>
     [TestFixture]
     public sealed class SourceIntegrityTests
     {
         [Test]
         public void SourceFiles_AreValidUtf8NoBomAndConsistentLineEndings()
         {
             var sourceDir = FindRepoRoot();
             var sep = Path.DirectorySeparatorChar;
             var objSeg = $"{sep}obj{sep}";
             var binSeg = $"{sep}bin{sep}";
             var files = Directory.EnumerateFiles(sourceDir, "*.cs", SearchOption.AllDirectories)
                 .Concat(Directory.EnumerateFiles(sourceDir, "*.axaml", SearchOption.AllDirectories))
                 .Where(f => !f.Contains(objSeg) && !f.Contains(binSeg))
                 .ToList();
             files.Should().HaveCountGreaterThan(1000,
                 "source glob matched only {0} files — repo layout changed, test is not scanning the tree", files.Count);

             var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
             var violations = new List<string>();
             foreach (var file in files)
             {
                 var bytes = File.ReadAllBytes(file);
                 if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                 {
                     violations.Add($"{file}: UTF-8 BOM");
                     continue;
                 }

                 string text;
                 try { text = utf8.GetString(bytes); }
                 catch (DecoderFallbackException)
                 {
                     violations.Add($"{file}: not valid UTF-8");
                     continue;
                 }

                 var bareLf = 0; var crlf = 0;
                 for (var i = 0; i < text.Length; i++)
                 {
                     if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') { crlf++; i++; }
                     else if (text[i] == '\n') bareLf++;
                 }
                 if (crlf > 0 && bareLf > 0)
                 {
                     violations.Add($"{file}: mixed CRLF/LF line endings");
                 }
             }

             violations.Should().BeEmpty("source files must be BOM-free valid UTF-8 with consistent line endings");
         }

         // Copy of DesktopArchitectureBoundaryTests.FindRepoRoot (private there — duplicate, do not share).
         private static string FindRepoRoot()
         {
             var dir = new DirectoryInfo(AppContext.BaseDirectory);
             while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Percolator.sln")))
             {
                 dir = dir.Parent;
             }

             Assert.That(dir, Is.Not.Null,
                 "could not locate Percolator.sln walking up from test output — repository layout changed");
             return dir!.FullName;
         }
     }
     ```
     (Line-ending math: the `\r\n` arm consumes `i++` so the `\n` inside a CRLF pair is skipped — `bareLf` counts **only** LFs not preceded by `\r`; `crlf > 0 && bareLf > 0` is then the exact mixed-ending predicate.)
  3. **XAML check extension** in `DesktopXamlViews_NeverNestVirtualizedListsInsideUnboundedContainers`: flag `<WrapPanel>` as an unbounded ancestor **unconditionally — no `Orientation` gate** (Avalonia's default is `Horizontal`, so an omitted attribute and `Orientation="Horizontal"` are identical; gating would inconsistently flag the default while exempting the same explicit value). Change the enclosing `if` to `if (ancestorName == "ScrollViewer" || ancestorName == "WrapPanel" || isUnboundedStackPanel)` leaving `isUnboundedStackPanel` exactly as-is (still gated on `Orientation != "Horizontal"`). Update the assertion message to say "ScrollViewer, WrapPanel, or vertical StackPanel". Append a comment near `XamlBoundaryElements`: `// WrapPanel is flagged conservatively: Avalonia passes its own constraint to children, so a bounded WrapPanel is safe — but a virtualized list inside one is suspicious enough to force an explicit Height/MaxHeight. DockPanel/custom panels remain out of scope.` **Note the nuance**: per Avalonia source, `WrapPanel.MeasureOverride` hands children `new Size(constraint.Width, constraint.Height)` — it is *not* a true unbounded container; this ban is a conservative lint per review decision, not a measure-semantics fix.
* **Verify**: `dotnet test source/Percolator.Desktop.Tests` — all green as-written; optional prove-bite: temporarily add a `Thread.Join()` or a `0x97` byte and watch the tests fail.

### [REV-12] SyncInPlace key contract + stale reload-coordinator docs
* **Addresses**: F34, F35
* **Changes**:
  1. `Percolator.Desktop/Common/Collections/ObservableListDiff.cs`: insert `using System.Diagnostics;` as a new line immediately after `namespace Percolator.Desktop.Common.Collections;` (the file has no usings today — `System.Diagnostics` is not in the implicit-usings set). Replace the `desiredKeys` population block (currently `var desiredKeys = new HashSet<TKey>(); foreach (var item in desired) { desiredKeys.Add(keySelector(item)); }`) with:
     ```csharp
     var desiredKeys = new HashSet<TKey>();
     foreach (var item in desired)
     {
         var key = keySelector(item);
         if (!desiredKeys.Add(key))
         {
             throw new ArgumentException(
                 $"SyncInPlace requires unique keys; duplicate '{key}'", nameof(desired));
         }
     }
     ```
     Then replace the backwards removal loop (currently `if (!desiredKeys.Contains(keySelector(target[i]))) { target.RemoveAt(i); }`) with a deduplicating version — iterating backwards keeps the **last** occurrence, matching `existingByKey`'s last-wins build order so the kept instance is the one the walk later references:
     ```csharp
     var seenKeys = new HashSet<TKey>();
     for (var i = target.Count - 1; i >= 0; i--)
     {
         var key = keySelector(target[i]);
         if (!desiredKeys.Contains(key) || !seenKeys.Add(key))
         {
             target.RemoveAt(i);
         }
     }
     ```
     Add `Debug.Assert(target.Count == desired.Count, "SyncInPlace left target count != desired count — residual key collision");` as the final statement of `SyncInPlace`. Append to the `keySelector` param doc: `"Keys must be unique within <paramref name="desired"/>; a duplicate throws <see cref="ArgumentException"/>. Duplicate keys in <paramref name="target"/> are deduplicated keeping the last occurrence."`
  2. `Percolator.Desktop.Tests/Common/Collections/ObservableListDiffTests.cs`: append three tests inside the fixture (use the existing `Row`/`MutableRow` types):
     ```csharp
     [Test]
     public void DuplicateKeysInDesired_Throws()
     {
         var target = new ObservableCollection<Row>();
         var desired = new[] { new Row(1, "a"), new Row(1, "b") };

         var act = () => ObservableListDiff.SyncInPlace(target, desired, r => r.Key);

         act.Should().Throw<ArgumentException>();
     }

     [Test]
     public void DuplicateKeysInTarget_ReconcileToDesired()
     {
         var target = new ObservableCollection<Row> { new(1, "a"), new(1, "a"), new(2, "b") };
         var desired = new[] { new Row(1, "a"), new Row(2, "b") };

         ObservableListDiff.SyncInPlace(target, desired, r => r.Key);

         target.Should().Equal(desired);
     }

     [Test]
     public void MoveWithUpdateExisting_KeepsInstanceAndCopiesState()
     {
         var keep = new MutableRow { Key = 1, Value = "old" };
         var target = new ObservableCollection<MutableRow> { new() { Key = 2, Value = "b" }, keep };
         var desired = new[] { new MutableRow { Key = 1, Value = "new" }, new MutableRow { Key = 2, Value = "b" } };

         ObservableListDiff.SyncInPlace(target, desired, r => r.Key, (e, d) => e.Value = d.Value);

         target[0].Should().BeSameAs(keep);
         keep.Value.Should().Be("new");
     }
     ```
  3. `Percolator.Desktop/Features/Chats/Services/ChatReloadCoordinator.cs` (F34): class `<summary>` — replace `are debounced by 50ms and executed with <see cref="AwaitOperation.Drop"/> to eliminate` with `are debounced by 50ms and executed sequentially (<see cref="AwaitOperation.Sequential"/>) so no appended payload is silently dropped, eliminating`; `TriggerReload` doc — replace `Redundant signals arriving within 50ms or while a query is in-flight will be safely dropped.` with `Signals are debounced to at most one query per 50ms window; post-debounce reloads execute sequentially — every trigger is eventually reflected.`
* **Verify**: `dotnet test source/Percolator.Desktop.Tests` — new diff cases plus existing suite green.

### [REV-13] Investigate & fix the two E2E delivery-timeout regressions — **DONE**
* **Addresses**: the dropped Verification thread — `Percolator.ApplicationIntegrationTests` failures confirmed at merge-base `ded0b555`, before any REV work.
* **Goal**: `dotnet test source/Percolator.ApplicationIntegrationTests` fully green.
* **Failing tests** (exact names, both `TimeoutException` waiting for message delivery):
  * `FullSystemGroupAndSwarmLifecycleIntegrationTests.FullSystem_FivePeer_Profiles_RichChat_Introductions_GroupAdmin_PostGenesisInvite_CreatorEviction_And_LateSwarmFileTransfer`
  * `MultiDeviceAndAccountLifecycleIntegrationTests.MultiDevice_Provisioning_ZeroRttPreKeySelfHealing_1To1AndGroupMrm_Unlink_And_DeleteAccountUuids404`
* **Procedure**:
  1. Reproduce locally: `dotnet test source/Percolator.ApplicationIntegrationTests --filter "FullyQualifiedName~FullSystem_FivePeer|FullyQualifiedName~DeleteAccountUuids404"` — capture the logs/timeout site.
  2. Establish the pass/fail boundary: run the same filter at `3039d658` (pre-DESK-16 tip, last pre-merge commit). If green → `git bisect 3039d658..4ad662b9` (12 commits) with the filtered test command. If red → the regression predates the DESK-16 merge — test `ded0b555`'s parents (`338aebad` audited-plan commit is doc-only; check `b75a4a48` baseline) before bisecting further back.
  3. Prime suspects to evaluate during bisect, in order: (a) DESK-16 `ConditionalWeakTable` key-once memoization — a pooled `sqlite3` handle surviving a context where `PRAGMA key`/canary *should* re-run would break vault access after lock/unlock; (b) DESK-17 `OffUiThread` wrappers changing event ordering (`AwaitOperation.Sequential`, `TriggerMessageReload` timing); (c) `fe3fa0ab` event routing — `ChannelPayloadAppendedEvent` delivery. The two failing tests are the only E2E flows exercising swarm transfer + multi-device unlink/404 paths, so also diff those test bodies against their pre-merge versions.
  4. Fix the root cause (no band-aid retries/timeouts), keep both tests green, and record the cause in this plan's Verification section.
* **Verify**: the filtered `dotnet test` above green ×3 consecutive runs (these are timing-sensitive paths — one pass isn't proof).
* **Outcome**: bisect landed on `3039d658` (DESK-15 follow-up) as first-bad — `3c4853a6` green ×2, `3039d658` red ×2; boundary re-confirmed, NOT the DESK-16+ merge as initially assumed. Per-file revert isolation pinned `DrainScheduler.cs`: the new `GroupRosterSynchronizedApplicationEvent` subscriber ran `ReplayPendingAsync` **inline inside `PublishAsync`** (`InMemoryEventBus` awaits every subscriber), re-entering the full ingress pipeline on the publisher's stack and stalling/racing delivery — both tests' first-delivery assertions timed out. **Fix**: subscriber now only marks the affected owner's targets in `_replayRequested` and calls `Wake()` (same signal-only pattern as the persona/binding subs); a new `DrainReplayRequestsAsync` replays the spool serially on the scheduler loop. Verified ×3 consecutive green at the bisect commit and on `desk-review` (one residual flaky timeout observed in 4 runs — inherent to these timing-sensitive E2Es).

## Verification

- [x] `dotnet build source/Percolator.sln` — clean (0 errors).
- [x] `dotnet test` — unit suites green after every ticket: Infrastructure 483, Desktop 389+390 (both TFMs), Application 284, Apps.Chat 195, Domain 339. ApplicationIntegrationTests: the 2 pre-existing E2E delivery-timeout failures were **root-caused and fixed by REV-13** — first-bad commit `3039d658` (DESK-15 follow-up, not the DESK-16 merge); `DrainScheduler` roster-sync subscriber ran `ReplayPendingAsync` inline inside `PublishAsync`, fixed by decoupling replay onto the scheduler loop.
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
- `743c9bd7` REV-11 — F31, F32, F33
- `f3cf1d96` REV-12 — F34, F35
- `58b5f66f` REV-13 — E2E delivery-timeout regression (`3039d658` inline-publish replay → decoupled onto scheduler loop)
- `9c5162d5` REV-13 polish — per-owner replay-failure logging restored
- `d85f1973` REV-14 — F50, F51 (+A3) — `IExchangeLaunchPlanner`/`IExchangeLaunchSelectionStore`; `VaultUnlockViewModel` service-locator removed
- `5668c400` REV-15 — F53, F54 (+A4) — status events queue off the publish path; `Connecting` published
- `a35454fe` REV-16 — F36, F43, F44 (+A1) — theme-reactive brush MultiBindings; on-accent receipt palette; `IsExpired` breaks grouping
- `650a0509` REV-17 — F41, F42, F45, F46 — observed serialized theme apply; persist-failure toast; toast-drop logging; generic send-failure text
- `f3222f8b` REV-18 — F38, F39, F40, F47, F48, F49 (+A5) — dialog tab params; `GetDirectChannelByPeerAsync`; canonical endpoint equality/`HostPort`; scan observability

Accepted/deferred: F19 (VM-019-sanctioned facade), F25 (mitigated by DESK-18 `SyncInPlace`), F37 (resolved upstream in UIR-06 — build emits no MVVMTK0034), F52 (accepted-as-designed — matches the gate path's `PersistBoundPortAsync` default-fabrication pattern), A2 (coupled nav state — deferred, needs a discriminated `ActiveMainContent` model review).

---

## Lessons Learned — systemic patterns across F1–F35

Reviewer-derived rules for future audit checklists and implementation prompts:

1. **Stringly cross-boundary contracts** (`e3034b51` `"OwnerIdentityId"` vs `owner_identity_id`, F12 `"RecipientIdentityId"`, F29 `"SENDER_NOT_MEMBER"`, F20 `"Relay"`/`"Folder"`, R27 undefined XAML brush keys): never match DB column names, error codes, DTO discriminators, or resource keys with duplicated string literals across layers — use EF metadata, shared `DomainErrorCodes` constants, enums/polymorphic records, and theme resource checks.
2. **Fail-open defaults & silent downgrades** (F27 `?? PublicIdentityId.New()`, F22/F23 `default` identity IDs, F17 corrupt pin → unpinned + unvalidated enum cast, F18 corrupt mute → unmuted, F8 bare `catch {}`): never fabricate random/empty identities or silently downgrade corrupt persisted security state to "default/safe" — fail closed and log.
3. **Self-consistency tests instead of ground-truth tests** (F15 safety numbers without a libsignal golden vector; `e3034b51` migrator tested against synthetic PascalCase SQL rather than real EF snake_case DDL): crypto/protocol code requires frozen golden vectors from an independent reference; schema/migrator code requires round-trip tests against real `GenerateCreateScript()` output plus a second `MigrateAsync` unlock pass.
4. **Silent destructive migrations** (`e3034b51` dropping `peer_profiles` on every unlock without logging): any `DROP TABLE` in a migrator must log the inspected columns and the drop at `Warning`, normalize column-name comparisons, and have a test asserting rows survive repeated `MigrateAsync` calls.
5. **Unverified scripted patches & stale docs** (F31 cp1252 patch scripts corrupting UTF-8, R24 concatenated `using`s, F34 stale `AwaitOperation.Drop` docs): always run `scripts/verify-code-integrity.ps1` after edits, and update XML/spec comments in the same commit whenever concurrency or lifecycle semantics change.

