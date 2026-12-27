# Percolator.Desktop Implementation Plan

Authoritative references: [`spec/Design.md`](spec/Design.md) (architecture & invariants), [`shell-flow.md`](shell-flow.md) (UX & layout).

## Implementation Constraints (Apply to Every Ticket)

- **Platform & Packages**: .NET 10 (`net10.0-windows10.0.19041.0;net10.0` on Windows, `net10.0` elsewhere), Avalonia UI `11.2.5`, FluentAvalonia `2.1.0`, CommunityToolkit.Mvvm `8.4.0`, R3 `1.3.1`, ObservableCollections.R3 `3.3.4`. **Do not add new NuGet packages.**
- **No EF Core migrations**: Pre-production dev only. Modify entity classes and `PercolatorDbContext.OnModelCreating` directly; `GenerateCreateScript()` creates fresh schemas and developers delete local `.db` files on schema changes.
- **Strict DI Lifetimes (`ValidateScopes = true`, `ValidateOnBuild = true`, `[VM-003]`)**:
  - `DesktopStage2SessionFactory` enables `ValidateScopes` and `ValidateOnBuild`.
  - **Singleton** services (`RelayStateService`, `InboundRequestStateService`, `ConversationStateService`, `CurrentPersonaService`, `ShellNavigationStateService`, `ChatDraftStateService`, `SessionScopeFactory`) MUST NOT ctor-inject **Scoped** services (`IProfileSyncWorkflow`, `IGroupLifecycleService`, `IChatService`, `IRelayLinkWorkflow`, `IPersonaProvisioningService`, `IOutboundConnectionWorkflow`). Resolve scoped workflows inside `using var scope = _scopeFactory.CreateScope();` via `IServiceScopeFactory`.
  - **Dialog ViewModels** opened via `IWindowManager.ShowDialogAsync<TVm, ...>` run inside a per-dialog `IServiceScope` and MAY ctor-inject scoped workflows directly (never inject `IServiceProvider` or `IServiceScopeFactory` into ViewModels).
  - Every constructor dependency MUST be non-nullable and validated with `ArgumentNullException.ThrowIfNull(...)`. Nullable optional service parameters (`= null`) are forbidden.
- **Strict CQRS (`[VM-006]`)**: Desktop ViewModels and UI State Services MUST NOT inject write-side `*Repository` interfaces from `Percolator.Domain` or `Percolator.Infrastructure.Persistence` (except `IDesktopSettingsRepository` for UI layout/preferences). Read UI data exclusively through `*QueryService` ports returning immutable `*ReadModel` records.
- **Dialog Prompts (`[VM-014]`)**: Use `IDialogService.ShowAsync(new DialogRequest(Title, Message, PrimaryButtonText, CloseButtonText), ct)` which returns `Task<DialogResult>` (`DialogResult.Primary` vs. `DialogResult.None`). Never construct modal windows in ViewModels or code-behind.
- **R3 & Collections (`[R3-002]`, `[R3-011]`, `[VM-018]`, `[VM-019]`)**:
  - Filter/debounce/sort off the UI thread; marshal only at the terminal `.ObserveOnCurrentSynchronizationContext()` / `.ObserveOnUIThread()`.
  - Always create UI collection projections with:
    `SynchronizationContext.Current != null ? view.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current) : view.ToNotifyCollectionChanged()`
    and `.AddTo(ref Bag)`.
  - Every `.axaml` root and `DataTemplate` MUST declare explicit `x:DataType`.
- **No `GlobalUsings.cs` shims & Zero `Task.Delay` in tests (`[VM-010]`)**: Use explicit `using` statements and `FakeTimeProvider` / R3 / `TaskCompletionSource` synchronization.

---

## Tickets (`[DESK-08]` – `[DESK-15]`)

### [DESK-08] Protocol Drift Cleanup, Windows TLS Wiring & Relay Bootstrap Parity
* **Goal**: Enable real Windows SChannel TLS 1.3 transport in Desktop, wire canonical relay/pre-key/profile bootstrap on both Screen 2 launch and in-shell relay linking, delete dead direct-P2P/port-range code, and switch the shell to the Relays-Only Left Rail + Per-Relay Pinned `Direct Messages` / `Groups` Right Sidebar.
* **Exact Changes**:
  1. **Windows Multi-Targeting & SChannel TLS 1.3 Override**:
     * In `Percolator.Desktop/Percolator.Desktop.csproj` and `Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj`, replace `<TargetFramework>net10.0</TargetFramework>` with:
       ```xml
       <TargetFrameworks Condition="$([MSBuild]::IsOSPlatform('Windows'))">net10.0-windows10.0.19041.0;net10.0</TargetFrameworks>
       <TargetFrameworks Condition="!$([MSBuild]::IsOSPlatform('Windows'))">net10.0</TargetFrameworks>
       ```
       and add the conditional project reference (matching `Percolator.Simulator.csproj`):
       ```xml
       <ItemGroup Condition="$(TargetFramework.StartsWith('net10.0-windows'))">
         <ProjectReference Include="..\Percolator.Infrastructure.Windows\Percolator.Infrastructure.Windows.csproj" />
       </ItemGroup>
       ```
     * In `Percolator.Desktop/Common/Session/DesktopStage2SessionFactory.cs` inside `builder.ConfigureServices`, right after `services.AddFileTransferInfrastructure();` and before `services.AddDesktopSessionServices(_stage1);`, add:
       ```csharp
       #if WINDOWS
       if (OperatingSystem.IsWindows())
       {
           services.AddWindowsInfrastructureOverrides();
       }
       #endif
       ```
       (`using Percolator.Infrastructure.Windows.DependencyInjection;` under `#if WINDOWS`).
  2. **Missing Session DI Registrations & Constructor Cleanup**:
     * In `Percolator.Desktop/Common/Session/DesktopSessionServiceCollectionExtensions.cs`, register:
       * `services.AddScoped<Percolator.Application.Identities.IPersonaProvisioningService, Percolator.Application.Identities.PersonaProvisioningService>();`
       * `services.AddScoped<Percolator.Application.Delivery.IRelayLinkWorkflow, Percolator.Application.Delivery.RelayLinkWorkflow>();`
       *(Note: `IPreKeyMaintenanceService` is already registered as Singleton in `AddTransportInfrastructure()`, and `IProfileSyncWorkflow` is already registered as Scoped in `AddChatApp()`.)*
     * In `TransportsSidebarViewModel.cs`, make `ILocalIdentityKeyStore identityKeyStore` and `IRelayDirectory relayDirectory` required non-nullable constructor parameters validated with `ArgumentNullException.ThrowIfNull(...)`; update `TransportsSidebarViewModelTests.cs`.
  3. **Screen 2 Launch Pre-Key & Profile Bootstrap (`ExchangeDirectoryService`)**:
     * Inject `IPreKeyMaintenanceService` and `IServiceScopeFactory` into `ExchangeDirectoryService` (`Percolator.Desktop/Common/Services/ExchangeDirectoryService.cs`).
     * In `ExchangeDirectoryService.ProvisionLinkedMailboxesAsync(IEnumerable<PublicIdentityId> personaIds, CancellationToken ct)`:
       1. For each `personaId`, call `await _directory.ProvisionLinkedMailboxesAsync(personaId, ct)`.
       2. Load `var relays = (await _directory.ListAsync(ct)).Where(r => r.LinkedOwnerIdentityIds.Contains(personaId)).ToList();`.
       3. For each `entry` in `relays`, call `await _preKeyMaintenance.EvaluateAsync(new MailboxDrainTarget(personaId, entry.RelayIdentityId, entry.Endpoint), forced: true, ct)` (`Percolator.Application.Delivery.Ports`). **Verified**: `MailboxDrainTarget` is the 3-arg record `(OwnerIdentityId, RelayIdentityId, Endpoint)` — it has no `DeviceId` parameter.
       4. If `relays.Count > 0`, load `var profile = await _profiles.GetByIdAsync(personaId, ct);`; if `profile is not null`, open `using var scope = _scopeFactory.CreateScope();` and call `await scope.ServiceProvider.GetRequiredService<IProfileSyncWorkflow>().PublishOwnProfileAsync(new PublishOwnProfileCommand(personaId, profile.DisplayName, AdvanceRevision: false), ct)` (record any failure into `failures`).
  4. **In-Shell Relay Linking & Cross-Relay Identity Correlation Warning (`HAZ-CROSS-RELAY-IDENTITY-CORRELATION`)**:
     * Inject `IRelayLinkWorkflow`, `IProfileSyncWorkflow`, and `IDialogService` into `AddConnectionDialogViewModel` (remove `IRelayMailboxProvisioner` if no longer directly called).
     * Delete `[ObservableProperty] private bool _seedPreKeysToRelay;` from `AddConnectionDialogViewModel.cs` and remove its CheckBox from `AddConnectionDialog.axaml`.
     * Before linking `activePersonaId` to `relayEndpoint` in `AddConnectionDialogViewModel` (and before enabling an additional relay link in `CreatePersonaDialogViewModel` / `ExchangeManageViewModel` when the persona already has $\ge 1$ other active relay link—inject `IDialogService` there as well):
       * Check `(await _relayDirectory.ListAsync(ct)).Any(e => e.LinkedOwnerIdentityIds.Contains(personaId) && !e.Endpoint.Equals(relayEndpoint))` (or `e.RelayIdentityId != targetRelayId`).
       * If `true`, call:
         ```csharp
         var confirm = await _dialogService.ShowAsync(new DialogRequest(
             "Cross-Relay Identity Correlation",
             "This persona is already linked to another Relay. Linking the same persona across multiple Relays lets peers or operators across those Relays correlate your PublicIdentityId. Link anyway?",
             "Link Anyway",
             "Cancel"), ct);
         if (confirm != DialogResult.Primary) return;
         ```
     * Replace the manual probe/register/link/provision/prekey sequence in `AddConnectionDialogViewModel` with:
       1. `var linkResult = await _relayLinkWorkflow.LinkAndBootstrapRemoteRelayAsync(activePersonaId, DeviceId.Primary, relayEndpoint, initialOneTimePreKeyCount: 20u, cts.Token);` (surface `linkResult.Error.Description` on `ErrorMessage` and return if `IsFailure`).
       2. Resolve `displayName` from `await _personaDirectory.ListAsync(cts.Token)` (`FirstOrDefault(p => p.IdentityId == activePersonaId)?.DisplayName ?? "User"`) and call `await _profileSyncWorkflow.PublishOwnProfileAsync(new PublishOwnProfileCommand(activePersonaId, displayName, AdvanceRevision: false), cts.Token);`.
     * In `TransportsSidebarViewModel.OpenAddConnectionAsync()`, when `result?.Status == OutboundConnectionStatus.RelayAdded`, call `await _relayStateService.LoadRelaysForPersonaAsync(persona.IdentityId)` instead of `_relayStateService.AddRelayAsync(...)`.
  5. **Delete Dead `OutboundPendingRetryWorker` & Dead Port-Range / Persona-Port Code**:
     * Delete files:
       * `Percolator.Desktop/Features/Transports/Services/IOutboundPendingRetryWorker.cs`
       * `Percolator.Desktop/Features/Transports/Services/OutboundPendingRetryWorker.cs`
       * `Percolator.Desktop.Tests/Features/Transports/FakeOutboundPendingRetryWorker.cs`
       * `Percolator.Desktop/Features/Transports/Models/PortRangePrivacyPreset.cs`
     * Remove `OutboundPendingRetryWorker` / `IOutboundPendingRetryWorker` registrations from `DesktopSessionServiceCollectionExtensions.cs` and constructor/usages from `ConversationStateService.cs` (remove the `ConnectionSucceeded` / `ConnectionCancelled` observables if they end up unused after the worker deletion — confirmed removal; keep a local subject only if `CancelOutboundRequest` still requires it). Update `DesktopStage2SessionFactoryTests.cs` and `ConversationStateServiceTests.cs`.
     * Update pending-outbound strings in `ConversationStateService.cs` and `ChatView.axaml` from `"Waiting for peer to come online..."` / `"Waiting for peer to come online. Messages will be queued once connected."` to `"Waiting for peer to accept connection request."`.
     * Simplify `ShareInvitationDialogParams` (`Features/Transports/Models/ShareInvitationDialogParams.cs`) to:
       `public sealed record ShareInvitationDialogParams(PublicIdentityId IdentityId, IdentityKey? IdentityKey, RelayEndpoint? RelayEndpoint, IReadOnlyList<RelayEndpoint> AvailableRelays, IReadOnlyDictionary<RelayEndpoint, IdentityKey> RelaySigningKeys);`
       Remove `SelectedPrivacyPreset`, `CustomRangeMin`, `CustomRangeMax`, `IsDefaultRangePreset`, `IsCustomRangePreset`, `IsSinglePortPreset`, `IsCustomRangeVisible`, `BoundPort`, and the dead `PortRange? portRange` switch from `ShareInvitationDialogViewModel.cs`, and remove the port-range radio/numeric controls from `ShareInvitationDialog.axaml`. Update `TransportsSidebarViewModel.OpenShareInvitationAsync` and `ShareInvitationDialogViewModelTests.cs`.
     * Remove per-persona port probing and port leasing (Self-Hosted Exchanges keep port probing/leasing untouched):
       * `PersonaLaunchDescriptor`: simplify to `public sealed record PersonaLaunchDescriptor(PublicIdentityId IdentityId, string DisplayName);` (check `WindowHandoffCoordinator.cs` so `DisposeLeases` only disposes `ExchangeLaunchDescriptor.Lease`).
       * `ActivePersonaModel`: remove `int BoundPort` (`public sealed record ActivePersonaModel(PublicIdentityId IdentityId, string DisplayName);` — `INetworkEndpointDiscoveryPort` lambda in `DesktopSessionServiceCollectionExtensions.cs` passes `() => (int?)null`).
       * `IdentityGateViewModel` / `IdentityGateView.axaml` / `SelectablePersonaModel`: remove `ProbeCardAsync`, `ApplyPortOverrideAsync`, persona port conflict checks in `CanLaunch()`, and persona port pills/popovers in XAML.
       * `CreatePersonaDialogViewModel` / `CreatePersonaDialog.axaml` / `PersonaEditorInput` / `PersonaEditorResult`: **this dialog is reused for self-hosted Exchange profile editing** — `ExchangeManageViewModel.EditProfileAsync` opens `CreatePersonaDialogViewModel` with `PersonaEditorInput.ForEdit(ExchangeDisplayName, _preferredPort, relayId)` and persists `result.PreferredPort` via `UpdateSelfHostedProfileAsync`. Therefore **keep** `PreferredPort` on the shared input/result types, add `bool ShowPortEditor = false` to `PersonaEditorInput`, expose `bool IsPortEditorVisible` on `CreatePersonaDialogViewModel`, and gate the port `NumberBox` visibility + `[Range]` validation on `IsPortEditorVisible` in `CreatePersonaDialog.axaml`. Persona create/edit passes `ShowPortEditor: false` (no port UI, no persona port leasing); `ExchangeManageViewModel.EditProfileAsync` passes `ShowPortEditor: true` so Exchange port editing keeps working with zero duplicate dialog boilerplate. Change `IPersonaDirectory.CreateAsync` / `PersonaDirectoryService.CreateAsync` to `CreateAsync(PublicIdentityId identityId, string displayName, CancellationToken ct = default)`, passing `PersonaDirectoryService.DefaultPreferredPort = 5100` internally into `IdentityLaunchSettings` (**verified**: `SqliteVaultSettingsStore` range-validates ports 1–65535, so `0` would throw).
  6. **Relays-Only Left Rail & Per-Relay Sectioned Right Sidebar (`shell-flow.md` §§1–2)**:
     * `LeftRailTarget.cs`: replace `DirectMessagesTarget` with `public sealed record NoneTarget : LeftRailTarget { public static readonly NoneTarget Instance = new(); }` and `public static LeftRailTarget None => NoneTarget.Instance;`; keep `RelayTarget(PublicIdentityId RelayIdentityId)`.
     * `IShellNavigationStateService.cs` & `ShellNavigationStateService.cs`: remove `NavigateToDirectMessages()`; add `void ClearLeftRailSelection()` (sets `ActiveLeftRailTarget` to `LeftRailTarget.None`); default initial `ActiveLeftRailTarget` to `LeftRailTarget.None`.
     * `TransportsSidebarViewModel.cs` & `TransportsSidebarView.axaml`: remove `IsDirectMessagesActive`, `SelectDirectMessagesCommand`, and the top `[Direct Messages]` button.
     * `IRelayStateService.cs` & `RelayStateService.cs`:
       * Inject `IShellNavigationStateService` into `RelayStateService`. At the end of `LoadRelaysForPersonaAsync`, if `_relaysList.Count == 0`, call `_navigationService.ClearLeftRailSelection()`; otherwise if `_navigationService.ActiveLeftRailTarget.CurrentValue` is not `LeftRailTarget.RelayTarget rt` matching an item in `_relaysList`, call `_navigationService.NavigateToRelay(_relaysList[0].RelayIdentityId)`.
       * Add `void SetRelayUnreadCounts(IReadOnlyDictionary<PublicIdentityId, int> unreadByRelay)` on `IRelayStateService` (updates each `RelayChannelModel.UnreadCount` and `TotalRelayUnreadCount`). Inject `IRelayStateService` into `ConversationStateService` (never the reverse, avoiding circular DI) and call `_relayStateService.SetRelayUnreadCounts(...)` whenever `_conversationsList` reloads or updates unread counts.
     * `ConversationSummaryModel.cs` & `ConversationStateService.cs`:
       * Add `ConversationChannelKind Kind` (`Percolator.Apps.Chat.Features.Messaging`) to `ConversationSummaryModel`; drop `ConversationRouteType.DirectP2P` (use `ConversationRouteType.Relayed` for all channels).
       * In `StagePendingOutbound(OutboundPendingConnectionModel model)`, include `PublicIdentityId RelayIdentityId` on `OutboundPendingConnectionModel` (derived via `RelayRegistration.DeriveRelayIdentityId(payload.RelaySigningPublicKey)` in `AddConnectionDialogViewModel`) and set `Kind = ConversationChannelKind.Direct, RelayId = model.RelayIdentityId`.
     * `ChatsSidebarViewModel.cs` & `ChatsSidebarView.axaml`:
       * Expose two synchronized views: `INotifyCollectionChangedSynchronizedViewList<ConversationSummaryModel> DirectConversations { get; }` (`Kind == ConversationChannelKind.Direct && RelayId == selectedRelayId`) and `GroupConversations { get; }` (`Kind == ConversationChannelKind.Group && RelayId == selectedRelayId`).
       * Add `[ObservableProperty] private bool _hasSelectedRelay;`, `[ObservableProperty] private bool _isDirectSectionExpanded = true;`, `[ObservableProperty] private bool _isGroupsSectionExpanded = true;`, `[RelayCommand] private Task OpenConnectOnRelayAsync()` (opens `AddConnectionDialogViewModel` via `IWindowManager`), and `[RelayCommand] private Task OpenCreateGroupOnRelayAsync()` (opens `GroupCreationDialogViewModel` via `IWindowManager`).
       * Update `ChatsSidebarView.axaml` to render the pinned collapsible `DIRECT MESSAGES` header (`+` button) and list above the collapsible `GROUPS` header (`+` button) and list, plus zero-relay and empty-relay onboarding states.
     * `ChatViewModel.cs`: change initial `_expiringTimerLabel` from `"Off"` to `"4 weeks"`.
