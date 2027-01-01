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

**Status: Complete** — shipped `5f58292d` (merged to `main` as `a61f7bed`).

The `3000b4e8` SSRF gate added `TrustedEndpointValidator` inside
`GroupAvatarCache`, which rejected the path-relative `/blobs/x` URIs that
`UploadBlindBlob` has always returned — so every avatar surface failed before
reaching the local chunk-store fast path. Fixed by resolving path-relative
blob URIs against the channel's relay anchor in `GroupAvatarCache`,
canonicalizing `RelayEndpointUri` to an absolute `percolator://` URI at upload
in `BlobStorageService`, and switching `SqlGroupProfileQueryService` to
`RelayEndpoint.Create` so a non-canonical stored endpoint can't fault the
profile read.

## Issue B — group-invite flyout lacks profile names and pics

**Status: Complete** — shipped `f5e99e17` (merged to `main` as `68f63ace`).

Invite candidates rendered GUIDs for names and no pics: `PeerContacts.Nickname`
only ever holds a `SenderIdentityId` string, and `AvatarBytes` was read off
direct-conversation rows that group-only contacts don't have. Fixed by
enriching `LoadInviteCandidatesAsync` with `GetPeerProfilesAsync` and
`IPersonaAvatarCache` — the same lookup the group-creation picker already
uses — with no model or view changes required.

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

---

## Issue C — ghost relay: persona selection silently hosts a full relay

**Status: Complete** — C1–C6 implemented and green (Desktop 599/600,
Application 340, Infrastructure 597, Chat 261, Simulator 26/28; QMS audit
passed).

**Why (context only):** `KestrelPeerTransportServer` auto-starts as
`IHostedService` on every session and maps all five relay gRPC endpoints; a
persisted+launch-selected self-hosted Exchange binds `0.0.0.0:5100` and
answers group RPCs against `SqliteRelayLedgerRepository` — groups land in
`percolator.db`, never the intended relay. `CreateGroupAsync` requires a
successful `CreateGroup` RPC, so the answering server was the persona's own
listener. No inbound consumer exists — every `IPeerGrpcChannelFactory` call
dials a relay/exchange endpoint.

### Step C1 — decouple transport from session host

| File | Edit |
|---|---|
| `Percolator.Infrastructure/DependencyInjection/InfrastructureServiceCollectionExtensions.cs:82` | Delete `services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<KestrelPeerTransportServer>());` |
| `Percolator.Infrastructure/Transport/KestrelPeerTransportServer.cs:23` | `IPeerTransportServer, IHostedService` → `IPeerTransportServer` |
| `KestrelPeerTransportServer.cs:200-208` | Delete the two explicit `IHostedService.StartAsync/StopAsync` forwards |
| `Percolator.Infrastructure/Transport/PeerTransportServerOptions.cs:14` | `BindAddress` default `IPAddress.Any` → `IPAddress.Loopback` |

Confirmed-safe: `ExchangeDirectoryService.StartSelfHostedEndpointAsync`
(invoked from `ExchangeLaunchPlanner` line 98, `IdentityGateViewModel` ~line
258) is the only `StartAsync` caller; `TestRelayServer` starts via
`StartTransportStep`; `TestPersonaNode` iterates `GetServices<IHostedService>`
— transport simply absents. `ExchangeManageViewModel` only reads `IsRunning`.

### Step C2 — gate the three relay-table pruners

Files: `Percolator.Infrastructure/Maintenance/RelayPreKeyDirectoryPruner.cs`,
`RelayProfileSlotPruner.cs`, `RelayQueuedEnvelopePruner.cs`

Each: add ctor param `ISelfHostedRelayIdentityContext? selfHostedRelay = null`
(public **and** `internal` test ctors — optional so standalone
`Percolator.Relay` via `PostgresServiceCollectionExtensions.cs:50-52` stays
unregistered/unconditional), store the field, and prepend to `SweepAsync`:

```csharp
if (_selfHostedRelay is not null && _selfHostedRelay.RelayIdentityId is null)
{
    return 0;
}
```