* **Verification**:
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj`

---

### [DESK-09] Own Profile Persistence/Editing, Multi-Persona Switcher & Peer Avatar Display
* **Goal**: Persist local persona `StatusBio` and custom PNG `AvatarPng` in the vault, support editing own profile (pre-launch and in-shell) with relay broadcast, render custom PNG avatars with identicon fallback across all shell views, gate untrusted external avatar endpoints behind explicit consent, and wire the multi-persona switcher flyout.
* **Exact Changes**:
  1. **Persist Local Persona `StatusBio` & `AvatarPng` on `IdentityProfile`**:
     * In `Percolator.Domain/Identities/Model/IdentityProfile.cs`:
       * Add `public const int MaxStatusBioLength = 512;` and `public const int MaxAvatarPngBytes = 512 * 1024;`.
       * Add `public string? StatusBio { get; private set; }` and `public byte[]? AvatarPng { get; private set; }`.
       * Add `public DomainResult UpdateProfileDetails(string displayName, string? statusBio, byte[]? avatarPng)`: validates non-whitespace `displayName` ($\le 64$ chars), `statusBio?.Length <= 512`, and if `avatarPng is not null`, checks `avatarPng.Length is > 8 and <= MaxAvatarPngBytes` and 8-byte PNG header `89 50 4E 47 0D 0A 1A 0A` (cloning the array); updates `DisplayName`, `StatusBio`, and `AvatarPng`.
       * Update `IdentityProfile.Rehydrate(...)` with optional trailing parameters `string? statusBio = null, byte[]? avatarPng = null`.
     * In `Percolator.Infrastructure/Persistence/Entities/` (`IdentityProfileEntity`) and `PercolatorDbContext.OnModelCreating`:
       * Add `public string? StatusBio { get; set; }` (`HasMaxLength(512)`) and `public byte[]? AvatarPng { get; set; }` (`HasColumnType("BLOB")` with `byteArrayComparer`).
       * Map both fields in `SqliteIdentityProfileRepository.cs` (`SaveAsync`, `GetByIdAsync`, `GetAllAsync`).
  2. **Events & Unlinked-Safe `ProfileSyncWorkflow.PublishOwnProfileAsync`**:
     * Create `Percolator.Application/Profiles/Events/LocalPersonaProfileUpdatedEvent.cs`:
       `public sealed record LocalPersonaProfileUpdatedEvent(PublicIdentityId PersonaId, string DisplayName, string? StatusBio, uint Revision, DateTimeOffset OccurredOnUtc) : IApplicationEvent { public Guid EventId { get; } = Guid.NewGuid(); }`
     * Create `Percolator.Application/Profiles/Events/PeerProfileUpdatedApplicationEvent.cs`:
       `public sealed record PeerProfileUpdatedApplicationEvent(PublicIdentityId OwnerIdentityId, PublicIdentityId PeerId, uint Revision, DateTimeOffset OccurredOnUtc) : IApplicationEvent { public Guid EventId { get; } = Guid.NewGuid(); }`
     * Inject `IEventPublisher` into `ProfileSyncWorkflow` (`Percolator.Apps.Chat/Features/Profiles/ProfileSyncWorkflow.cs`, updating `ProfileSyncWorkflowTests`):
       * Resolve `effectiveBio = command.UpdateStatusBio ? command.StatusBio : profile.StatusBio` and `effectiveAvatar = command.UpdateAvatar ? command.AvatarPngBytes : profile.AvatarPng`.
       * Validate and apply `var updateRes = profile.UpdateProfileDetails(trimmedName, effectiveBio, effectiveAvatar);` (fail early if invalid).
       * When `linkedRelays.Length == 0`: save `profile` via `_identityProfileRepo.SaveAsync(profile, ct)` (advancing revision if `command.AdvanceRevision`), publish `LocalPersonaProfileUpdatedEvent`, and return `DomainResult<uint>.Success(profile.ProfileRevision)` (do **not** fail with `NO_LINKED_RELAY`).
       * When `linkedRelays.Length > 0`: upload avatar blob & encrypted `ProfileMetadata` to each linked relay using `effectiveBio` and `effectiveAvatar` (**when `effectiveAvatarRef is not null`, set `effectiveAvatarBytes = null` in `ProfileMetadata` so the encrypted profile slot does not duplicate up to $512\text{ KiB}$ of raw PNG bytes alongside the blob pointer**, while keeping `AvatarPng` persisted locally on `IdentityProfile`), advance revision if `command.AdvanceRevision`, save `profile`, publish `LocalPersonaProfileUpdatedEvent`, and call `BroadcastProfileToActiveContactsAsync`.
     * In `Percolator.Apps.Chat/Ingress/ChatPayloadHandler.cs`, after `_peerProfileRepo.SaveAsync(record, ct)` succeeds (and after any trusted avatar blob download completes), publish `PeerProfileUpdatedApplicationEvent(context.RecipientIdentityId, context.SenderIdentityId, record.Revision, _timeProvider.UtcNow)`.
  3. **Register `IPeerProfileQueryService`, Avatar Cache, Converter & `PeerAvatar` Image Rendering**:
     * In `DesktopSessionServiceCollectionExtensions.cs`:
       * Register `services.AddScoped<IPeerProfileQueryService, Percolator.Application.Profiles.PeerProfileQueryService>();` — **Scoped, not Singleton**: `PeerProfileQueryService` ctor-injects `IBlobStorageService`, which is registered Scoped by `AddBlobStorageInfrastructure()` (do **not** change it). A Singleton registration fails `ValidateScopes`/`ValidateOnBuild`. Singleton consumers (`PersonaAvatarCache`, `ConversationStateService`, `InboundRequestStateService` (DESK-10), `DesktopInspectorActionService` (DESK-12)) inject `IServiceScopeFactory` and resolve `IPeerProfileQueryService` inside `using var scope = _scopeFactory.CreateScope();` — matching how `Percolator.Simulator` resolves it.
       * Register `services.AddSingleton<IPersonaAvatarCache, PersonaAvatarCache>();`
     * Create `Percolator.Desktop/Common/Converters/PngBytesToBitmapConverter.cs` (`IValueConverter`):
       * `public static readonly PngBytesToBitmapConverter Instance = new();`
       * Uses `private static readonly ConditionalWeakTable<byte[], Bitmap> Cache = new();` to decode `byte[]` into `Avalonia.Media.Imaging.Bitmap` via `new MemoryStream(bytes, writable: false)` once per array reference; returns `null` if input is not `byte[] { Length: > 0 }` or throws on corrupt bytes.
     * Create `Percolator.Desktop/Common/Services/IPersonaAvatarCache.cs` & `PersonaAvatarCache.cs` (Singleton, UI-agnostic `byte[]` cache per `[UISS-002]`):
       * Injects `IServiceScopeFactory` (resolving the Scoped `IPeerProfileQueryService` per call — see registration note) and `IEventSubscriber`. (`IIdenticonGenerator` is **not** injected — identicon rendering stays in `PeerAvatar`; see return contract below.)
       * `Task<byte[]?> GetPeerAvatarAsync(PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct = default)`: checks `ConcurrentDictionary<(PublicIdentityId Owner, PublicIdentityId Peer), (uint Revision, byte[] Png)>`; calls `_profileQuery.GetProfileAsync(ownerId, peerId, ct)` for current `Revision`; on cache miss calls `_profileQuery.GetAvatarAsync(ownerId, peerId, ct)`; **caches in dictionary ONLY when `GetAvatarAsync` returns non-null PNG bytes** (never negative-caches `null`); returns `null` when the peer has no custom PNG — `null` means *"fall back to the existing `PeerAvatar` / `IdenticonModel` rendering"* (do **not** build a grid→PNG rasterizer; `IIdenticonGenerator.Generate` returns `IdenticonModel`, not bytes). Invalidates `(evt.OwnerIdentityId, evt.PeerId)` on `PeerProfileUpdatedApplicationEvent`.
     * Extend `PeerAvatar` (`Percolator.Desktop/Common/Controls/PeerAvatar.axaml` & `.cs`):
       * Add `public static readonly StyledProperty<byte[]?> AvatarBytesProperty = AvaloniaProperty.Register<PeerAvatar, byte[]?>(nameof(AvatarBytes));` and `public byte[]? AvatarBytes { get; set; }`.
       * In `PeerAvatar.axaml`, overlay a circular `<Border CornerRadius="999" ClipToBounds="True" IsVisible="{Binding AvatarBytes, RelativeSource={RelativeSource AncestorType=controls:PeerAvatar}, Converter={x:Static ObjectConverters.IsNotNull}}">` containing `<Image Source="{Binding AvatarBytes, RelativeSource={RelativeSource AncestorType=controls:PeerAvatar}, Converter={x:Static converters:PngBytesToBitmapConverter.Instance}}" Stretch="UniformToFill" />` over the initials circle.
     * Populate `byte[]? AvatarBytes` (and peer `DisplayName` from `IPeerProfileQueryService.GetProfilesAsync` when available) on `ConversationSummaryModel` (`ConversationStateService`), `ChatMessageModel` / `ChatMessageViewModel` (`ChatViewModel`), `InboundPendingRequestModel` (`InboundRequestStateService`), `SelectablePersonaModel` (`IdentityGateViewModel`), and `ActivePersonaModel` (`CurrentPersonaService`; a null `AvatarBytes` — e.g. when `IdentityProfile.AvatarPng` is null — keeps the existing `PeerAvatar`/`IdenticonModel` rendering).
  4. **Untrusted External Avatar Consent (`HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK`)**:
     * Add `Task<(bool RequiresConsent, string? UntrustedEndpointUri)> CheckUntrustedAvatarStatusAsync(PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct = default)` on `IPeerProfileQueryService` (`PeerProfileQueryService`) and `ValueTask<DomainResult> FetchConsentedUntrustedAvatarAsync(PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct = default)` on `IProfileSyncWorkflow` (`ProfileSyncWorkflow`, downloading via `IBlobStorageService.DownloadBlobAsync` and publishing `PeerProfileUpdatedApplicationEvent`).
     * When opening a 1:1 chat in `ChatViewModel` where `CheckUntrustedAvatarStatusAsync` returns `(true, endpointUri)` (and not already declined in volatile session memory for `(ownerId, peerId, endpointUri)`), prompt once via `IDialogService.ShowAsync(new DialogRequest("External Relay Avatar", $"Download {ConversationTitle}'s profile picture from unlinked Relay '{endpointUri}'? Connecting discloses your IP address to that Relay.", "Download", "Skip"), ct)`. On `DialogResult.Primary`, invoke scoped `IProfileSyncWorkflow.FetchConsentedUntrustedAvatarAsync`.
  5. **Own Profile Editing (Screen 2 & In-Shell Profile Editor) + Active Identity Switcher Flyout**:
     * Extend `PersonaDirectoryEntry`, `PersonaEditorInput`, `PersonaEditorResult`, and `CreatePersonaDialogViewModel` / `CreatePersonaDialog.axaml` with `string? StatusBio` (`MaxLength(512)`), `byte[]? CustomAvatarPng` (`BrowseAvatarCommand` via `IFilePickerService.PickFilesAsync("Select Avatar Image")`, downscaling to max `256x256` PNG via `Bitmap.CreateScaledBitmap` + `Bitmap.Save(MemoryStream)` ensuring $\le 512\text{ KiB}$, and `ResetAvatarCommand` reverting to identicon). Show these persona bio/avatar fields only when `!IsPortEditorVisible` — the shared Exchange edit path (`ShowPortEditor: true`, DESK-08) hides them since Exchanges have no bio/avatar. Update `IPersonaDirectory.CreateAsync` to `CreateAsync(PublicIdentityId identityId, string displayName, string? statusBio, byte[]? avatarPng, CancellationToken ct = default)` and add `UpdateProfileAsync(PublicIdentityId identityId, string displayName, string? statusBio, byte[]? avatarPng, CancellationToken ct = default)` (delegating to scoped `IProfileSyncWorkflow.PublishOwnProfileAsync`). **Remove `IPersonaDirectory.RenameAsync`** — its only caller is `IdentityGateViewModel`'s persona-edit path, which switches to `UpdateProfileAsync`.
     * Create `Features/Shell/ViewModels/PersonaProfileDrawerViewModel.cs` and `Features/Shell/Views/PersonaProfileDrawerWindow.axaml` (`.cs`) opened by `TransportsSidebarViewModel.OpenPersonaProfileCommand` (bound to clicking the active persona avatar in `TransportsSidebarView.axaml`):
       * Edits `DisplayName`, `StatusBio`, and `CustomAvatarPng` (`BrowseAvatarCommand`, `ResetAvatarCommand`, `SaveProfileCommand` calling `IPersonaDirectory.UpdateProfileAsync`), and exposes `ShareMyInvitationCommand` (invoking `ShareInvitationDialogViewModel`).
     * Subscribe `CurrentPersonaService` to `LocalPersonaProfileUpdatedEvent` and `ConversationStateService` unread changes to keep `ActivePersonaModel` (`IdentityId, DisplayName, StatusBio, AvatarBytes, UnreadCount`) reactive for every launched persona.
     * In `TransportsSidebarViewModel` & `TransportsSidebarView.axaml`: expose `IReadOnlyList<ActivePersonaModel> ActivePersonas`, `bool HasMultipleActivePersonas`, `int OtherPersonasUnreadCount`, and `[RelayCommand] private void SwitchPersona(PublicIdentityId personaId)` (calls `_navigationService.SelectConversation(null)` then `_currentPersonaService.SelectPersonaById(personaId)` per the strict No-Quick-Jump rule) inside a `Button.Flyout` anchored on the persona switcher badge above/beside the footer avatar.
* **Verification**:
  * `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --filter "FullyQualifiedName~ProfileSync"`
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj`