Keep unconditionally: `RelayMailboxDrainHost`, `RelayGroupStreamWorker`,
`OutboxDispatchHost`, `OutboxRetentionPruner`, `RelayBlobRetentionPruner`
(prunes `%LocalAppData%/Percolator/Blobs` == `LocalFileChunkStore` dir),
`UdpStunResponderService` (self-gates on `SwarmTracker`).

### Step C3 — converge stored endpoint to bound port

| File | Edit |
|---|---|
| `Percolator.Desktop/Features/Startup/Models/ExchangeModels.cs` `ExchangeDirectoryEntry` | Add `int? LastBoundPort` after `PreferredPort` |
| `ExchangeDirectoryService.ToEntry` | Map `entity.LastBoundPort` |
| `ExchangeTileViewModel` | `EffectivePort = entry.LastBoundPort ?? entry.PreferredPort` |
| `Percolator.Domain/Delivery/Ports/IRelayDirectory.cs` | Add `Task<DomainResult> UpdateLocalRelayHostEndpointAsync(PublicIdentityId relayIdentityId, RelayEndpoint endpoint, CancellationToken ct = default);` |
| `Percolator.Application/Delivery/RelayDirectoryService.cs` | Impl: `_relayRepository.GetByIdAsync` → fail `RELAY_NOT_SELF_HOSTED` unless a `RelayHost`-role `IdentityProfile` exists via `_profileRepository` → `registration.UpdateEndpoint(endpoint)` → `_relayRepository.SaveAsync` |
| `ExchangeDirectoryService.StartSelfHostedEndpointAsync` | After successful `_transport.StartAsync`, when `_transport.BoundPort is { } bp`: `await _directory.UpdateLocalRelayHostEndpointAsync(new PublicIdentityId(exchange.RelayIdentityId), RelayEndpoint.FromHostAndPort(SelfHostedBindHost, bp.Value), ct)` — unconditional converge, self-heals stale entries |
| `ExchangeLaunchPlanner.ResolvePersistedExchangeLaunchesAsync` | `_logger.LogWarning` when `lease.Port != entry.PreferredPort` |

### Step C4 — delete self-hosted exchange

| File | Edit |
|---|---|
| `ISelfHostedRelayIdentityContext` + `SelfHostedRelayIdentityContext` (`Percolator.Application/Ports/ISelfHostedRelayIdentityContext.cs`) | Add `void ClearRelayIdentity()` → `RelayIdentityId = null` |
| `IExchangeDirectory` (`Percolator.Desktop/Common/Services/IExchangeDirectory.cs`) | Add `Task<DomainResult> DeleteSelfHostedAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default);` |
| `ExchangeDirectoryService` ctor | Add deps `IRelayDeletionWorkflow` (singleton, `SqliteServiceCollectionExtensions.cs:258`) and `IExchangeLaunchSelectionStore` — resolves via `AddTransient` (`DesktopSessionServiceCollectionExtensions.cs:42`) |

`DeleteSelfHostedAsync` sequence:

1. `_directory.ListAsync` → fail `RELAY_NOT_SELF_HOSTED` unless
   `IsLocalRelayHost`.
2. If `_selfHostedRelay.RelayIdentityId?.Value == relayIdentityId.Value`
   (NOT bare `IsRunning` — a running exchange A must survive deleting
   stopped exchange B): `await _transport.StopAsync(ct)`;
   `_selfHostedRelay.ClearRelayIdentity()`.
3. Per `LinkedOwnerIdentityIds`:
   `_relayDeletionWorkflow.UnlinkPersonaFromRelayAsync(personaId, relayId, purgeOrDeleteMailbox: false, ct)`
   — `false`: step 4 shreds the whole local store; the per-persona
   `PersonaRelayUnlinkedEvent` publications refresh the rail.
4. `_relayDeletionWorkflow.DeleteExchangeRegistrationAsync(relayId, ct)`
   — existing full shred (registrations, secret params, ledger epochs,
   pending regs, associations, RelayHost profile, identity keys, settings).
5. `_selectionStore.LoadAsync` → remove `relayIdentityId.Value` →
   `SaveAsync`.

Lease: nothing to release — `Lease.Dispose()` → `ReleasePort` runs inside
`StartSelfHostedEndpointAsync` before bind; the Kestrel socket holds the
port and `StopAsync` frees it.

| File | Edit |
|---|---|
| `ExchangeManageViewModel.DeleteExchangeAsync` (line 258) | `IsSelfHosted` → call `_exchanges.DeleteSelfHostedAsync`; remote keeps existing `DeleteExchangeRegistrationAsync` call. `CanDeleteExchange` → `_initialized && (IsSelfHosted || !IsExchangeRunning)` |
| `RelayStateService` | Subscribe `PersonaRelayUnlinkedEvent` — `RelayStateService` only watches `RelayConnectionStatusChangedEvent`, so the deleted exchange's tile would linger on the left rail. Copy the existing handler's owner-guard shape (`ObserveEvent<PersonaRelayUnlinkedEvent>().ObserveOnCurrentSynchronizationContext().Subscribe(...)` → `lock (_lock)` read `_activePersonaId`, bail if null or `evt.OwnerIdentityId != active`, else `_ = LoadRelaysForPersonaAsync(evt.OwnerIdentityId, CancellationToken.None)`), `.AddTo(ref _bag)` |

### Step C5 — relay pickers demote self-hosted (never the silent default)

| File | Edit |
|---|---|
| `Percolator.Desktop/Features/Chats/ViewModels/GroupCreationDialogViewModel.cs:131` | `SelectedRelay = AvailableRelays.FirstOrDefault(r => !r.IsLocalRelayHost) ?? AvailableRelays[0];` (only the no-parameter fallback; the `parameter.SelectedRelayIdentityId` branch stays) |
| `GroupCreationDialog.axaml` ComboBox | `ItemTemplate`: `"self-hosted"` TextBlock, `IsVisible="{Binding IsLocalRelayHost}"` |
| `Percolator.Simulator/Features/Dialogs/AddPersonaDialogViewModel.cs:17` | `record RelayOption(string Label, RelayEndpoint? Endpoint, bool IsSelfHosted = false)`; set `true` on exchange-sourced options in all four dialogs |
| `NewGroupDialogViewModel` ~103, `ShareInvitationDialogViewModel` ~84, `LinkExchangeDialogViewModel` ~68, `AddPersonaDialogViewModel` ~62 (sim) | Two-stage fallback — `AvailableRelays.FirstOrDefault(o => !o.IsSelfHosted && o.Endpoint is not null) ?? AvailableRelays.FirstOrDefault(o => o.Endpoint is not null) ?? AvailableRelays[0]` — every sim exchange is `IsSelfHosted`, so the second stage preserves today's default-first-exchange behavior (single-stage would regress `AddPersonaDialogViewModel` to the `"None (Unlinked)"` placeholder at index 0) |

### Step C6 — rewrite the red repro test (test-only)

`Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs:1578`
— replace `MemberJoin_WhenRelayLedgerLacksAvatar_WipesLocalAvatar` with:

- `MemberJoin_PersistsAvatar_WhenLedgerRetainsAvatar` — same flow minus the
  `SetAvatar(null)` ledger strip: assert `Avatar` stays
  `GroupAvatarState.Custom` after reconcile and no `SetAvatar` delta was
  applied post-create.
- `SetAvatar_Null_Clear_PropagatesToReconcilingMember` — commit
  `RelayMutationDelta.SetAvatar(null)` relay-side, reconcile, assert local
  `Avatar` is `GroupAvatarState.None`.

Null-in-snapshot = cleared is correct semantics (`SqliteRelayLedgerRepository`
verified symmetric on all read/write paths) — no production change.

### Verification

- `DirectoryServiceTests`: new ctor mocks; endpoint-converge call asserted;
  `DeleteSelfHostedAsync` full sequence; unlink events published.
- `RelayDirectoryServiceTests`: `UpdateLocalRelayHostEndpointAsync`
  persists; rejects non-RelayHost ids.
- `ExchangeViewModelTests`/`IdentityGateViewModelTests`: delete allowed
  while running for self-hosted.
- `GroupCreationDialogViewModelTests`: default skips `IsLocalRelayHost`.
- Pruner tests: `SweepAsync` → 0 when context set + `RelayIdentityId` null.
- `KestrelPeerTransportServerTests`: `IHostedService` gone; explicit
  `StartAsync` unchanged.