---

### [DESK-10] Multi-Persona Group V2 Invitations & Full 1:1 / Group Request Lifecycle Parity
* **Goal**: Isolate `PendingGroupInvitation` rows per recipient persona in the unified vault, surface both 1:1 contact requests and Group V2 invitations in the silent `[Pending Requests]` panel, support Accept / Reject / Decline / Block, and ensure immediate reactive convergence for 1:1 and Group V2 messaging.
* **Exact Changes**:
  1. **Scope `PendingGroupInvitation` & `ChatGroupInvitationEntity` by `RecipientIdentityId`**:
     * Add `public PublicIdentityId RecipientIdentityId { get; }` as the first constructor parameter/property on:
       * `PendingGroupInvitation` (`Percolator.Apps.Chat/Features/GroupInvitations/PendingGroupInvitation.cs`)
       * `GroupInvitationSummaryReadModel` (`GroupInvitationSummaryReadModel.cs`, also add `string? RelayEndpoint`)
       * `GroupInvitationReceivedApplicationEvent` (`GroupInvitationEvents.cs`)
     * In `ChatEntities.cs` (`Percolator.Infrastructure/Persistence/Entities/ChatEntities.cs`):
       * Add `public Guid RecipientIdentityId { get; set; }` to `ChatGroupInvitationEntity` and `ChatGroupInvitationMemberEntity`.
       * In `PercolatorDbContext.OnModelCreating`: change `ChatGroupInvitationEntity` key to `entity.HasKey(e => new { e.RecipientIdentityId, e.Id });` and `ChatGroupInvitationMemberEntity` key to `entity.HasKey(e => new { e.RecipientIdentityId, e.InvitationId, e.Ordinal });` with composite FK `(e.RecipientIdentityId, e.InvitationId)` referencing `ChatGroupInvitationEntity` (`OnDelete(DeleteBehavior.Cascade)`).
     * Update `IGroupInvitationRepository`:
       * `Task<PendingGroupInvitation?> GetByIdAsync(PublicIdentityId recipientId, InvitationId invitationId, CancellationToken ct = default);`
       * `Task<IReadOnlyList<PendingGroupInvitation>> GetAllPendingAsync(PublicIdentityId? recipientId = null, CancellationToken ct = default);`
       Update `SqlGroupInvitationRepository.cs`, `InMemoryGroupInvitationRepository.cs`, and `SqlGroupInvitationRepositoryTests.cs`.
     * Update `IGroupInvitationQueryService.GetPendingInvitationsAsync(PublicIdentityId recipientId, CancellationToken ct = default)` and `SqlGroupInvitationQueryService.cs` (`Where(i => i.RecipientIdentityId == recipientId.Value && i.Status == (int)GroupInvitationStatus.Pending)`).
     * Update callers:
       * `ChatPayloadHandler.cs` (~line 975): pass `context.RecipientIdentityId` into `PendingGroupInvitation` and `GroupInvitationReceivedApplicationEvent`, and lookup via `_invitationRepo.GetByIdAsync(context.RecipientIdentityId, dto.InvitationId, ct)`.
       * `GroupInvitationService.ReceiveInvitationAsync(PublicIdentityId recipientId, GroupInvitationDto dto, PublicIdentityId inviterId, CancellationToken ct = default)` (and its tests).
       * `GroupLifecycleService.AcceptGroupInvitationAsync` (`_invitationRepo.GetByIdAsync(command.AccepterId, command.InvitationId, ct)`) and `DeclineGroupInvitationAsync` (`_invitationRepo.GetByIdAsync(command.DeclinerId, command.InvitationId, ct)`).
       * Simulator's `PersonaNodeFacade.GetPendingGroupInvitesAsync`: pass `PublicIdentityId` to `GetPendingInvitationsAsync(PublicIdentityId, ct)`.
  2. **Extend `InboundRequestStateService` & `PendingRequestsPanelView` for 1:1 + Group V2**:
     * Create `Percolator.Desktop/Features/Transports/Models/PendingGroupInviteModel.cs`:
       `public sealed record PendingGroupInviteModel(InvitationId InvitationId, ChannelId TargetGroupChannelId, string GroupName, PublicIdentityId InviterId, string InviterDisplayName, byte[]? InviterAvatarBytes, string? RelayEndpoint, PublicIdentityId? RelayIdentityId, DateTimeOffset ExpiresAtUtc);`
     * Extend `InboundPendingRequestModel` with `byte[]? AvatarBytes = null`.
     * Extend `IInboundRequestStateService` & `InboundRequestStateService`:
       * Inject `IGroupInvitationQueryService`, `IPersonaAvatarCache`, `IPeerProfileQueryService`, `IRelayDirectory`, and `IServiceScopeFactory`. *(Note: `IGroupInvitationQueryService` is already registered as Singleton by `AddChatInfrastructure()`.)*
       * Add `ISynchronizedView<PendingGroupInviteModel, PendingGroupInviteModel> GroupInvites { get; }`.
       * Update `PendingCount` to emit `_requestsList.Count + _groupInvitesList.Count`.
       * Subscribe to `GroupInvitationReceivedApplicationEvent` (trigger reload when `evt.RecipientIdentityId == activePersona`) and `GroupRosterSynchronizedApplicationEvent` (trigger reload when `evt.LocalOwnerId == activePersona` — the event's member field is `LocalOwnerId`).
       * Add `Task<DomainResult<ChannelId>> AcceptGroupInviteAsync(PublicIdentityId personaId, InvitationId invitationId, CancellationToken ct = default)` and `Task<DomainResult> DeclineGroupInviteAsync(PublicIdentityId personaId, InvitationId invitationId, CancellationToken ct = default)`: open `using var scope = _scopeFactory.CreateScope();` and invoke `scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>().AcceptGroupInvitationAsync(new AcceptGroupInvitationCommand(invitationId, personaId), ct)` (or `DeclineGroupInvitationCommand`), removing the item from `_groupInvitesList` on success.
     * Update `PendingRequestsPanelViewModel` & `PendingRequestsPanelView.axaml`:
       * Inject `IRelayDirectory`, `IRelayLinkWorkflow` (dialog-scoped), `IDialogService`, and `IShellNavigationStateService`.
       * Bind two sections: **Direct Contact Requests** (`Requests`: Accept, Reject, Block) and **Group Invitations** (`GroupInvites`: Accept, Decline).
       * In `AcceptGroupInviteCommand(PendingGroupInviteModel invite)`: if `invite.RelayEndpoint` is non-empty and not yet linked by `_activePersonaId` in `IRelayDirectory`, prompt via `IDialogService.ShowAsync` (*"Link Group Relay"*, *"This group is hosted on Relay '{invite.RelayEndpoint}', which this persona has not linked yet. Link to this Relay and join '{invite.GroupName}'?"*, *"Link & Join"*, *"Cancel"*); on `DialogResult.Primary`, run `_relayLinkWorkflow.LinkAndBootstrapRemoteRelayAsync(...)` first. On successful group or 1:1 accept, navigate `IShellNavigationStateService` to the channel's `RelayIdentityId` and `ChannelId`.
  3. **Group Creation & Reactive `ConversationStateService` Convergence**:
     * Update `GroupCreationDialogParameter` (`GroupCreationModels.cs`) to `public sealed record GroupCreationDialogParameter(PublicIdentityId ActivePersonaId, PublicIdentityId? SelectedRelayIdentityId = null)` and pass it via `IDialogContext` from `ChatsSidebarViewModel.OpenCreateGroupOnRelayCommand`; `GroupCreationDialogViewModel` resolves `SelectedRelayIdentityId → RelayEndpoint` from its loaded relay list, pre-selects that Relay, and lists active 1:1 contacts on that Relay; invoke `IGroupLifecycleService.CreateGroupAsync(new CreateGroupCommand(creatorId, Title, relayEndpoint, selectedInviteeIds), ct)` and return the created `ChannelId`.
     * In `ConversationStateService.cs`: subscribe to `ContactRequestApprovedEvent`, `ContactOutboundAcceptedEvent`, `GroupRosterSynchronizedApplicationEvent`, `GroupMemberRemovedApplicationEvent`, `ChannelPayloadAppendedEvent`, and `PeerProfileUpdatedApplicationEvent` to call `TriggerReload(activePersonaId)` so newly accepted/created 1:1s and groups, membership changes, message snippets, and unread badges update immediately.
* **Verification**:
  * `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj`
  * `dotnet test source/Percolator.Infrastructure.Tests/Percolator.Infrastructure.Tests.csproj --filter "FullyQualifiedName~GroupInvitation"`
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj --filter "FullyQualifiedName~InboundRequest|FullyQualifiedName~PendingRequests|FullyQualifiedName~GroupCreation|FullyQualifiedName~ConversationState"`

---

### [DESK-11] Entity Deletion & Teardown Workflows (Delete Persona, Delete Peer, Remove/Delete Relay)
* **Goal**: Implement atomic, leak-free deletion workflows for local personas, known remote peers (delete vs. block + clear chat history), and remote or self-hosted Exchanges.
* **Exact Changes**:
  1. **Application Ports & Events**:
     * Create `Percolator.Application/Identities/IPersonaDeletionWorkflow.cs`:
       ```csharp
       public interface IPersonaDeletionWorkflow
       {
           Task<DomainResult> DeletePersonaAsync(PublicIdentityId personaId, bool deleteRemoteRelayAccounts = true, CancellationToken ct = default);
       }
       ```
     * Create `Percolator.Application/Connections/IPeerDeletionWorkflow.cs`:
       ```csharp
       public interface IPeerDeletionWorkflow
       {
           Task<DomainResult> DeletePeerAsync(PublicIdentityId ownerId, PublicIdentityId remotePeerId, CancellationToken ct = default);
           Task<DomainResult> BlockPeerAsync(PublicIdentityId ownerId, PublicIdentityId remotePeerId, CancellationToken ct = default);
           Task<DomainResult> ClearChannelHistoryAsync(PublicIdentityId ownerId, ChannelId channelId, CancellationToken ct = default);
       }
       ```
     * Create `Percolator.Application/Delivery/IRelayDeletionWorkflow.cs`:
       ```csharp
       public interface IRelayDeletionWorkflow
       {
           Task<DomainResult> UnlinkPersonaFromRelayAsync(PublicIdentityId personaId, PublicIdentityId relayIdentityId, bool purgeOrDeleteMailbox, CancellationToken ct = default);
           Task<DomainResult> DeleteExchangeRegistrationAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default);
       }
       ```
     * Create events in `Percolator.Application/Connections/Events/`:
       * `PeerContactDeletedEvent(PublicIdentityId OwnerIdentityId, PublicIdentityId RemotePeerId, IReadOnlyList<ChannelId> DeletedChannelIds, DateTimeOffset OccurredOnUtc) : IApplicationEvent`
       * `ChannelHistoryClearedEvent(PublicIdentityId OwnerIdentityId, ChannelId ChannelId, DateTimeOffset OccurredOnUtc) : IApplicationEvent`
       * `PersonaRelayUnlinkedEvent(PublicIdentityId OwnerIdentityId, PublicIdentityId RelayIdentityId, IReadOnlyList<ChannelId> RemovedChannelIds, DateTimeOffset OccurredOnUtc) : IApplicationEvent`
  2. **Infrastructure Realizations (`Percolator.Infrastructure/Persistence/Workflows/`, registered as Singletons in `AddVaultPersistenceInfrastructure()`)**:
     * **`SqlitePersonaDeletionWorkflow`** (injects `IDbContextFactory<PercolatorDbContext>`, `IRelayDirectory`, `IRelayMailboxCapabilityStore`, `IRelayAccountManagementClient`, `IActiveIdentitySet`, `ILocalChunkStore`, `ILogger<SqlitePersonaDeletionWorkflow>`):
       1. Call `await _activeIdentitySet.RemoveAsync(personaId, ct)`.
       2. For each `entry` in `(await _relayDirectory.ListAsync(ct)).Where(e => e.LinkedOwnerIdentityIds.Contains(personaId))`:
          * Fetch tokens via `_relayDirectory.GetMailboxTokensAsync(personaId, DeviceId.Primary, entry.RelayIdentityId, ct)`.
          * If `entry.IsLocalRelayHost`: `await _capabilityStore.PurgeMailboxAsync(new RelayDeviceAccountId(personaId, DeviceId.Primary), ct)`.
          * Else if `deleteRemoteRelayAccounts && tokens.IsSuccess`: best-effort `await _accountClient.DeleteAccountAsync(entry.Endpoint, new RelayDeviceAccountId(personaId, DeviceId.Primary), tokens.Value!.DrainToken, ct)` inside `try/catch` (log warning on network error; never block local shred).
          * `await _relayDirectory.UnlinkIdentityAsync(entry.RelayIdentityId, personaId, DeviceId.Primary, ct)`.
       3. Open `await using var db = await _dbFactory.CreateDbContextAsync(ct)` and `await using var tx = await db.Database.BeginTransactionAsync(ct)` (`guid = personaId.Value`, `bytes16 = personaId.ToByteArray()`):
          * Find `directChannelIds = await db.ChatChannels.Where(c => c.Type == 0 && c.OwnerIdentityId == guid).Select(c => c.Id).ToListAsync(ct)`.
          * Find `memberGroupIds = await db.ChatChannelMembers.Where(m => m.MemberIdentityId == guid).Select(m => m.ChannelId).ToListAsync(ct)`. Remove those `ChatChannelMembers` rows; any group in `memberGroupIds` whose remaining `ChatChannelMembers` rows (after removal) join against zero `IdentityProfiles` with `Role == (int)IdentityRole.UserPersona` is added to `orphanGroupIds` — i.e., a group is orphaned once no remaining member maps to a local persona profile. Let `allDeletedChannelIds = directChannelIds.Concat(orphanGroupIds).ToList()`.
          * Delete `ChatMessages` where `allDeletedChannelIds.Contains(m.ChannelId)` (cascades to `ChatMessageMentions`, `ChatReactions`, `ChatAttachments`; note `ChatMessageEntity` has **no** FK to `ChatChannelEntity`, so explicit deletion is mandatory).
          * Delete `ChatChannels` where `allDeletedChannelIds.Contains(c.Id)` (cascades to `ChatChannelMembers`, `ChatChannelPayloads`).
          * For `orphanGroupIds`: delete `VaultGroupCredentials`, `VaultSenderKeyRecords`, `VaultSenderKeyDistributions`, and `ChatUnknownGroupMessages` matching `ChannelId`.
          * Delete `ChatGroupInvitations` (`RecipientIdentityId == guid`, cascades to `ChatGroupInvitationMembers`).
          * Delete `PeerIntroductionConsents` (`LocalIdentityId == bytes16`).
          * Delete `VaultRatchetSessions` (`OwnerIdentityId == guid`), `VaultPendingHandshakes` (`RecipientIdentityId == guid`), `VaultAuthCredentials` (`OwnerIdentityId == guid`), `OpsOutboxJobs` (`OwnerIdentityId == guid`), `OpsPendingIngressEnvelopes` (`OwnerIdentityId == guid`).
          * Delete `PeerContacts` (`OwnerIdentityId == guid`, cascades to `PeerContactDevices`), `PeerIdentityKeyPins` (`OwnerIdentityId == guid`), `PeerProfiles` (`OwnerIdentityId == guid`), `PeerProfileSnapshots` (`OwnerIdentityId == guid`), `PeerMailboxRouting` (`OwnerIdentityId == guid`), `PeerDeviceRegistrations` (`OwnerIdentityId == guid`).
          * Delete `FilterPolicies` (`OwnerId == bytes16`, cascades to blocked peers/relays) and `TransferSessionTransportContexts` (`LocalIdentityId == bytes16`, cascades to direct candidates) + matching `TransferSessions` / `TransferSessionCertificates`.
          * Delete `VaultIdentityKeys` (`Id == guid`, cascades to `VaultSignedPreKeys`, `VaultOneTimePreKeys`, `VaultPqSignedPreKeys`, `VaultPqOneTimePreKeys`, `VaultUsedPreKeyBaseKeys`), `IdentityProfiles` (`Id == guid`, cascades to `LocalDevices`), and `IdentitySettings` (`IdentityId == guid`).
          * `await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);`.
     * **`SqlitePeerDeletionWorkflow`** (injects `IDbContextFactory<PercolatorDbContext>`, `IEventPublisher`, `IDateTimeProvider`):
       * `ClearChannelHistoryAsync(ownerId, channelId, ct)`: verifies `ownerId` owns the direct channel or is a member of the group channel; deletes `ChatMessages` and `ChatChannelPayloads` where `ChannelId == channelId.Value`; publishes `ChannelHistoryClearedEvent`.
       * `DeletePeerAsync(ownerId, remotePeerId, ct)`: inside a DB transaction (`ownerGuid = ownerId.Value`, `peerGuid = remotePeerId.Value`), collects `channelIds` from `ChatChannels` where `Type == 0 && OwnerIdentityId == ownerGuid && RemotePeerId == peerGuid`; deletes `ChatMessages` for `channelIds`, `ChatChannels` for `channelIds`, `VaultRatchetSessions` (`OwnerIdentityId == ownerGuid && RemotePeerId == peerGuid`), `VaultPendingHandshakes` (`RecipientIdentityId == ownerGuid && SenderIdentityId == peerGuid`), `OpsOutboxJobs` (`OwnerIdentityId == ownerGuid` targeting `remotePeerId`), `PeerMailboxRouting` (`OwnerIdentityId == ownerGuid && PeerId == peerGuid`), `PeerDeviceRegistrations` (`OwnerIdentityId == ownerGuid && PeerIdentityId == peerGuid`), `PeerProfiles` & `PeerProfileSnapshots` (`OwnerIdentityId == ownerGuid && PeerId == peerGuid`), `PeerIntroductionConsents` (`LocalIdentityId == ownerBytes && RemotePeerId == peerBytes`), and `PeerContacts` (`OwnerIdentityId == ownerGuid && RemotePeerId == peerGuid`). **Retain `PeerIdentityKeyPins`** (matching Signal's `IdentityTable`: identity pins persist for the lifetime of the local persona so deleted-and-re-added contacts or shared Group V2 co-members cannot silently swap keys). Commits and publishes `PeerContactDeletedEvent`.
       * `BlockPeerAsync(ownerId, remotePeerId, ct)`: upserts `PeerContactEntity` for `(ownerGuid, peerGuid)` with `State = (int)ContactState.Rejected`, `TrustLevel = (int)PeerTrustLevel.Blocked` (preserving `PeerIdentityKeyPins` per `SYS-BLOCK-WIRE-INDISTINGUISHABILITY`), deletes active 1:1 `ChatMessages`, `ChatChannels`, `VaultRatchetSessions`, `VaultPendingHandshakes`, and `OpsOutboxJobs` with `remotePeerId`, commits, and publishes `PeerContactDeletedEvent`.
     * **`SqliteRelayDeletionWorkflow`** (injects `IDbContextFactory<PercolatorDbContext>`, `IRelayDirectory`, `IRelayMailboxCapabilityStore`, `IRelayAccountManagementClient`, `IEventPublisher`, `IDateTimeProvider`):
       * `UnlinkPersonaFromRelayAsync(personaId, relayIdentityId, purgeOrDeleteMailbox, ct)`: reads relay entry & mailbox tokens; if `purgeOrDeleteMailbox`, calls `PurgeMailboxAsync` (when `IsLocalRelayHost`) or best-effort `DeleteAccountAsync` (when remote); calls `_relayDirectory.UnlinkIdentityAsync(relayIdentityId, personaId, DeviceId.Primary, ct)`; deletes `OpsOutboxJobs` (matching `OwnerIdentityId` & relay endpoint), `VaultAuthCredentials` (`RelayIdentityId == relayGuid && OwnerIdentityId == personaGuid`), `VaultRatchetSessions` (`OwnerIdentityId == personaGuid && RelayIdentityId == relayGuid`), `PeerMailboxRouting` & `PeerDeviceRegistrations` (`OwnerIdentityId == personaGuid && RelayIdentityId == relayGuid`), and `ChatMessages`/`ChatChannels` (`OwnerIdentityId == personaGuid && RelayIdentityId == relayGuid`, plus removing `personaGuid` from `ChatChannelMembers` on groups with `RelayIdentityId == relayGuid`). If `!entry.IsLocalRelayHost` and zero bindings remain on the relay, also calls `DeleteExchangeRegistrationAsync(relayIdentityId, ct)`. Publishes `PersonaRelayUnlinkedEvent`.
       * `DeleteExchangeRegistrationAsync(relayIdentityId, ct)`: purges `RelayMailboxBindings`, `RelayRegistrations` (`RelayIdentityId == relayGuid`), `RelayServerSecretParams`, `RelayLedgerEpochs`, `PendingMailboxRegistrations`, `LocalRelayAssociations`, `IdentityProfiles` (`Id == relayGuid && Role == (int)IdentityRole.RelayHost`), `VaultIdentityKeys` (`Id == relayGuid`), and `IdentitySettings` (`IdentityId == relayGuid`).
  3. **Desktop UI Wiring**:
     * Update `PersonaDirectoryService.ShredAndDeleteAsync` to delegate to `IPersonaDeletionWorkflow.DeletePersonaAsync(identityId, deleteRemoteRelayAccounts: true, ct)`.
     * Subscribe `SessionScopeFactory`, `ChatDraftStateService`, `ConversationStateService`, and `ShellNavigationStateService` to `PeerContactDeletedEvent`, `ChannelHistoryClearedEvent`, and `PersonaRelayUnlinkedEvent` (evicting cached `ChatViewModel` scopes, clearing drafts, reloading `ChatViewModel` on history clear, and clearing `SelectedConversationId` if its channel was removed).
     * Add right-click context menu *"Delete Contact"* on 1:1 items in `ChatsSidebarView.axaml` (`ChatsSidebarViewModel.DeletePeerCommand(ConversationSummaryModel)` confirming via `IDialogService.ShowAsync` → `IPeerDeletionWorkflow.DeletePeerAsync`).
     * Add right-click context menu *"Remove Relay"* on Relay icons in `TransportsSidebarView.axaml` (`TransportsSidebarViewModel.RemoveRelayCommand(RelayChannelModel)` opening `StopUsingExchangeDialogWindow` → `IRelayDeletionWorkflow.UnlinkPersonaFromRelayAsync` → `_relayStateService.LoadRelaysForPersonaAsync`).
     * Add *"Delete Exchange"* action in `ExchangeManageViewModel` / `ExchangeManageWindow.axaml` on Screen 2 (confirming via `IDialogService.ShowAsync` → `IRelayDeletionWorkflow.DeleteExchangeRegistrationAsync`). Guard running exchanges two ways: disable the button (`CanExecute = !exchange.IsRunning`) with tooltip *"Stop or lock the session before deleting a running Exchange"*, and `DeleteExchangeRegistrationAsync` returns a failure `DomainResult` when invoked while the exchange is still bound/running.
* **Verification**:
  * `dotnet test source/Percolator.Infrastructure.Tests/Percolator.Infrastructure.Tests.csproj --filter "FullyQualifiedName~Deletion"`
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj`