- Manual: persona select → no firewall prompt; nothing on `:5100` except
  docker/wslrelay; create group with WSL relay down → visible failure.

---

## Issue E — Identity Gate / vault-unlock polish

**Status: Complete** — E1–E5 implemented; spec files are rule catalogs
(Enter `KeyBinding` already matches VIEW-009) — no spec edits required.

Files carry SPECIFICATION GOVERNANCE banners — read and update
`Percolator.Desktop/spec/View.spec.md` + `spec/ViewModel.spec.md` with each
change.

### E1 — footer checkbox clip (`IdentityGateView.axaml` ~293)

Footer `Grid ColumnDefinitions="*,Auto,Auto"` → `RowDefinitions="Auto,Auto"`.
Row 0: the `AutoStartRequested` CheckBox. Row 1: right-aligned horizontal
`StackPanel` holding `+ New Persona` + `Launch Selected Personas →`.

### E2 — pre-select persona + Enter (`IdentityGateViewModel.LoadAsync`, view)

After the `_personaList` populate loop, before `RefreshDerivedState()`:

```csharp
var lastActive = await _settings.GetAppSettingAsync(VaultSettingKeys.LastActiveIdentityId, ct);
var preselect = _personaList.Count == 1
    ? _personaList[0]
    : _personaList.FirstOrDefault(p => p.IdentityId.Value.ToString("N") == lastActive);
if (preselect is not null) preselect.IsSelected = true;
```

Persist in `LaunchPersonasAsync` after the descriptor loop:
`if (descriptors.Count == 1) await _settings.SetAppSettingAsync(
VaultSettingKeys.LastActiveIdentityId, descriptors[0].IdentityId.Value.ToString("N"), ct)`
— the key (`IVaultSettingsStore.cs:30`) currently has no production writer;
use the `IdentityId` property name as declared on `SelectablePersonaModel`.

View: `<UserControl.KeyBindings><KeyBinding Gesture="Enter"
Command="{Binding LaunchPersonasCommand}" /></UserControl.KeyBindings>`
(mirror `VaultUnlockView`'s Shift+Enter block).

### E3 — checked persona-card fill (`CustomStyles.axaml` ~199)

Inside the existing `ToggleButton.persona-toggle` style block add:

```xml
<Style Selector="^:checked /template/ ContentPresenter">
    <Setter Property="Background" Value="{DynamicResource SubtleFillColorSecondaryBrush}" />
</Style>
```

Existing `^:checked Border.persona-card` accent ring stays.

### E4 — collapse empty Exchanges section (`IdentityGateView.axaml` ~137-280)

`IdentityGateViewModel`: `[ObservableProperty] private bool _hasExchanges;`
set in `RefreshDerivedState()` to `_exchangeList.Count > 0`. View: wrap the
exchanges section (heading + ItemsControl + 120×120 `+` tile) with
`IsVisible="{Binding HasExchanges}"`; add compact `Button Content="+ Host a
local exchange (advanced)" Command="{Binding CreateExchangeCommand}"
IsVisible="{Binding !HasExchanges}"` in its place — carry over the `+`
tile's `IsEnabled="{Binding IsExchangeCreateEnabled}"`,
`ToolTip.Tip="{Binding ExchangeCreateTooltip}"`, and
`Classes.ghosted="{Binding IsOnboardingActive}"` so the onboarding gate
still applies when no exchanges exist.

### E5 — `VaultUnlockView.axaml` layout

Single centered `StackPanel`: after `ErrorMessage` place `Unlock` `Button`
(`Classes="accent"`, `IsEnabled="{Binding !IsBusy}"`,
`HorizontalAlignment="Stretch"`) + `FAProgressRing` (`Margin="0,8,0,0"`,
`HorizontalAlignment="Center"`); delete the bottom `Grid`; outer
`RowDefinitions` → `*`. `PasswordInput` gets
`Classes="revealPasswordButton"`.

### Verification

- `IdentityGateViewModelTests`: single-persona auto-select; persisted
  `LastActiveIdentityId` matches among several.
- Manual: unclipped footer; Enter launches; checked card = tinted surface +
  accent ring; empty vault → advanced-only button; accent unlock button
  under password + reveal eye.