---

### [DESK-12] Right-Anchored Profile, Group & Relay Inspector Drawer (Signal-Parity Key Verification)
* **Goal**: Replace the `MainWindow.axaml` inspector placeholder with the 3-variant slide-over Inspector (`DirectPeer`, `Group`, `Relay`) backed by Signal-parity `IdentityVerificationStatus` persistence and Signal's deterministic 60-digit Safety Number algorithm.
* **Exact Changes**:
  1. **Signal 60-Digit Numeric Safety Number Generator**:
     * Create `Percolator.Domain/Security/SafetyNumberGenerator.cs`:
       * `public static string Compute60DigitFingerprint(PublicIdentityId localId, IdentityKey localKey, PublicIdentityId remoteId, IdentityKey remoteKey)`
       * Exact Signal Version 2 (UUID/ACI) iterated SHA-512 algorithm (`5200` iterations per party):
         1. For a party `(id, key)`:
            * Round 0 buffer (`50` bytes): `[0x00, 0x02]` (2-byte big-endian version `2`) `|| key.Span` (`32` bytes) `|| id.ToByteArray()` (`16` bytes). Compute `byte[] digest = SHA512.HashData(round0)` (`64` bytes).
            * Rounds `1 .. 5199` (`5199` additional hashes, `5200` total): hash `digest (64 bytes) || key.Span (32 bytes)` (`96` bytes) with `SHA512.HashData` into `digest`.
            * Extract 6 chunks at byte offsets `0, 5, 10, 15, 20, 25`: for offset `o`, compute `ulong val = ((ulong)digest[o] << 32) | ((ulong)digest[o + 1] << 24) | ((ulong)digest[o + 2] << 16) | ((ulong)digest[o + 3] << 8) | digest[o + 4];` and format `(val % 100_000UL).ToString("D5", CultureInfo.InvariantCulture)` → concatenate the 6 chunks into a 30-char string.
         2. Compute `local30` and `remote30`; concatenate in ordinal-sorted order: `string raw60 = string.CompareOrdinal(local30, remote30) <= 0 ? local30 + remote30 : remote30 + local30;`.
         3. Format `FormatSafetyNumberBlocks(string raw60)` as 3 lines of 4 space-separated 5-digit groups (`"XXXXX XXXXX XXXXX XXXXX\nXXXXX XXXXX XXXXX XXXXX\nXXXXX XXXXX XXXXX XXXXX"`).
  2. **Signal-Parity `IdentityVerificationStatus` & `Sending` vs. `Receiving` Trust Model on `IPeerIdentityKeyPinStore`**:
     * In `Percolator.Application/Ports/IPeerIdentityKeyPinStore.cs`, add:
       ```csharp
       public enum IdentityVerificationStatus
       {
           Default = 0,
           Verified = 1,
           Unverified = 2
       }

       public enum IdentityTrustDirection
       {
           Sending = 0,
           Receiving = 1
       }

       public sealed record PeerIdentityKeyPinRecord(
           PublicIdentityId OwnerIdentityId,
           PublicIdentityId PeerIdentityId,
           IdentityKey IdentityPublicKey,
           DateTimeOffset PinnedAtUtc,
           IdentityVerificationStatus VerificationStatus,
           bool NeedsApproval,
           DateTimeOffset? VerifiedAtUtc);
       ```
       and add `KeyRotatedNeedsApproval = 3` to `IdentityPinOutcome`.
     * Extend `VerifyOrPinAsync` with `IdentityTrustDirection direction = IdentityTrustDirection.Sending` (matching Signal's `IdentityKeyStore.isTrustedIdentity(address, key, direction)` + `saveIdentity`):
       * **First use** (no row): inserts `(IdentityPublicKey = observedKey, VerificationStatus = Default, NeedsApproval = false)` → returns `PinnedFirstUse`.
       * **`IdentityTrustDirection.Receiving`** (`HandshakeResponder` post-AEAD Case-1/Case-2, `InboundIngressPipeline`, `GroupStateSynchronizer`):
         * Matching key → returns `MatchedExisting`.
         * **Different key (`observedKey != stored`)** → updates `IdentityPublicKey = observedKey`, `PinnedAtUtc = observedAtUtc`, sets `VerificationStatus = IdentityVerificationStatus.Unverified`, `NeedsApproval = true`, `VerifiedAtUtc = null` → returns `IdentityPinOutcome.KeyRotatedNeedsApproval`. Inbound decryption proceeds so a reinstalled peer does not permanently brick messaging, and the caller publishes `PeerIdentityKeyChangedEvent(OwnerIdentityId, PeerIdentityId, ObservedAtUtc)` (handled by `Apps.Chat` to insert a `SystemNoticeType.SafetyNumberChanged` system notice into affected 1:1/group chats and by Desktop to surface the warning banner).
       * **`IdentityTrustDirection.Sending`** (`HandshakeInitiator`, `PairwiseDeviceEncryptor`, `PairwiseSessionEstablishment`, `MismatchedDeviceHealer`, `GroupKeyDistributionService`):
         * Matching key AND `!NeedsApproval && VerificationStatus != IdentityVerificationStatus.Unverified` → returns `MatchedExisting`.
         * **Different key OR `NeedsApproval == true` OR `VerificationStatus == IdentityVerificationStatus.Unverified`** → returns `IdentityPinOutcome.KeyMismatch` (halting outbound encryption/send per `SYS-KEY-CHANGE-TRUST-HALT` until the user acknowledges or re-verifies).
       * *(Note: Explicit out-of-band `PeerInvitation` key checks in `OutboundConnectionWorkflow` and Relay signing-key checks (`RELAY_SIGNING_KEY_MISMATCH`) remain strictly fail-closed and never auto-rotate.)*
     * Add methods to `IPeerIdentityKeyPinStore`:
       * `Task<PeerIdentityKeyPinRecord?> GetPinRecordAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, CancellationToken ct = default);`
       * `Task<DomainResult> AcknowledgeKeyChangeAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, IdentityKey expectedKey, DateTimeOffset timestampUtc, CancellationToken ct = default);` (verifies stored key == `expectedKey`, transitions `Unverified` → `Default`, sets `NeedsApproval = false` to unblock outbound sends; fails with `KEY_MISMATCH` if key does not match).
       * `Task<DomainResult> SetVerificationStatusAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, IdentityKey expectedKey, IdentityVerificationStatus status, DateTimeOffset timestampUtc, CancellationToken ct = default);` (returns failure `KEY_MISMATCH` if no pin exists or stored key bytes $\neq$ `expectedKey.Span`; when setting `Verified`, clears `NeedsApproval = false` and sets `VerifiedAtUtc = timestampUtc`).
     * In `CoreEntities.cs` (`PeerIdentityKeyPinEntity`): add `public int VerificationStatus { get; set; }`, `public bool NeedsApproval { get; set; }`, and `public DateTimeOffset? VerifiedAtUtc { get; set; }`. Update `SqlitePeerIdentityKeyPinStore.cs` and all `InMemoryPeerIdentityKeyPinStore` test doubles.
     * Create `Percolator.Application/Connections/IPeerVerificationWorkflow.cs` & `PeerVerificationWorkflow.cs` (registered as Singleton in `AddTransportInfrastructure()` or `DesktopSessionServiceCollectionExtensions`, wrapping `IPeerIdentityKeyPinStore.AcknowledgeKeyChangeAsync` and `SetVerificationStatusAsync` and publishing `PeerVerificationChangedEvent(PublicIdentityId OwnerIdentityId, PublicIdentityId PeerId, IdentityVerificationStatus Status, bool NeedsApproval, DateTimeOffset OccurredOnUtc) : IApplicationEvent`), plus `PeerIdentityKeyChangedEvent(PublicIdentityId OwnerIdentityId, PublicIdentityId PeerId, DateTimeOffset OccurredOnUtc) : IApplicationEvent`.
     * In `IPeerContactQueryService.cs` & `SqlPeerContactQueryService.cs`, add:
       ```csharp
       public sealed record PeerVerificationReadModel(
           PublicIdentityId PeerId,
           IdentityKey? PinnedPublicKey,
           IdentityVerificationStatus VerificationStatus,
           bool NeedsApproval,
           DateTimeOffset? VerifiedAtUtc,
           string? FormattedSafetyNumber);

       Task<PeerVerificationReadModel> GetPeerVerificationAsync(PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct = default);
       ```
       (`SqlPeerContactQueryService` reads `VaultIdentityKeys` for `ownerId.Value` and `PeerIdentityKeyPins` for `(ownerId.Value, peerId.Value)`, computing `SafetyNumberGenerator.Compute60DigitFingerprint` when both keys exist—works for both 1:1 contacts and Group V2 co-members).
  3. **Shared Conversation Mute Service (`IConversationMuteStateService`)**:
     * Create `Percolator.Desktop/Common/Services/IConversationMuteStateService.cs` & `ConversationMuteStateService.cs` (registered as Singleton in `DesktopSessionServiceCollectionExtensions`, backed by `IDesktopSettingsRepository`):
       * App-setting key format: `$"Chat.Mute.{ownerId.Value:N}.{channelId.Value:N}"` storing ISO-8601 UTC roundtrip string (`"O"`, using `DateTimeOffset.MaxValue` for *Always*, `""` when unmuted).
       * Presets enum `MuteDurationPreset { Off, OneHour, EightHours, OneDay, SevenDays, Always }`.
       * Methods: `Task<DateTimeOffset?> GetMutedUntilAsync(PublicIdentityId ownerId, ChannelId channelId, CancellationToken ct = default)`, `Task<bool> IsMutedAsync(PublicIdentityId ownerId, ChannelId channelId, DateTimeOffset nowUtc, CancellationToken ct = default)`, `Task SetMuteAsync(PublicIdentityId ownerId, ChannelId channelId, MuteDurationPreset preset, DateTimeOffset nowUtc, CancellationToken ct = default)`.
  4. **3-Variant Inspector Models, ViewModel & View**:
     * Create `Features/Inspector/Models/InspectorModels.cs`:
       * `DisappearingTimerOption(string Label, uint Seconds)` with static `All`: `("30 seconds", 30u)`, `("5 minutes", 300u)`, `("1 hour", 3600u)`, `("1 day", 86_400u)`, `("1 week", 604_800u)`, `("4 weeks", 2_419_200u)` (zero `"Off"` option per `DEC-DESKTOP-DISAPPEARING-TIMER-DEFAULT`).
       * `DirectPeerInspectorModel`, `GroupMemberItemModel(PublicIdentityId MemberId, string DisplayName, byte[]? AvatarBytes, ChannelRole Role, MembershipState State, bool CanEvict)`, `GroupInspectorModel`, `RelayInspectorModel`.
     * Create `Percolator.Desktop/Features/Inspector/Services/IInspectorActionService.cs` & `DesktopInspectorActionService.cs` (registered as **Singleton** in `DesktopSessionServiceCollectionExtensions`, internally using `IServiceScopeFactory` to execute scoped `IChatService` and `IGroupLifecycleService` commands and delegating to `IPeerVerificationWorkflow`, `IPeerDeletionWorkflow`, and `IRelayDeletionWorkflow`—this keeps `ProfileInspectorViewModel` free of `IServiceScopeFactory`, `*Store`, and `Scoped` services so `session.Services.GetRequiredService<MainWindowViewModel>()` succeeds under `ValidateScopes = true`).
     * Create `Features/Inspector/ViewModels/ProfileInspectorViewModel.cs` (registered as Transient in `DesktopSessionServiceCollectionExtensions`, exposed as `public ProfileInspectorViewModel Inspector { get; }` on `MainWindowViewModel`) and `Features/Inspector/Views/ProfileInspectorView.axaml` (`.cs`):
       * Inject `IShellNavigationStateService`, `ICurrentPersonaService`, `IConversationStateService`, `IRelayStateService`, `IPeerContactQueryService`, `IPersonaAvatarCache`, `IGroupMemberQueryService`, `IGroupEpochQueryService`, `IConversationMuteStateService`, `IInspectorActionService`, `IClipboardService`, `IDialogService`, `IWindowManager`, `IEventSubscriber`, `TimeProvider`. (`IPeerProfileQueryService` is **Scoped** per DESK-09 — this VM is a root-resolved Transient and may not inject it or `IServiceScopeFactory`; peer display names/bios/avatars are resolved through `IInspectorActionService`, which opens a scope internally.)
       * Reacts to `IShellNavigationStateService.ActiveInspectorTarget` (and auto-updates target when `SelectedConversationId` changes while `IsInspectorOpen.CurrentValue` is `true`, plus clicking conversation header title/avatar in `ChatView.axaml` or *"Relay Details"* context menu in `TransportsSidebarView.axaml` calls `OpenInspector(new InspectorTarget(...))`). Note: for `Group`, pass `new PublicIdentityId(channelId.Value)` in `InspectorTarget(InspectorTargetKind.Group, ...)`.
       * **DirectPeer Variant**: avatar, display name, bio, copyable `PublicIdentityId` (`CopyIdentityIdCommand`), disappearing timer `ComboBox` (calls scoped `IChatService.SetDisappearingTimerAsync`), mute `ComboBox` (`IConversationMuteStateService`), Safety Number expander (collapsed by default when `!NeedsApproval && VerificationStatus != Unverified`, **auto-expanded with amber warning banner when `NeedsApproval || VerificationStatus == Unverified`**, displaying the 60-digit block text + **"Accept New Safety Number"** button calling `IInspectorActionService.AcknowledgeKeyChangeAsync` to unblock outbound sends + **"Mark as Verified"** toggle calling `IInspectorActionService.SetVerificationStatusAsync`), Relay route pill (Relay display name, `RelayIdentityId` short hex, status/latency), and actions: `ClearHistoryCommand` (`IPeerDeletionWorkflow.ClearChannelHistoryAsync`), `BlockContactCommand` (`IPeerDeletionWorkflow.BlockPeerAsync`), `DeleteContactCommand` (`IPeerDeletionWorkflow.DeletePeerAsync`). Also surface a compact amber *"Safety number changed — review before sending"* banner in `ChatView.axaml` when `NeedsApproval` is true (clicking opens the Inspector).
       * **Group Variant**: group title (editable by Admin via scoped `IGroupLifecycleService.RenameGroupAsync`), hosting Relay pill, current epoch badge (`IGroupEpochQueryService.GetCurrentEpochAsync`), disappearing timer `ComboBox` (enabled for Admin via scoped `IGroupLifecycleService.SetGroupDisappearingTimerAsync`, read-only for Member), Member Roster (`IGroupMemberQueryService.GetGroupMembersAsync` enriched via `IInspectorActionService` (Scoped `IPeerProfileQueryService.GetProfilesAsync` inside a scope) + `IPersonaAvatarCache`; clicking a member calls `OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, member.MemberId))`), Admin `InviteMemberCommand` (flyout selecting uninvited contacts on the group's Relay → `IGroupLifecycleService.InviteGroupMemberAsync`), Admin `EvictMemberCommand(PublicIdentityId targetId)` (`IGroupLifecycleService.EvictGroupMemberAsync`), and `LeaveGroupCommand` (calls `IGroupLifecycleService.EvictGroupMemberAsync(new EvictGroupMemberCommand(channelId, activePersonaId, activePersonaId))`—surfacing `ErrorMessage` if `CANNOT_REMOVE_LAST_ADMIN`).
       * **Relay Variant**: display name, endpoint URI, `RelayIdentityId` & pinned `RelaySigningPublicKey` hex, Self-Hosted vs. Remote badge, status/latency, and `RemoveRelayCommand` (`StopUsingExchangeDialogWindow` → `IRelayDeletionWorkflow.UnlinkPersonaFromRelayAsync`).
     * Replace the hardcoded placeholder `<Border>` inside `<SplitView.Pane>` in `MainWindow.axaml` (lines 25–39) with `<inspector:ProfileInspectorView DataContext="{Binding Inspector}" />`.
* **Verification**:
  * `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --filter "FullyQualifiedName~SafetyNumber"`
  * `dotnet test source/Percolator.Infrastructure.Tests/Percolator.Infrastructure.Tests.csproj --filter "FullyQualifiedName~IdentityKeyPin|FullyQualifiedName~PeerContactQuery"`
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj --filter "FullyQualifiedName~Inspector"`

---

### [DESK-13] Relay Folders & Sidebar Drag-and-Drop Reordering
* **Goal**: Implement persisted Left-Rail Relay ordering, collapsible Relay Folders, and per-section Right-Sidebar conversation drag-and-drop ordering (`shell-flow.md` §§1–2).
* **Exact Changes**:
  1. **Vault JSON Layout Persistence Schema (`System.Text.Json`)**:
     * Create `Percolator.Desktop/Features/Transports/Models/SidebarLayoutStorageModels.cs`:
       ```csharp
       public sealed record RelayRailSlotDto(
           string Kind, // "Relay" or "Folder"
           Guid? RelayId,
           Guid? FolderId,
           string? FolderName,
           bool IsExpanded,
           IReadOnlyList<Guid>? MemberRelayIds);

       public sealed record PersonaRelayLayoutDto(IReadOnlyList<RelayRailSlotDto> Slots);

       public sealed record RelayChatOrderDto(
           IReadOnlyList<Guid> DirectChannelIds,
           IReadOnlyList<Guid> GroupChannelIds);
       ```
     * Vault `IDesktopSettingsRepository` app-setting keys:
       * `$"Sidebar.Relays.{personaId.Value:N}"` → `PersonaRelayLayoutDto` JSON.
       * `$"Sidebar.Chats.{personaId.Value:N}.{relayIdentityId.Value:N}"` → `RelayChatOrderDto` JSON.
  2. **Left-Rail `RelayRailItemModel` Hierarchy & `RelayStateService` Folder Operations**:
     * Create abstract base `RelayRailItemModel : ObservableObject` with subclasses `RelayChannelModel` and `RelayFolderModel(Guid FolderId, string Name, bool IsExpanded, ObservableList<RelayChannelModel> Relays)` (exposing aggregate `UnreadCount` across member relays).
     * Extend `IRelayStateService` & `RelayStateService` (injecting `IDesktopSettingsRepository`):
       * Expose `ISynchronizedView<RelayRailItemModel, RelayRailItemModel> RailItems { get; }` (while keeping `Relays` flat view for lookups).
       * Reconcile persisted `PersonaRelayLayoutDto` on `LoadRelaysForPersonaAsync`: preserve saved slot order & folders, prune unlinked `RelayId`s (auto-dissolving empty folders), and append newly linked `RelayId`s at the end.
       * Add methods (each persisting updated `PersonaRelayLayoutDto`):
         * `Task ReorderRailSlotsAsync(PublicIdentityId personaId, int fromIndex, int toIndex, CancellationToken ct = default)`
         * `Task<Guid> GroupRelaysIntoFolderAsync(PublicIdentityId personaId, PublicIdentityId targetRelayId, PublicIdentityId droppedRelayId, string defaultName = "Folder", CancellationToken ct = default)`
         * `Task MoveRelayIntoFolderAsync(PublicIdentityId personaId, PublicIdentityId relayId, Guid folderId, int? insertIndex = null, CancellationToken ct = default)`
         * `Task ExtractRelayFromFolderAsync(PublicIdentityId personaId, PublicIdentityId relayId, int targetRootIndex, CancellationToken ct = default)`
         * `Task RenameFolderAsync(PublicIdentityId personaId, Guid folderId, string newName, CancellationToken ct = default)`
         * `Task UngroupFolderAsync(PublicIdentityId personaId, Guid folderId, CancellationToken ct = default)`
         * `Task SetFolderExpandedAsync(PublicIdentityId personaId, Guid folderId, bool isExpanded, CancellationToken ct = default)`
  3. **Right-Sidebar Per-Section Conversation Ordering (`ChatsSidebarViewModel`)**:
     * Inject `IDesktopSettingsRepository` into `ChatsSidebarViewModel`.
     * When projecting `DirectConversations` and `GroupConversations` for `(personaId, relayId)`, sort items by their index in `RelayChatOrderDto.DirectChannelIds` / `GroupChannelIds` first, then by `LastActivityUtc` descending for unordered items.
     * Add `Task ReorderDirectConversationAsync(int fromIndex, int toIndex, CancellationToken ct = default)` and `Task ReorderGroupConversationAsync(int fromIndex, int toIndex, CancellationToken ct = default)` persisting `RelayChatOrderDto`.
  4. **Avalonia Drag-and-Drop Behavior & XAML Templates**:
     * Create `Percolator.Desktop/Common/Behaviors/SidebarDragDropBehavior.cs` using Avalonia `DragDrop.DoDragDrop` + `DragDrop.DragOverEvent` / `DragDrop.DropEvent`:
       * For Left-Rail items (`AllowFolderDrop = true`): vertical pointer Y in top `25%` = insert before, bottom `25%` = insert after, middle `50%` on a `RelayChannelModel` or `RelayFolderModel` = group/move into folder.
       * For Right-Sidebar items (`AllowFolderDrop = false`): top `50%` = insert before, bottom `50%` = insert after within the same section (`Direct` or `Group`).
     * Update `TransportsSidebarView.axaml` with `DataTemplates` for `RelayChannelModel` and `RelayFolderModel` (collapsible sub-list + context menu *"Rename Folder"* — **inline rename**: an `IsRenaming` toggle on `RelayFolderModel` switches the folder-header `TextBlock` to a `TextBox`, `Enter` commits via `RenameFolderAsync`, `Escape` cancels — and *"Ungroup Folder"*), and attach `SidebarDragDropBehavior` in `TransportsSidebarView.axaml` and `ChatsSidebarView.axaml`.
* **Verification**:
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj --filter "FullyQualifiedName~RelayState|FullyQualifiedName~ChatsSidebar"`

---

### [DESK-14] Desktop System Integration, Native Notifications & Quick-Switcher (`Ctrl+K`)
* **Goal**: Add the global `Ctrl+K` / `Ctrl+P` Quick-Switcher across all Relays, bind `Ctrl+Shift+L` and `Ctrl+I` hotkeys, wire the System Tray stealth lock menu, and deliver mute-aware notifications that strictly preserve inbound request silence.
* **Exact Changes**:
  1. **Global Quick-Switcher (`Ctrl+K` / `Ctrl+P`) & Shell KeyBindings**:
     * Create `Features/Shell/Models/QuickSwitcherItemModel.cs`:
       ```csharp
       public enum QuickSwitcherItemKind { DirectChat, GroupChat, Relay, Command }

       public sealed record QuickSwitcherItemModel(
           QuickSwitcherItemKind Kind,
           string Title,
           string Subtitle,
           PublicIdentityId? RelayIdentityId = null,
           ChannelId? ChannelId = null,
           string? CommandId = null);
       ```
     * Create `Features/Shell/ViewModels/QuickSwitcherViewModel.cs` and `Features/Shell/Views/QuickSwitcherDialog.axaml` (`.cs`):
       * Injects `IDialogContext<R3.Unit, QuickSwitcherItemModel?>` (`R3.Unit`, already referenced throughout Desktop), `IConversationStateService`, `IRelayStateService`.
       * Populates candidate items: all 1:1 chats (`Subtitle = relayDisplayName`), all Group V2 chats (`Subtitle = $"Group • {relayDisplayName}"`), all linked Relays (`Subtitle = "Relay Post Office"`), and 3 commands (`"add-connection"` → *"Add Connection"*, `"share-invite"` → *"Share My Invitation"*, `"lock-session"` → *"Lock Session (Stealth)"*).
       * Pure managed fuzzy scorer `FuzzyScore(string query, string target)`: case-insensitive ordered subsequence match with `+20` exact-prefix bonus, `+10` word-boundary bonus, `+5` consecutive-char bonus; filters non-matches and sorts descending by score; `Up`/`Down` arrow keys move `SelectedIndex`, `Enter` closes dialog returning `SelectedItem`, `Escape` cancels.
     * On `MainWindowViewModel`:
       * Add `OpenQuickSwitcherCommand` (opens `QuickSwitcherViewModel` via `IWindowManager.ShowDialogAsync`, then navigates `IShellNavigationStateService.NavigateToRelay` + `SelectConversation`, or executes the chosen quick command) and `LockSessionCommand` (calls `IWindowHandoffCoordinator.LockSessionAsync()`).
     * In `MainWindow.axaml`, add `<Window.KeyBindings>`:
       * `Gesture="Ctrl+K"` → `OpenQuickSwitcherCommand`
       * `Gesture="Ctrl+P"` → `OpenQuickSwitcherCommand`
       * `Gesture="Ctrl+Shift+L"` → `LockSessionCommand`
       * `Gesture="Ctrl+I"` → `ToggleInspectorCommand`
  2. **System Tray Integration (`TrayIcon`)**:
     * Add `ReadOnlyReactiveProperty<bool> IsSessionUnlocked { get; }` on `IWindowHandoffCoordinator` / `WindowHandoffCoordinator` (`true` after `TransitionToMainShellAsync`, `false` on `LockSessionAsync` / startup) and vault app-setting key `VaultSettingKeys.MinimizeToTray = "Shell.MinimizeToTray"`.
     * Configure `TrayIcon.Icons` in `App.axaml` / `App.axaml.cs` with `NativeMenu`:
       * *"Open Percolator"* (shows/activates `desktop.MainWindow`),
       * *"Lock Session (Stealth)"* (enabled only when `IsSessionUnlocked.CurrentValue == true`; invokes `IWindowHandoffCoordinator.LockSessionAsync()`),
       * *"Minimize to tray on close"* (checkable `NativeMenuItem`, `ToggleType = CheckBox`, enabled when unlocked; reads/writes `VaultSettingKeys.MinimizeToTray` via `IDesktopSettingsRepository`, defaulting to `false` / `"0"` — this is the only writer of the setting, no separate Settings view needed),
       * *"Exit"* (locks active session if unlocked, then calls `desktop.Shutdown()`).
     * In `MainWindow.axaml.cs` `OnClosing`: if `MinimizeToTray` setting is `"1"` and close reason is user window close (not session lock or app shutdown), set `e.Cancel = true` and `Hide()`.
  3. **Mute-Aware Notifications (`IPlatformNotificationBridge` + `DesktopNotificationCoordinator`)**:
     * Create `Percolator.Desktop/Common/Services/IPlatformNotificationBridge.cs` & `PlatformNotificationBridge.cs` (registered in Stage-1 and forwarded to Stage-2 in `DesktopSessionServiceCollectionExtensions`):
       * `Task ShowMessageNotificationAsync(string title, string body, PublicIdentityId personaId, PublicIdentityId relayId, ChannelId channelId, CancellationToken ct = default);`
       * Uses Avalonia's `WindowNotificationManager` in-app toast when window exists + non-throwing OS notification dispatch (`notify-send` on Linux when available, managed fallback banner otherwise—zero unmanaged COM dependencies that break cross-platform builds).
     * Create `Percolator.Desktop/Common/Services/DesktopNotificationCoordinator.cs` (`IHostedService`, registered in `DesktopSessionServiceCollectionExtensions`):
       * Injects `IEventSubscriber`, `IConversationListQueryService`, `IConversationMuteStateService`, `ICurrentPersonaService`, `IShellNavigationStateService`, `IPlatformNotificationBridge`, `TimeProvider`.
       * First extend `ChannelPayloadAppendedEvent` (`Percolator.PluginSdk/Events/ChannelPayloadAppendedEvent.cs`) with trailing default parameters so unrelated publish sites keep compiling:
         `public sealed record ChannelPayloadAppendedEvent(ChannelId ChannelId, PayloadId PayloadId, DateTimeOffset OccurredOnUtc, PublicIdentityId OwnerIdentityId = default, PublicIdentityId SenderIdentityId = default) : IApplicationEvent`
         and pass `context.RecipientIdentityId` (owner) and `context.SenderIdentityId` at both publish sites in `ChatPayloadHandler.cs` (~lines 549 and 574). Other publish sites (e.g. `PersonaNodeFacade`) compile untouched via the defaults; the coordinator ignores events where `!evt.OwnerIdentityId.IsValid`.
       * Subscribes to `ChannelPayloadAppendedEvent`:
         1. Ignore if `evt.SenderIdentityId == evt.OwnerIdentityId` (own outbound message).
         2. Query `_conversationQueryService.GetConversationsAsync(evt.OwnerIdentityId, nowMs, ct)` and find `conv` matching `evt.ChannelId`.
         3. **Strict Inbound Silence Gate (`INV-UNSOLICITED-CONNECTION-SILENCE`)**: If `conv is null` or `conv.IsPendingAcceptance` (or no active conversation exists—e.g. quarantined 1:1 request or pending Group V2 invite), **drop silently without firing**.
         4. If `await _muteStateService.IsMutedAsync(evt.OwnerIdentityId, evt.ChannelId, nowUtc, ct)` is `true`, drop silently.
         5. Suppress toast if `evt.OwnerIdentityId == _currentPersonaService.CurrentPersona?.IdentityId`, `_navigationService.SelectedConversationId.CurrentValue == evt.ChannelId`, and `MainWindow` is focused.
         6. Otherwise call `_notificationBridge.ShowMessageNotificationAsync(conv.Title, "New encrypted message", evt.OwnerIdentityId, conv.RelayIdentityId ?? default, evt.ChannelId, ct)` (generic body preserves lock-screen metadata privacy).
* **Verification**:
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj --filter "FullyQualifiedName~QuickSwitcher|FullyQualifiedName~Notification|FullyQualifiedName~MainWindow"`

---

### [DESK-15] Architecture Boundary Guardrails, Compiled-View Smoke & E2E Desktop Parity Suite
* **Goal**: Enforce `[VM-003]`, `[VM-006]`, and `[VM-010]` automatically via IL/reflection boundary tests, verify XAML view construction and compiled bindings without adding external NuGet dependencies, and run an end-to-end two-persona relayed parity suite through Desktop's real Stage-2 container.
* **Exact Changes**:
  1. **Desktop Architecture Boundary Tests (`Percolator.Desktop.Tests/Architecture/DesktopArchitectureBoundaryTests.cs`)**:
     * Reflection + IL `call`/`callvirt`/`newobj` (`0x28`, `0x6F`, `0x73`) scanner recursively walking nested types/async state machines across `typeof(App).Assembly` and `typeof(DesktopArchitectureBoundaryTests).Assembly`:
       * `ViewModelsAndUiStateServices_NeverInjectDomainOrPersistenceRepositories`: scans all types in `Percolator.Desktop.Features..*` and `Percolator.Desktop.Common.Services..*` (excluding `PersonaDirectoryService` and `ExchangeDirectoryService`, which are Screen-2 pre-shell bootstrap facades, and allowing `IDesktopSettingsRepository`); asserts zero fields, properties, or constructor parameters implement any `*Repository` or `*Store` interface from `Percolator.Domain.*`, `Percolator.Application.Ports.*`, `Percolator.Apps.*`, or `Percolator.Infrastructure.Persistence.*`.
       * `ViewModels_NeverInjectServiceProviderOrNullableOptionalServices`: scans all `*ViewModel` classes in `Percolator.Desktop`; asserts zero ctor params of type `IServiceProvider` or `IServiceScopeFactory`, and zero ctor params with `ParameterInfo.HasDefaultValue` where `ParameterType.IsInterface`.
       * `DesktopTests_NeverCallTaskDelay`: scans all methods and nested `<*>d__*` async state machines in `Percolator.Desktop.Tests` and asserts zero IL calls to `Task.Delay` or `Thread.Sleep`.
  2. **Stage-2 Container & XAML View Construction Tests (`Percolator.Desktop.Tests/Architecture/DesktopContainerAndViewSmokeTests.cs`)**:
     * Builds a real Stage-2 `IAuthenticatedSession` via `DesktopStage2SessionFactory` (`ValidateScopes = true`, `ValidateOnBuild = true`) over a temporary SQLCipher vault and resolves every session UI State Service and ViewModel (`IdentityGateViewModel`, `MainWindowViewModel`, `TransportsSidebarViewModel`, `ChatsSidebarViewModel`, `ProfileInspectorViewModel`, `QuickSwitcherViewModel`, `PendingRequestsPanelViewModel`, `AddConnectionDialogViewModel`, `ShareInvitationDialogViewModel`, `PersonaProfileDrawerViewModel`, `GroupCreationDialogViewModel`). Resolution mechanism: session-registered services/VMs via `scope.ServiceProvider.GetRequiredService<T>()`; dialog VMs are **not** DI-registered — instantiate them via `ActivatorUtilities.CreateInstance<TVm>(sp, fakeDialogContext)` with a test `IDialogContext`, mirroring how `WindowManager` constructs them.
  3. **End-to-End Desktop Parity Integration Test (`Percolator.Desktop.Tests/Integration/DesktopSimulatorParityFlowTests.cs`, `#if WINDOWS`)**:
     * Spins up two isolated Stage-2 Desktop sessions (`VaultA` + `VaultB` in temp directories) using `DesktopStage2SessionFactory` and event-driven R3 / `TaskCompletionSource` convergence helpers (zero `Task.Delay`). `Percolator.Desktop.Tests` MUST NOT reference `Percolator.Simulator` — Desktop already hosts real self-hosted Exchanges in-process, and keeping Desktop tests Simulator-free preserves the project boundary:
       1. `VaultA` creates Persona *Alice* (with custom `256x256` PNG avatar + bio), creates & starts a Self-Hosted Exchange on a dynamically leased loopback port via `VaultA`'s own `ExchangeDirectoryService.StartSelfHostedEndpointAsync` (which runs `KestrelPeerTransportServer` in-process), and runs launch bootstrap (`ProvisionLinkedMailboxesAsync` → pre-keys + profile published).
       2. *Alice* generates a v3 `percolator://invite/...` URI via `ShareInvitationDialogViewModel`.
       3. `VaultB` creates Persona *Bob*, links to *Alice*'s Exchange via `AddConnectionDialogViewModel` (`IRelayLinkWorkflow`), and connects to *Alice*'s invitation URI.
       4. *Alice* observes *Bob*'s quarantined 1:1 request in `InboundRequestStateService`, accepts via `PendingRequestsPanelViewModel`, and both sides converge on active 1:1 `DirectConversations`, decrypting *Alice*'s PNG avatar bytes via `PersonaAvatarCache` and exchanging bidirectional 1:1 chat messages via `ChatViewModel.SendMessageCommand`.
       5. *Alice* updates her display name + bio via `PersonaProfileDrawerViewModel`; *Bob* receives the updated revision.
       6. *Alice* creates a Group V2 channel inviting *Bob*; *Bob* observes `GroupInvites` in `InboundRequestStateService`, accepts via `PendingRequestsPanelViewModel`, and both exchange Group V2 messages.
       7. Both verify identical 60-digit Safety Numbers via `ProfileInspectorViewModel` and mark *Bob* `Verified`.
       8. Exercises `IPeerDeletionWorkflow.DeletePeerAsync`, `IRelayDeletionWorkflow.UnlinkPersonaFromRelayAsync`, and `IPersonaDeletionWorkflow.DeletePersonaAsync`, asserting zero remaining vault rows for the deleted persona.
* **Verification**:
  * `dotnet build source/Percolator.sln`
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj`

---

### [DESK-16] SQLCipher Raw-Key Pinning, Pooled-Handle Memoization & Off-UI Argon2id Unlock
* **Goal**: Eliminate the ~200–400ms per-query CPU stall caused by SQLCipher re-running 256,000 iterations of PBKDF2-HMAC-SHA512 on every `DbContext` open, and stop freezing the `StartupWindow` UI thread during Argon2id vault unlock/creation. Today `SqlCipherPragmaInterceptor` unconditionally calls `_keyHandle.ApplyKeyToConnection(sqliteConn)` on every `ConnectionOpened`/`ConnectionOpenedAsync` (including pooled `Microsoft.Data.Sqlite` re-opens of an already-keyed `sqlite3*` handle) and passes raw 32 bytes to `sqlite3_key`, which SQLCipher treats as a passphrase rather than a pre-derived 256-bit key. This is the primary cause of the 0.7–4s per-RPC timings and 30s `AddConnectionDialogViewModel` bootstrap flake.
* **Exact Changes**:
  1. **SQLCipher Raw-Key Fast Path (`Percolator.Infrastructure/Vault/MasterKeyHandle.cs`)**:
     * In `ApplyKeyToConnection(SqliteConnection connection)`, format the 32-byte Argon2id-unwrapped master key as SQLCipher 4's raw-key literal `x'<64-lowercase-hex>'` (67 ASCII bytes: `'x'`, `'\''`, 64 lowercase hex digits, `'\''`) inside a `stackalloc byte[67]` buffer protected by a `try / finally` calling `CryptographicOperations.ZeroMemory(rawKeyAscii)`.
     * Pass `rawKeyAscii` to `SQLitePCL.raw.sqlite3_key(handle, rawKeyAscii)` (never `PRAGMA key` SQL text, keeping key bytes out of statement parsers and EF logs). SQLCipher recognizes the 67-byte `x'<64-hex>'` key spec and skips the 256,000-iteration PBKDF2 derivation while still reading the 16-byte database header salt for per-page HMAC derivation and canary error-26 (`SQLITE_NOTADB`) verification.
  2. **Key-Once & Pragma-Once per Pooled Native Handle (`Percolator.Infrastructure/Vault/SqlCipherPragmaInterceptor.cs`)**:
     * Add `private readonly ConditionalWeakTable<SQLitePCL.sqlite3, object> _configuredHandles = new();` and `private static readonly object ConfiguredSentinel = new();`.
     * At the top of both `ConnectionOpened` and `ConnectionOpenedAsync`, inspect `var nativeHandle = sqliteConn.Handle;` (non-null once opened; `SqliteConnection.Handle` returns `SQLitePCL.sqlite3`, already used by `MasterKeyHandle.ApplyKeyToConnection`). If `_configuredHandles.TryGetValue(nativeHandle, out _)` returns `true`, return immediately without re-running `PRAGMA cipher_memory_security = ON;`, `_keyHandle.ApplyKeyToConnection(sqliteConn)`, or the `StandardWalPragmas` block (a `private const string` in this file, applied via `SqliteCommand` at the bottom of `ConnectionOpened` — all are connection-handle-scoped in SQLite/SQLCipher).
     * Call `_configuredHandles.TryAdd(nativeHandle, ConfiguredSentinel);` **only after** `ApplyKeyToConnection` and `StandardWalPragmas` succeed so a failed key/canary probe never marks a handle configured. Because `SqlCipherDatabaseUnlockCoordinator` calls `SqliteConnection.ClearAllPools()` on lock/teardown (`SqlCipherDatabaseUnlockCoordinator.cs:447`), pooled `SQLitePCL.sqlite3` wrappers are closed and evicted automatically across lock/re-unlock cycles.
  3. **Off-UI Argon2id Slot Evaluation & Vault Initialization (`Percolator.Infrastructure/Vault/SqlCipherDatabaseUnlockCoordinator.cs` & `Percolator.Desktop.Tests/Integration/AvaloniaHeadlessSetup.cs`)**:
     * In `SqlCipherDatabaseUnlockCoordinator`, wrap the CPU-heavy Argon2id (~64 MB × 3 iterations) KDF + SQLCipher bootstrap work inside `await Task.Run(..., ct).ConfigureAwait(false)` at the Argon2id/key-wrap call sites inside `InitializeAsync` (vault creation path — calls private `CreateFreshVaultAsync`), `UnlockAsync`, `ChangeMasterPasswordAsync`, and `ConfigureDuressPasswordAsync` (all four are public methods on the coordinator; `ConfigureDuressPasswordAsync` also runs Argon2id for the decoy slot) so `VaultUnlockViewModel` and `VaultSetupViewModel` keep the `StartupWindow` progress indicator responsive during unlock and vault creation.
     * In `Percolator.Desktop.Tests/Integration/AvaloniaHeadlessSetup.cs`, call `SynchronizationContext.SetSynchronizationContext(null);` immediately after `.SetupWithoutStarting()` so the unpumped headless setup never leaves a stranded `AvaloniaSynchronizationContext` on the NUnit runner thread.
  4. **Regression Tests (`Percolator.Infrastructure.Tests/Vault/Unlock/SqlCipherUnlockTests.cs` & `DatabaseCanaryProbeTests.cs`)**:
     * Verify all existing canary/wrong-key (`SQLITE_NOTADB` error 26) and primary/decoy slot tests pass under `x'<64-hex>'` raw keying.
     * Add `PooledConnections_ApplyKeyOncePerNativeHandle_AndReKeyAfterClearAllPools`: wrap `IMasterKeyHandle` in a counting decorator, execute 25 sequential `IDbContextFactory<PercolatorDbContext>` operations against one pooled vault connection string, assert `ApplyKeyToConnection` count equals `1`, then call `SqliteConnection.ClearAllPools()`, execute one more query, and assert the count increments to `2`.
* **Verification**:
  * `dotnet test source/Percolator.Infrastructure.Tests/Percolator.Infrastructure.Tests.csproj`
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj`

---

### [DESK-17] Service-Boundary `ThreadPool` Offloading for Synchronous SQLite & CPU Crypto
* **Goal**: Keep the Avalonia UI thread strictly non-blocking without introducing a single-threaded `Channel` scheduler or `[VaultBound]` ViewModel boilerplate. `Microsoft.Data.Sqlite`'s `*Async` methods execute `sqlite3_step` synchronously on the caller's thread; offloading onto the .NET `ThreadPool` at Desktop service/facade chokepoints (rather than a single dedicated worker thread) preserves concurrent SQLite WAL reads alongside multi-second crypto/gRPC work (20 ML-KEM-1024 pre-keys, safety numbers, QR rendering) and cannot deadlock on nested service calls.
* **Exact Changes**:
  1. **Dispatcher-Aware Offload Helper (`Percolator.Desktop/Common/Threading/OffUiThread.cs`)**:
     * Create `internal static class OffUiThread`:
       ```csharp
       public static bool ShouldOffload =>
           Dispatcher.UIThread.CheckAccess() && SynchronizationContext.Current is not null;

       public static Task RunAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
           ShouldOffload ? Task.Run(() => work(ct), ct) : work(ct);

       public static Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) =>
           ShouldOffload ? Task.Run(() => work(ct), ct) : work(ct);

       public static Task<T> RunCpuAsync<T>(Func<T> work, CancellationToken ct = default) =>
           ShouldOffload ? Task.Run(work, ct) : Task.FromResult(work());
       ```
     * When called from the Avalonia UI thread (`CheckAccess() == true` with active `SynchronizationContext`), `OffUiThread` hops onto the `ThreadPool`; when already executing on a `ThreadPool` worker (e.g., nested calls such as `InboundRequestStateService` → `PersonaAvatarCache`, or plain NUnit tests with `SynchronizationContext.Current == null`), it invokes `work` inline with zero extra scheduling overhead.
  2. **Offload Desktop Vault-Backed Facades & State Services**:
     * Wrap the SQLite/scope query bodies (keeping observable property and `ObservableList` mutations marshaled on the caller's `ConfigureAwait(true)` continuation or under existing `SynchronizationContextCollectionEventDispatcher.Current` locks) in `OffUiThread.RunAsync`:
       * `Percolator.Desktop/Common/Storage/VaultDesktopSettingsRepository.cs`: all 6 `IVaultSettingsStore` pass-through methods (`GetAsync`, `GetAllAsync`, `SaveAsync`, `DeleteAsync`, `GetAppSettingAsync`, `SetAppSettingAsync`).
       * `Percolator.Desktop/Common/Services/PersonaDirectoryService.cs` and `ExchangeDirectoryService.cs`: all vault repository/workflow methods.
       * `Percolator.Desktop/Common/Services/PersonaAvatarCache.cs`: slow-path scope resolution (`IPersonaAvatarQuery` / `IPeerProfileQueryService` + `IBlobStorageService` disk/SQLite reads) after an in-memory `ConcurrentDictionary` cache miss.
       * `Percolator.Desktop/Features/Chats/Services/ChatReloadCoordinator.cs`: `_queryService.GetMessagesAsync(...)` inside `ReloadImmediateAsync`.
       * `Percolator.Desktop/Features/Chats/Services/ConversationStateService.cs`: the query + avatar-enrichment fetch phase of `LoadConversationsInternalAsync` prior to acquiring `lock (_lock)` to update `_conversationsList`.
       * `Percolator.Desktop/Features/Transports/Services/InboundRequestStateService.cs` and `RelayStateService.cs`: the async query/projection fetch phases prior to updating `_requestsList` / `_groupInvitesList` / `_relaysList`, plus `LinkAndBootstrapRemoteRelayAsync` (which generates 20 ML-KEM-1024 + X25519 pre-keys and publishes the bundle).
       * `Percolator.Desktop/Features/Chats/Services/PeerProfileActionService.cs`, `IntroductionQueryService.cs`, `ChatDraftStateService.cs`, and `Percolator.Desktop/Features/Inspector/Services/DesktopInspectorActionService.cs`: all scoped query/workflow delegations.
  3. **Offload Direct ViewModel Crypto & CPU Hot Paths**:
     * `Percolator.Desktop/Features/Inspector/ViewModels/ProfileInspectorViewModel.cs`: run `_peerContactQuery.GetPeerVerificationAsync(...)` (10,400 rounds of iterative SHA-512 safety-number derivation) and inspector mutation workflows via `OffUiThread.RunAsync` before assigning `DirectPeer` / `Group` / `Relay` on the UI continuation.
     * `Percolator.Desktop/Features/Transports/ViewModels/ShareInvitationDialogViewModel.cs`: make QR PNG encoding non-blocking during relay dropdown changes by computing `_invitationCodec.Encode(payload)` + `_qrCodeGenerator.GeneratePngBytes(url)` via `OffUiThread.RunCpuAsync` from an async `RefreshInvitationPayloadAsync` helper (canceling stale generations via a monotonic counter) while keeping `InvitationUrl` synchronous or updated alongside `QrCodePngBytes` on the UI continuation.
     * `Percolator.Desktop/Features/Chats/ViewModels/ChatViewModel.cs`, `GroupCreationDialogViewModel.cs`, and `Percolator.Desktop/Features/Transports/ViewModels/AddConnectionDialogViewModel.cs`: wrap outbound crypto/ratchet/outbox commands (`_chatService.SendMessageAsync`, `AddReactionAsync`, `DeleteMessageAsync`, `RequestIntroductionConsentAsync`, `RespondToIntroductionConsentAsync`, `_groupLifecycleService.CreateGroupAsync`, `_outboundWorkflow.ConnectAsync`, `_relayLinkWorkflow.LinkAndBootstrapRemoteRelayAsync`) in `OffUiThread.RunAsync(..., ct)` with `.ConfigureAwait(true)` on the outer ViewModel `await` so property updates resume on the UI thread.
  4. **Eliminate Idle 1-Second SQLite Polling in `ChatViewModel` (`Percolator.Desktop/Features/Chats/ViewModels/ChatViewModel.cs`)**:
     * Currently `OnPeriodicTimerTick()` (`Observable.Interval(TimeSpan.FromSeconds(1), _timeProvider)`) calls `RefreshTransfersAndPendingIntroductionsAsync()` every second on every open chat, issuing 2 SQLite queries/sec even when idle.
     * Change `OnPeriodicTimerTick()` to always call `TickExpirations()` (pure in-memory countdown) and call `_ = RefreshTransfersAsync()` **only when `HasActiveTransfers` is `true`**. Trigger `_ = RefreshTransfersAndPendingIntroductionsAsync()` reactively inside `OnMessagesLoaded` (in addition to initial construction and explicit transfer/introduction commands).
  5. **Unit Tests (`Percolator.Desktop.Tests/Common/Threading/OffUiThreadTests.cs`)**:
     * Verify `OffUiThread.RunAsync` hops off the calling thread (`Environment.CurrentManagedThreadId != callerThreadId`) when invoked on `Dispatcher.UIThread` with a non-null `SynchronizationContext`, and executes synchronously inline on the same thread when `SynchronizationContext.Current` is `null` or on a background `ThreadPool` worker.
     * **Test-harness note**: DESK-16 §3 nulls `SynchronizationContext` in `AvaloniaHeadlessSetup`, which makes `ShouldOffload` always false in the test process — the hop-off test must install its own `SynchronizationContext` (e.g. `SetSynchronizationContext(new SynchronizationContext())`) on the runner thread inside the test, restoring the previous one in teardown.
* **Verification**:
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj`

---

### [DESK-18] Avalonia XAML List Virtualization & Keyed In-Place Collection Diffing
* **Goal**: Restore Avalonia `VirtualizingStackPanel` item virtualization in the Chats sidebar and eliminate full-collection `.Clear()` rebuild storms across sidebar, request, and switcher lists so incoming messages and profile updates mutate existing row instances in place without destroying visual containers, losing selection/hover/drag state, or forcing full layout passes.
* **Exact Changes**:
  1. **Restore `ListBox` Viewport Virtualization (`Percolator.Desktop/Features/Chats/Views/ChatsSidebarView.axaml`)**:
     * Today `ChatsSidebarView.axaml:27-207` nests both `<ListBox ItemsSource="{Binding DirectConversations}">` and `<ListBox ItemsSource="{Binding GroupConversations}">` inside `<ScrollViewer Grid.Row="1"><StackPanel>`, measuring both `ListBox` controls with `double.PositiveInfinity` height and completely disabling `VirtualizingStackPanel` virtualization.
     * Remove the outer `<ScrollViewer>` and `<StackPanel>`. Replace them at `Grid.Row="1"` with `<Grid Grid.Row="1" RowDefinitions="Auto,*,Auto,4,Auto,*,Auto" IsVisible="{Binding HasSelectedRelay}">`:
       * `Grid.Row="0"`: pinned `DIRECT MESSAGES` header + `+` button.
       * `Grid.Row="1"`: `<ListBox ItemsSource="{Binding DirectConversations}" ... />` (direct child of `*` row — finite viewport height, full `VirtualizingStackPanel` recycling).
       * `Grid.Row="2"`: `"No direct messages on this relay."` empty hint (`IsVisible="{Binding !HasDirectConversations}"`).
       * `Grid.Row="3"`: `<GridSplitter Height="4" HorizontalAlignment="Stretch" ResizeDirection="Rows" Background="Transparent" />` so users can resize the Direct/Groups split while keeping both section headers permanently visible.
       * `Grid.Row="4"`: pinned `GROUPS` header + `+` button.
       * `Grid.Row="5"`: `<ListBox ItemsSource="{Binding GroupConversations}" ... />` (direct child of `*` row — finite viewport height, full `VirtualizingStackPanel` recycling).
       * `Grid.Row="6"`: `"No groups on this relay."` empty hint (`IsVisible="{Binding !HasGroupConversations}"`).
     * Preserve the existing `IsVisible="{Binding IsDirectSectionExpanded}"` / `IsVisible="{Binding IsGroupsSectionExpanded}"` bindings on the two `ListBox` elements (the VM properties exist — `ChatsSidebarViewModel.cs:74/77`, default `true` — though no toggle command exists today). Note: a `*` row whose only child is collapsed still takes its proportional share, so if section-collapse UI is added later, gate the row via `RowDefinition` height binding rather than relying on `IsVisible`.
  2. **Keyed In-Place `ObservableList<T>` Diff Helper (`Percolator.Desktop/Common/Collections/ObservableListDiff.cs`)**:
     * Create `internal static class ObservableListDiff` with:
       ```csharp
       public static void SyncInPlace<TItem, TKey>(
           IList<TItem> target,
           IReadOnlyList<TItem> desired,
           Func<TItem, TKey> keySelector,
           Action<TItem, TItem>? updateExisting = null)
           where TKey : notnull
       ```
       Algorithm (zero `target.Clear()` unless `desired.Count == 0`):
       1. If `desired.Count == 0`, call `target.Clear()` (only if `target.Count > 0`) and return.
       2. Build a `Dictionary<TKey, TItem>` of existing `target` items and a `HashSet<TKey>` of `desired` keys; remove any items from `target` (iterating backwards) whose key is not in `desired`.
       3. Walk `i` from `0` to `desired.Count - 1`:
          * Look up `desiredKey = keySelector(desired[i])`.
          * If `existingByKey.TryGetValue(desiredKey, out var existing)`: invoke `updateExisting?.Invoke(existing, desired[i])`; if `!EqualityComparer<TKey>.Default.Equals(keySelector(target[i]), desiredKey)`, find `existing`'s current index in `target`, remove at old index, and insert `existing` at `i`.
          * Else: `target.Insert(i, desired[i])`.
       * **Record-vs-mutable note**: `updateExisting` only applies to mutable `ObservableObject` items (`ConversationSummaryModel`). `InboundPendingRequestModel`, `PendingGroupInviteModel`, and `QuickSwitcherItemModel` are immutable `sealed record`s — pass `updateExisting: null` and instead replace the element when `!EqualityComparer<TItem>.Default.Equals(existing, desired[i])` (record value-equality already detects changes; unchanged records keep object identity for selection/drag state).
  3. **Convert `.Clear()` Rebuild Sites to In-Place Keyed Updates**:
     * `Percolator.Desktop/Features/Chats/Services/ConversationStateService.cs`: key `ConversationSummaryModel` by `(c.Kind, c.ConversationId, c.PeerOrGroupId, c.RelayId)` and pass an `updateExisting` callback updating `DisplayName`, `AvatarHash`, `AvatarBytes`, `LastMessageSnippet`, `LastActivityUtc`, `UnreadCount`, `IsPendingOutbound`, and `DeliveryStatus` in place on the existing `ObservableObject` instance instead of `_conversationsList.Clear()`.
     * `Percolator.Desktop/Features/Chats/ViewModels/ChatsSidebarViewModel.cs`: in `RefreshFilteredConversations`, use `ObservableListDiff.SyncInPlace` on `_directList` and `_groupList` (preserving the exact `ConversationSummaryModel` object references from `ConversationStateService` so `SelectedConversation` remains reference-equal across refreshes).
     * `Percolator.Desktop/Features/Transports/Services/InboundRequestStateService.cs`: convert `InboundPendingRequestModel` (`Key: RequesterId`) and `PendingGroupInviteModel` (`Key: InvitationId`) updates to `ObservableListDiff.SyncInPlace`.
     * `Percolator.Desktop/Features/Shell/ViewModels/QuickSwitcherViewModel.cs`: in `Refilter()`, use `ObservableListDiff.SyncInPlace` keyed by `(item.Kind, item.RelayIdentityId, item.ChannelId, item.CommandId)` instead of `FilteredItems.Clear()` (`FilteredItems` is `ObservableCollection<QuickSwitcherItemModel>` — implements `IList<T>`).
     * `Percolator.Desktop/Features/Chats/ViewModels/ChatViewModel.cs`:
       * In `UpdateConversationMetadata()`, sync `AvailableCandidatesForIntro` via `ObservableListDiff.SyncInPlace` instead of `AvailableCandidatesForIntro.Clear()`.
       * In `OnMessagesLoaded(IReadOnlyList<ChatMessageReadModel> readModels)`, evict stale entries from `_messagesList` (of `ChatMessageViewModel`) and `_modelsById` (of `ChatMessageModel`) — `Dispose()` each evicted `ChatMessageViewModel` — for any message ID no longer present in `readModels`, including clearing everything when `readModels.Count == 0`, so `TriggerMessageReload()` after `ChannelHistoryClearedEvent` removes cleared messages from the UI immediately instead of leaving them visible until the ViewModel is recreated. **Caveat**: backward pagination is not implemented yet (`GetMessagesAsync` accepts `beforeTimestampMs` but nothing calls it) — when it is added later, pass a flag or use a separate handler so older pages are merged rather than evicted.
  4. **Unit Tests (`Percolator.Desktop.Tests/Common/Collections/ObservableListDiffTests.cs`)**:
     * Test `SyncInPlace` across empty-to-populated, populated-to-empty, in-place property mutation without reference replacement (zero `CollectionChanged` reset/add events when order is unchanged), single-item insertion/removal, and drag-and-drop reorder permutation.
     * Add a `ChatsSidebarViewModelTests` assertion verifying `ConversationSummaryModel` object identity and `SelectedConversation` selection survive an unread-count / snippet refresh on `ConversationStateService`.
* **Verification**:
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj`

---

### [DESK-19] UI-Thread Blocking & XAML Virtualization Architecture Guardrails
* **Goal**: Enforce Avalonia UI-thread safety, layer isolation, and XAML list virtualization mechanically in `DesktopArchitectureBoundaryTests` so sync-over-async freezes, leaked EF/ADO dependencies, or `<ScrollViewer>`/`<StackPanel>` virtualization regressions fail the build immediately.
* **Exact Changes**:
  1. **Sync-Over-Async & Blocking Primitive Ban (`Percolator.Desktop.Tests/Architecture/DesktopArchitectureBoundaryTests.cs`)**:
     * Add `[Test] public void DesktopAssembly_NeverBlocksSynchronouslyOnTasksOrLocks()` scanning IL `call`/`callvirt` instructions across all types, compiler closures, and nested `<*>d__*` state machines in `typeof(App).Assembly` (excluding `Program.Main` bootstrap entrypoint):
       * Unconditionally ban across all methods (including `IAsyncStateMachine.MoveNext`): `Task.Wait`, `Task.WaitAll`, `Task.WaitAny`, `Task<>.get_Result`, `ValueTask<>.get_Result`, `Thread.Sleep`, `SemaphoreSlim.Wait`, `WaitHandle.WaitOne`, `WaitHandle.WaitAll`, `WaitHandle.WaitAny`.
       * Ban `TaskAwaiter.GetResult`, `TaskAwaiter<>.GetResult`, `ValueTaskAwaiter.GetResult`, and `ValueTaskAwaiter<>.GetResult` **only on methods whose declaring type does NOT implement `System.Runtime.CompilerServices.IAsyncStateMachine`** — catching synchronous `.GetAwaiter().GetResult()` blocking while avoiding false positives on legitimate compiler-generated `await` continuations inside `MoveNext()`.
  2. **Zero EF Core / ADO.NET Types in `Percolator.Desktop` (`DesktopArchitectureBoundaryTests.cs`)**:
     * Add `[Test] public void DesktopAssembly_NeverReferencesEfCoreOrAdoTypes()` asserting no type, field, property, parameter, local variable, or called method in `typeof(App).Assembly` comes from `Microsoft.EntityFrameworkCore.*`, `Microsoft.Data.Sqlite.*`, or `System.Data.Common.*` (`DbContext`, `IDbContextFactory<>`, `DbConnection`, `DbCommand`, `SqliteConnection`).
  3. **XAML Virtualization Boundary Check (`DesktopArchitectureBoundaryTests.cs`)**:
     * Add `[Test] public void DesktopXamlViews_NeverNestVirtualizedListsInsideUnboundedContainers()` loading every `**/*.axaml` file under `source/Percolator.Desktop` via `XDocument.Load`. **Source-tree resolution**: `.axaml` files are not copied to test output — resolve the repo root by walking parents from `AppContext.BaseDirectory` to the directory containing `Percolator.sln`, then glob `source/Percolator.Desktop/**/*.axaml` (assert the directory exists so a layout change fails loudly rather than silently scanning nothing):
       * Locate every `<ListBox>`, `<ItemsRepeater>`, and `<DataGrid>` element (ignoring style selectors and `<ListBox.ItemTemplate>` property elements).
       * Walk XML parent elements upward, stopping at template or popup overlay boundaries (`DataTemplate`, `TreeDataTemplate`, `ControlTemplate`, `ItemsPanelTemplate`, `Flyout`, `MenuFlyout`, `Popup`, `ContextMenu`).
       * Fail if any ancestor before a boundary is `<ScrollViewer>` or a vertical `<StackPanel>` (`<StackPanel>` without `Orientation="Horizontal"`), unless the list element itself explicitly sets a finite `Height` or `MaxHeight` attribute.
* **Verification**:
  * `dotnet build source/Percolator.sln`
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj`
