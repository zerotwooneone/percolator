# UI Refinement Tickets (ui-refine)

Polish pass over the Desktop shell (items 1–6, 9–13) and the Simulator (items 7–8).
Each ticket is self-contained: exact files, exact changes, done-when criteria.
All `NerdGlyph` codepoints below were verified against the bundled font cmap
(`Assets/Fonts/FiraCodeNerdFontMono-Regular.ttf`).

## Refinement Status Gate
- [ ] Lens 1: Scope & Feature Slice Framing (Status: Pending)
- [ ] Lens 2: Onion Architecture & Primitive Obsession (Status: Pending)
- [ ] Lens 3: Threat Modeling & Security Posture (Status: Pending)
- [ ] Lens 4: High-Value, Low-Brittle Unit Test Design (Status: Pending)
- [ ] Lens 5: Cross-Layer Infrastructure Alignment (Status: Pending)
- [ ] Implementation Gate: LOCKED (Requires Approval of Lenses 1-5)

**Ordering:** implement item 2 first (everything else uses `Button.icon`), then
9/10/13, 4+5, 11+12, 1, 3+6, and 7+8 last.

---

## Ticket 1 — Invite-as-admin in the group invite flyout

**Goal.** Let a group admin invite a contact directly as an admin via a crown
button on each invite-candidate row. Friction model (decided): no confirm dialog —
structural separation of the two click targets, rows disabled while an invite is
in flight, and a toast confirming the role.

**Depends on:** Ticket 2 (`Button.icon compact`).

**Files & changes.**

1. `Common/Controls/NerdGlyph.cs` — add enum member:
   `Crown = 0xF0174,    // md-crown`  (verified in font cmap).

2. `Features/Inspector/Services/IInspectorActionService.cs` (L26) — add a role
   parameter:
   `Task<DomainResult<InvitationId>> InviteGroupMemberAsync(ChannelId channelId, PublicIdentityId actorId, PublicIdentityId inviteeId, ChannelRole role, CancellationToken ct = default);`

3. `Features/Inspector/Services/DesktopInspectorActionService.cs` — pass
   `Role: role` into `InviteGroupMemberCommand` (the command already accepts
   `Role`, `GroupCommands.cs` ~L57-61).

4. `Features/Inspector/ViewModels/ProfileInspectorViewModel.cs`:
   - ctor: inject `IToastService` (already a session singleton import —
     `DesktopSessionServiceCollectionExtensions.cs` L173; VM is `AddTransient` there).
   - Add `[ObservableProperty] private bool _isInviteBusy;`
   - Rename existing `InviteMemberAsync` (~L842) into a shared private
     `InviteAsync(PeerInviteCandidateModel candidate, ChannelRole role, CancellationToken ct)`:
     `if (_isInviteBusy) return;` guard; set `IsInviteBusy = true` in try, false in
     finally. Call `_actions.InviteGroupMemberAsync(Group.ChannelId, persona.IdentityId, candidate.PeerId, role, ct)`.
     On success: `InviteCandidates.Remove(candidate)` and
     `_toastService.Show($"Invited {candidate.DisplayName}{(role == ChannelRole.Admin ? " as admin" : "")}", ToastKind.Success)`.
     On failure: `ErrorMessage = result.Error.Description`.
   - Two `[RelayCommand]`s: `InviteMemberAsync(candidate)` → `InviteAsync(candidate, ChannelRole.Member, ct)`;
     `InviteMemberAsAdminAsync(candidate)` → `InviteAsync(candidate, ChannelRole.Admin, ct)`.

5. `Features/Inspector/Views/ProfileInspectorView.axaml` (~L258-289) — replace the
   `ListBox` (and its Button item template) with an `ItemsControl` inside a
   `ScrollViewer`, matching the member roster below; disable the list while busy:

   ```xml
   <ScrollViewer MaxHeight="240" IsEnabled="{Binding !IsInviteBusy}">
       <ItemsControl ItemsSource="{Binding InviteCandidates}">
           <ItemsControl.ItemTemplate>
               <DataTemplate x:DataType="m:PeerInviteCandidateModel">
                   <Grid ColumnDefinitions="*,Auto">
                       <Button Grid.Column="0" Classes="subtle"
                               HorizontalAlignment="Stretch"
                               HorizontalContentAlignment="Left"
                               ToolTip.Tip="Invite as member"
                               Command="{Binding $parent[UserControl].((vm:ProfileInspectorViewModel)DataContext).InviteMemberCommand}"
                               CommandParameter="{Binding}">
                           <StackPanel Orientation="Horizontal" Spacing="8">
                               <controls:PeerAvatar DisplayName="{Binding DisplayName}"
                                                    IdentityKeyHex="{Binding PeerId.Value}"
                                                    AvatarBytes="{Binding AvatarBytes}"
                                                    AvatarSize="28" ShowPresence="False"
                                                    VerticalAlignment="Center" />
                               <TextBlock Text="{Binding DisplayName}" VerticalAlignment="Center"
                                          TextTrimming="CharacterEllipsis" />
                           </StackPanel>
                       </Button>
                       <Button Grid.Column="1" Classes="icon compact" Margin="4,0,0,0"
                               ToolTip.Tip="Invite as admin"
                               Command="{Binding $parent[UserControl].((vm:ProfileInspectorViewModel)DataContext).InviteMemberAsAdminCommand}"
                               CommandParameter="{Binding}">
                           <controls:NerdIcon GlyphType="Crown" FontSize="14" />
                       </Button>
                   </Grid>
               </DataTemplate>
           </ItemsControl.ItemTemplate>
       </ItemsControl>
   </ScrollViewer>
   ```
   Keep the existing "No contacts available to invite" empty-state TextBlock.

6. `Percolator.Desktop.Tests/Features/Inspector/ProfileInspectorViewModelTests.cs`
   — update ctor call sites/fakes for the new `IToastService` param (also touched
   by Ticket 3's `IGroupEpochQueryService` removal — land both in one pass).

**Done when.** Invite-as-member and invite-as-admin both work; the invited role
shows correctly in the roster after sync; toast fires with the role; rows are
unclickable during an in-flight invite; no ListBox selection chrome remains.

---

## Ticket 2 — Canonical `Button.icon` / `ToggleButton.icon` styles

**Goal.** One icon-button grammar replacing ad hoc classes. Fixes the grey
rectangle borders (`shell-icon` never clears `BorderThickness`) and sub-32px
hit targets.

**Files & changes.**

1. `Common/Styles/CustomStyles.axaml` — add (place next to `shell-icon`):

   ```xml
   <!-- Canonical icon-only button: fixed hit-target via MinWidth/MinHeight,
        Padding=0 so glyph children can't inflate it, border chrome cleared. -->
   <Style Selector="Button.icon">
       <Setter Property="Background" Value="Transparent" />
       <Setter Property="BorderBrush" Value="Transparent" />
       <Setter Property="BorderThickness" Value="0" />
       <Setter Property="Padding" Value="0" />
       <Setter Property="MinWidth" Value="32" />
       <Setter Property="MinHeight" Value="32" />
       <Setter Property="HorizontalContentAlignment" Value="Center" />
       <Setter Property="VerticalContentAlignment" Value="Center" />
       <Setter Property="CornerRadius" Value="{StaticResource ControlCornerRadius}" />
       <Style Selector="^:pointerover /template/ ContentPresenter">
           <Setter Property="Background" Value="{DynamicResource SubtleFillColorSecondaryBrush}" />
       </Style>
       <Style Selector="^:pressed /template/ ContentPresenter">
           <Setter Property="Background" Value="{DynamicResource SubtleFillColorTertiaryBrush}" />
       </Style>
   </Style>
   <Style Selector="Button.icon.compact">
       <Setter Property="MinWidth" Value="24" />
       <Setter Property="MinHeight" Value="24" />
   </Style>
   <Style Selector="Button.icon.rail">
       <Setter Property="MinWidth" Value="44" />
       <Setter Property="MinHeight" Value="44" />
   </Style>
   <Style Selector="Button.icon.active">
       <Setter Property="Foreground" Value="{DynamicResource AccentFillColorDefaultBrush}" />
   </Style>
   <Style Selector="Button.icon.destructive">
       <Setter Property="Foreground" Value="{DynamicResource SystemFillColorCriticalBrush}" />
   </Style>
   ```
   Naming note (decided): the destructive modifier is `destructive`, not `danger` —
   `Button.danger` (solid red fill) already exists and `Button.icon.danger` would
   match it, re-introducing the fill on pseudo-states.

   Toggle companion (mirrors `ToggleButton.section-toggle`'s checked suppression):
   ```xml
   <Style Selector="ToggleButton.icon">
       <Setter Property="Background" Value="Transparent" />
       <Setter Property="BorderBrush" Value="Transparent" />
       <Setter Property="BorderThickness" Value="0" />
       <Setter Property="Padding" Value="0" />
       <Setter Property="MinWidth" Value="32" />
       <Setter Property="MinHeight" Value="32" />
       <Setter Property="HorizontalContentAlignment" Value="Center" />
       <Setter Property="VerticalContentAlignment" Value="Center" />
       <Setter Property="CornerRadius" Value="{StaticResource ControlCornerRadius}" />
       <Style Selector="^:pointerover /template/ ContentPresenter">
           <Setter Property="Background" Value="{DynamicResource SubtleFillColorSecondaryBrush}" />
       </Style>
       <Style Selector="^:pressed /template/ ContentPresenter">
           <Setter Property="Background" Value="{DynamicResource SubtleFillColorTertiaryBrush}" />
       </Style>
       <Style Selector="^:checked /template/ ContentPresenter">
           <Setter Property="Background" Value="{DynamicResource SubtleFillColorSecondaryBrush}" />
       </Style>
   </Style>
   <Style Selector="ToggleButton.icon.compact">
       <Setter Property="MinWidth" Value="24" />
       <Setter Property="MinHeight" Value="24" />
   </Style>
   ```

2. `Common/Controls/NerdGlyph.cs` — add (all verified):
   `Close = 0xF0156, // md-close`,
   `ChevronDown = 0xF0140, // md-chevron_down`,
   `ArrowUp = 0xF0045, // md-arrow_up`,
   `ArrowDown = 0xF004D, // md-arrow_down`.

3. Migration sweep:
   - `Features/Chats/Views/ChatView.axaml` — delete the local
     `header-inspector-toggle` styles (L16-23); inspector toggle (L106-112) →
     `Classes="icon"` + `Classes.active="{Binding IsInspectorOpen}"`, keep
     `FASymbolIcon Symbol="ContactInfo" FontSize="16"`, drop `Padding`.
   - `Features/Inspector/Views/ProfileInspectorView.axaml` — close ✕ (L22-25) →
     `Classes="icon"` + `NerdIcon GlyphType="Close" FontSize="14"`; safety ⌄
     (L82-85) → `icon` + `GlyphType="ChevronDown"`; roster ↑ (L324-329) →
     `icon compact` + `GlyphType="ArrowUp"`; demote ↓ (L333-337, inside the
     tooltip Border) → `icon compact` + `GlyphType="ArrowDown"`; evict ✕
     (L340-345) → `icon compact destructive` + `GlyphType="Close"`.
   - `Features/Chats/Views/ChatsSidebarView.axaml` — three filter
     `ToggleButton.subtle` (L59-82) → `Classes="icon compact"` (drop
     `Padding="6,2"`); add-connection + create-group buttons (L87-97) →
     `Classes="icon compact"`.
   - `Features/Transports/Views/TransportsSidebarView.axaml` — every
     `shell-icon` button → `icon` (L17, L101) or `icon rail` for the left-rail
     column buttons (L199-225, handled fully in Ticket 10).
   - `Features/Chats/Controls/ChatComposer.axaml` — context-banner `✕`
     (L113, `plain`) → `icon`; attach `+` menu button (L192-208, `plain`) →
     `icon` (glyph swap to `Plus` in Ticket 12); attachment-chip `✕`
     (L175, `plain`) → `icon compact`; `EmojiButton` (L223-231, `plain`) →
     `icon` (glyph swap in Ticket 12). The disclosure `Cancel`/`Connect
     Directly` buttons (L140-144) stay labeled `subtle`/`accent`.
   - `Features/Startup/Views/IdentityGateView.axaml` — `pill-edit` buttons →
     `icon compact`.
   - `Common/Styles/CustomStyles.axaml` — after the sweep, delete the
     `Button.shell-icon` **and** `Button.pill-edit` styles; keep
     `plain`/`subtle`/`section-toggle` (still used for text buttons and
     sidebar section chevrons).

4. `spec/Style.spec.md` — document `Button.icon`/`ToggleButton.icon` and their
   modifiers; `spec/View.spec.md` — add a rule that icon-only buttons must use
   `Button.icon` and carry `ToolTip.Tip`.

**Done when.** No `shell-icon`/`header-inspector-toggle`/`pill-edit` usages
remain; all icon-only buttons share the class; rail buttons render borderless at
consistent size.

---

## Ticket 3 — Remove the Epoch pill from the group inspector

**Goal.** Drop the "Epoch N" pill; it's protocol noise.

**Files & changes.**

1. `Features/Inspector/Views/ProfileInspectorView.axaml` (~L213-223) — remove the
   epoch `Border`; remove the now-single-child `StackPanel Orientation="Horizontal"
   Spacing="8"` wrapper entirely and keep the relay `Border` (already has its own
   `IsVisible` on `Group.RelayDisplayName`) as a direct child so no blank gap
   remains when the relay name is absent.

2. `Features/Inspector/Models/InspectorModels.cs` (L78) — delete
   `public uint? CurrentEpoch { get; init; }`.

3. `Features/Inspector/ViewModels/ProfileInspectorViewModel.cs` — delete:
   `_groupEpochs` field (L50), ctor param (L112) + assignment (L132), the
   `GetCurrentEpochAsync` call (~L390), `CurrentEpoch = epoch` (~L457), and the
   `using` if now unused.

4. `Percolator.Desktop.Tests/Features/Inspector/ProfileInspectorViewModelTests.cs`
   — remove the `IGroupEpochQueryService` fake/arg from ctor call sites.
   **Do NOT delete** `IGroupEpochQueryService` or its DI registration —
   `Percolator.Simulator`'s `PersonaNodeFacade.GetGroupEpochAsync` still consumes it.

5. `shell-flow.md` (~L117) — drop "current SenderKey Epoch badge" from the list.

**Done when.** Group inspector renders without the epoch pill and without a gap
when there's no relay name; project + tests compile.

---

## Ticket 4 — Completed-transfer actions + dismiss

**Goal.** Completed transfers get open-folder / reveal / dismiss; terminal
non-seeding states get dismiss. Dismissals persist across restarts (decided).

**Files & changes.**

1. `Common/Services/ILauncherService.cs` — add
   `Task<bool> RevealInFileManagerAsync(string path, CancellationToken ct = default);`
   `LauncherService` impl:
   - reject null/empty, paths with `"` or control chars → `false`;
   - `File.Exists(path)` OR `Directory.Exists(path)` → Windows
     `Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = false })`
     with `ArgumentList.Add($"/select,{path}")` — the path must ride in the
     **same argument** as the switch (a separate `"/select,"` arg and paths with
     commas both misparse; a single `/select,<path>` arg survives spaces — still
     test a comma-containing path during implementation). For directories this
     highlights the folder in its parent — deliberately different from
     **Open Folder** (`OpenDirectoryAsync`), which opens *inside* it;
   - non-Windows: `OpenDirectoryAsync(File.Exists(path) ? Path.GetDirectoryName(path)! : path)`;
   - neither exists → `false`.
   (No `OpenFileAsync` — `UseShellExecute` on a peer-supplied file executes
   `.exe`/`.bat`/`.ps1`/`.cmd`/`.lnk`/`.msi`/`.vbs`. Open Folder + Reveal only.)

2. `Common/Session/DesktopSessionServiceCollectionExtensions.cs` — add
   `services.AddSingleton(_ => stage1.GetRequiredService<ILauncherService>());`
   (stage-1 import block ~L173) — it isn't forwarded today.

3. New `Features/Chats/Services/ITransferDismissalService.cs` +
   `TransferDismissalService.cs`: session-scoped singleton (register
   `services.AddSingleton<ITransferDismissalService, TransferDismissalService>();`
   next to `IConversationStateService`). Wraps `IDesktopSettingsRepository`
   (session container) with an in-memory `HashSet<TransferSessionId>` cache:
   ```csharp
   Task<IReadOnlySet<TransferSessionId>> GetDismissedAsync(CancellationToken ct);
   Task DismissAsync(TransferSessionId id, CancellationToken ct);
   Task PruneAsync(IEnumerable<TransferSessionId> liveIds, CancellationToken ct);
   ```
   Persist under app-setting key `"chat.dismissedTransferSessions"` as
   comma-joined `id.Value` GUID strings (lazy-load once per session; parse with
   `Guid.TryParse` → `TransferSessionId.FromGuid`). `PruneAsync` drops stored ids
   absent from `liveIds` so the value stays bounded. Follow the
   `ChatPreferencesExtensions` pattern in `Common/Storage/ChatPreferences.cs`.

4. `Features/Chats/ViewModels/FileTransferItemViewModel.cs`:
   - ctor params after `onStopSeeding`: `RootDirectoryPath? localRootPath = null,
     Func<TransferSessionId, Task>? onDismiss = null,
     Func<TransferSessionId, Task>? onOpenFolder = null,
     Func<TransferSessionId, Task>? onReveal = null`.
   - New observable props: `_localRootPath`, `_isCancelled`,
     `_canDismiss`, `_hasLocalOutput`.
   - In `UpdateState`: `IsCancelled = status == TransferSessionState.Cancelled;`
     `CanDismiss = status is Completed or Failed or Cancelled;`
     `HasLocalOutput = LocalRootPath is not null;`
   - `[RelayCommand]`s `DismissAsync`, `OpenFolderAsync`, `RevealAsync` invoking
     the delegates (`?? Task.CompletedTask`). Change `FormatBytes` to
     `internal static` for reuse in Ticket 5's summary.

5. `Features/Chats/ViewModels/ChatViewModel.cs`:
   - ctor: inject `ILauncherService` and `ITransferDismissalService`.
   - In `RefreshTransfersAsync` (~L1544): `var dismissed = await _transferDismissal.GetDismissedAsync(ct)`;
     skip models in `dismissed` when building `relevant`; after building the list,
     `_ = _transferDismissal.PruneAsync(all.Select(t => t.SessionId))` — pass the
     **unfiltered** `GetAllTransfersAsync()` result, NOT `_transfersList` (that
     list is channel-filtered and dismissal-filtered — pruning against it would
     delete every stored id and resurrect all dismissed transfers next refresh).
   - `new FileTransferItemViewModel(...)` call (~L1576): pass `model.LocalRootPath`,
     `onDismiss: DismissTransferAsync`, `onOpenFolder: OpenTransferFolderAsync`,
     `onReveal: RevealTransferAsync`.
   - Extract the `HasActiveTransfers`/`TransfersSummaryText` update into a shared
     private `UpdateTransfersSummary()` (Ticket 5's summary logic lives in it).
   - New methods:
     `DismissTransferAsync(id)` → `await _transferDismissal.DismissAsync(id)`;
     then `lock (_transfersLock)` find/remove/`Dispose()` the item in
     `_transfersList` and call `UpdateTransfersSummary()` (sets
     `HasActiveTransfers` + summary) — otherwise dismissing the last transfer
     leaves an empty header bar until the next refresh.
     `OpenTransferFolderAsync(id)` → find item, `_launcher.OpenDirectoryAsync(item.LocalRootPath!.Value)` if `HasLocalOutput`.
     `RevealTransferAsync(id)` → `_launcher.RevealInFileManagerAsync(item.LocalRootPath!.Value)`; on `false` toast
     `"Transfer output no longer exists on disk"` (pattern: `_toastService.Show(..., ToastKind.Warning)`).
   - Auto-expand hooks for Ticket 5 live here too.

6. `Features/Chats/Views/ChatView.axaml` (~L186-229) — replace the button cluster:
   - keep `[Accept]`/`[Decline]` labeled (`accent`/`subtle`, `IsPendingConsent`);
   - `IsInFlight`: `icon compact` pause (`NerdIcon Pause` — add `Pause = 0xF03E4`,
     verified) + `icon compact destructive` cancel (`GlyphType="Close"`);
   - `IsPaused`: `icon compact` resume (`Play = 0xF040A`, verified) + destructive cancel;
   - `IsSeeding`: keep labeled `Stop Seeding` (`subtle`);
   - `IsCompleted` + `HasLocalOutput`: `icon compact` open-folder
     (`FolderOpen = 0xF0770`, verified; ToolTip "Open folder") + `icon compact`
     reveal (`Eye = 0xF0208`, verified; ToolTip "Show in file manager") +
     `icon compact destructive` dismiss (`GlyphType="Close"`, ToolTip "Dismiss");
   - `IsFailed || IsCancelled`: destructive dismiss only.
   - `ProgressBar` (~L231) and the peers/`PeersText` line: add
     `IsVisible="{Binding ShowProgress}"` where `ShowProgress` is a new item-VM
     bool: `!IsCompleted && !IsPendingConsent` (ProgressBar currently binds
     `!IsPendingConsent`).

7. `Percolator.Desktop.Tests` — update `ChatViewModel` ctor call sites/fakes for
   the new `ILauncherService` + `ITransferDismissalService` params (also touched
   by Ticket 6 — land ctor changes in one pass).

**Done when.** Completed rows show folder/reveal/dismiss (no progress bar);
dismissed transfers never reappear across chat switches or app restarts; launch
failures toast instead of throwing; no file-execution path exists in the UI.

---

## Ticket 5 — Collapsible file-transfer strip

**Goal.** Slim header bar (chevron + summary) is the only chrome when transfers
exist; list collapses; expanded list height-capped.

**Depends on:** Ticket 4 (shares `RefreshTransfersAsync` + the strip XAML).

**Files & changes.**

1. `Features/Chats/Views/ChatView.axaml` (~L146-256) — restructure the strip:
   outer `Border` keeps `IsVisible="{Binding HasActiveTransfers}"`; inside, a Grid
   `RowDefinitions="Auto,Auto"`:
   - Row 0: `ToggleButton` `Classes="section-toggle"`, `Padding="6,4"`,
     `IsChecked="{Binding IsTransfersExpanded, Mode=TwoWay}"`, containing a
     horizontal `StackPanel`: `NerdIcon GlyphType="ChevronDown"` rotated -90° when
     collapsed (`<RotateTransform Angle="{Binding IsTransfersExpanded, Converter=...}")`
     — or simplest: `Classes.expanded` style flips `RenderTransform`/`RenderTransformOrigin`.
     + `TextBlock Text="{Binding TransfersSummaryText}"` FontSize 11 secondary.
   - Row 1: `ScrollViewer MaxHeight="220" VerticalScrollBarVisibility="Auto"
     IsVisible="{Binding IsTransfersExpanded}"` wrapping the existing
     `ItemsControl` (template unchanged).

2. `Features/Chats/ViewModels/ChatViewModel.cs`:
   - `[ObservableProperty] private bool _isTransfersExpanded = true;`
     `[ObservableProperty] private string _transfersSummaryText = "";`
     `private bool _transfersExpansionInitialized;`
   - `UpdateTransfersSummary()` (shared with Ticket 4's dismiss path) sets
     `HasActiveTransfers` and `TransfersSummaryText` —
     count `n` = `_transfersList.Count`; label `n == 1 ? "1 transfer" : $"{n} transfers"`;
     `var bps = relevant.Where(m => m.Status == InFlight).Sum(m => m.DownloadSpeed.BytesPerSecond)`;
     `bps > 0 → label + $" · {FileTransferItemViewModel.FormatBytes((long)bps)}/s"`;
     else if all items `IsCompleted` → `$"{n} completed"`.
   - First load only: if every relevant model is terminal
     (`Completed/Failed/Cancelled`), set `IsTransfersExpanded = false` and mark
     `_transfersExpansionInitialized` (guard so it runs once per VM instance).
   - Auto-expand (`IsTransfersExpanded = true`) when a `newItem` is added or any
     item is `IsPendingConsent`.

**Done when.** Strip collapses/expands via the header chevron; header hidden with
zero transfers; >3 transfers scroll inside the cap; a chat opened with only
completed transfers starts collapsed; new/consenting transfers re-expand it.

---

## Ticket 6 — Remove the disappearing-timer chip from the chat header

**Goal.** Remove the `⏱` chip and the now-dead timer plumbing in `ChatViewModel`.
(Trade-off accepted: per-message bubbles still show expiry, e.g. "27d"; empty
conversations show nothing until the inspector is opened.)

**Files & changes.**

1. `Features/Chats/Views/ChatView.axaml` — delete the timer `StackPanel` (L57-67).
2. `Features/Chats/ViewModels/ChatViewModel.cs` — delete:
   - `_isExpiringMessagesEnabled`, `_expiringTimerLabel` props (~L185 area),
   - `RefreshDisappearingTimerAsync` (~L1158) + its call at ~L423,
   - `ApplyDisappearingTimer` (~L1185) and `FormatTimerLabel` (~L1191),
   - the `ChannelDisappearingTimerChangedEvent` subscription block (~L347-357,
     including the "A3" comment),
   - fields + ctor params `IGroupProfileQueryService _groupProfileQuery` (L81/262)
     and `IInspectorActionService _inspectorActions` (L85/266) — they are used
     ONLY by the removed code (verified: no other references).
3. `Percolator.Desktop.Tests` — update `ChatViewModel` ctor call sites/mocks that
   passed those two services.
4. `shell-flow.md` (~L72) — drop "disappearing message timer indicator" from the
   header description.

**Done when.** Header shows avatar + title + Introduce + inspector toggle only;
`IGroupProfileQueryService`/`IInspectorActionService` no longer injected into
`ChatViewModel`; tests compile/pass.

---

## Ticket 7 — Transfers tab for simulated personas

**Goal.** Give each sim persona a dedicated "Transfers" tab listing
`GetFileTransfersAsync()` with live progress and per-state actions; plus an
optional auto-accept toggle. (Decided: dedicated tab, not a conversations strip.)

**Files & changes.**

1. `Platform/ISimulatorFilePickerService.cs` — add
   `Task<string?> PickFolderAsync(string title);`. Impl in
   `AvaloniaSimulatorFilePickerService.cs` — mirror `PickOpenFileAsync` but call
   `storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title })`
   and return `folders[0].Path.LocalPath` (pattern exists in desktop's
   `AvaloniaFilePickerService`).

2. New `Features/PersonaInspector/PersonaTransfersTabViewModel.cs` — mirror
   `PersonaInboundRequestsTabViewModel` structure (ctor takes
   `IPersonaNodeFacade facade` + `ISimulatorFilePickerService filePicker`):
   - `ObservableCollection<TransferRowModel> Transfers` — a flat record mapping
     `TransferSessionReadModel` (SessionId, RootName.Value, Status,
     DownloadedBytes.Bytes/TotalBytes.Bytes, DownloadSpeed.BytesPerSecond,
     ConnectedPeers.Count, LocalRootPath?.Value).
   - `RefreshTransfersCommand`: `GetFileTransfersAsync()` → diff into
     `Transfers` (keyed by SessionId, update in place like desktop's refresh).
   - Polling: `Observable.Interval(TimeSpan.FromSeconds(1))`
     `.ObserveOnCurrentSynchronizationContext()` (all `Transfers` mutations happen
     on the UI thread) `.Where(_ => IsPollingActive)`
     `.SubscribeAwait(async (_, ct) => await RefreshTransfersAsync(ct),
     AwaitOperation.Drop)` — `Drop` skips a tick while a refresh is still running
     so polls can't overlap. `IsPollingActive` defaults `true` (the VM lives for
     the inspector's lifetime; a dev tool polling at 1 Hz is fine — optionally
     gate on `Transfers.Count > 0`).
   - Per-row commands → facade:
     `AcceptAsync(row)` → `_filePicker.PickFolderAsync("Select Destination Folder")`
     then `_facade.AcceptFileTransferAsync(row.SessionId, RootDirectoryPath.Parse(path))`;
     `PauseAsync`/`ResumeAsync` → `Pause/ResumeFileTransferAsync`;
     `CancelAsync` → `CancelFileTransferAsync(id, TransferTerminationReason.ReceiverCancelled)`;
     `StopSeedingAsync` → facade same-name.
     Errors → `ErrorMessage` property like the other tabs.
   - `[ObservableProperty] private bool _autoAccept;` +
     `partial void OnAutoAcceptChanged(bool v)` — when true, on each refresh any
     row in `PendingConsent` is auto-accepted to `_autoAcceptFolder` (a
     `[ObservableProperty] string?` set via a "Choose folder…" `PickFolderAsync`
     button; auto-accept only when folder is set).
     Guard with `private readonly HashSet<TransferSessionId> _autoAcceptedIds` —
     add the id before awaiting the accept so a 1s tick can't fire a second
     `AcceptFileTransferAsync` while the first is still transitioning out of
     `PendingConsent`; remove the id on accept failure so the next tick retries.
   - Visibility bools per row: `IsPendingConsent/IsInFlight/IsPaused/IsSeeding`
     (same switch as `FileTransferItemViewModel.UpdateState`).

3. New `Features/PersonaInspector/PersonaTransfersTabView.axaml(.cs)` — copy the
   Inbound Requests tab's shell: header row (title + ↻ `RefreshTransfersCommand`),
   `ItemsControl` of card rows (name, status badge, progress `ProgressBar`, peers
   text, state-dependent buttons), `ErrorMessage` TextBlock, empty state
   ("No active transfers"), and an "Auto-accept incoming to: [folder]" row.

4. `Features/PersonaInspector/PersonaInspectorView.axaml` — insert a
   `<TabItem Header="📦 Transfers">` between "Inbound Requests" and "Crypto"
   mirroring the existing `ContentControl`/`DataTemplate` pattern (L134-153);
   `PersonaInspectorViewModel` — add `public PersonaTransfersTabViewModel TransfersTab { get; }`
   + `TransfersTab = new PersonaTransfersTabViewModel(_facade, _filePicker);` (~L76),
   **and** add `TransfersTab.Dispose();` to `DisposeCore()` (~L201-207) alongside
   the other tab disposals — otherwise each persona switch leaks the 1s timer.

**Done when.** A desktop-initiated transfer to a sim persona appears in the tab
within ~1s; Accept writes bytes to the chosen folder; Pause/Resume/Cancel/Stop
Seeding drive `GetFileTransfersAsync` state; auto-accept works without clicks.

---

## Ticket 8 — Introduce feature in the simulator

**Goal.** Sim personas can initiate an introduction from the conversations tab
and respond to inbound introduction consents in the Inbound Requests tab
(decided: third section, not a conversation banner).

**Files & changes.**

1. `Features/Nodes/IPersonaNodeFacade.cs`:
   - Change `IntroducePeersAsync(channelId, peerA, peerB)` →
     `Task<DomainResult> IntroducePeerAsync(ChannelId channelId, PublicIdentityId candidatePeerId, string? note = null, CancellationToken ct = default)`
     (`peerA` is unused today; zero other callers — safe rename).
   - Add `Task<IReadOnlyList<IntroductionConsentReadModel>> GetPendingIntroductionConsentsAsync(CancellationToken ct = default);`

2. `Features/Nodes/NodeModels.cs` — add:
   `public sealed record IntroductionConsentReadModel(IntroductionConsentId RequestId, ChannelId ChannelId, PublicIdentityId RemotePeerId, PublicIdentityId CandidatePeerId, string CandidateDisplayName, string? Note, DateTimeOffset CreatedAtUtc);`

3. `Features/Nodes/PersonaNodeFacade.cs`:
   - `IntroducePeerAsync` — keep existing body (~L1054) but take
     `candidatePeerId` + `note`, pass `note` into `RequestIntroductionConsentCommand`
     (it supports `Note` — `IntroductionCommands.cs`).
   - `GetPendingIntroductionConsentsAsync` — `ExecuteScopedAsync(ports => ports.Resolve<IPeerIntroductionConsentRepository>().GetPendingInboundRequestsAsync(PublicIdentityId, ct))`, map each `PeerIntroductionConsent` to the read model.

4. `Features/PersonaInspector/PersonaInboundRequestsTabViewModel.cs`:
   - `ObservableCollection<IntroductionConsentReadModel> Introductions`;
   - add `PersonaIntroductionConsentRequestedEvent` and
     `PersonaIntroductionConsentResolvedEvent` to the tab's own `.Where(...)`
     event filter in its ctor. Note on routing: `PersonaInspectorViewModel`
     (~L88-93) also listens to `_facade.Events` but only forwards
     `PersonaInboundRequestReceived/Resolved` (handshake) events — introduction
     events reach the tab solely through its own subscription, so extend only the
     tab filter (no parent change, no double-refresh);
   - populate in `RefreshRequestsAsync` from the new facade query;
   - `AllowIntroductionCommand`/`DeclineIntroductionCommand(row)` →
     `_facade.RespondToIntroductionConsentAsync(row.RequestId, accept)` then refresh;
   - include `Introductions.Count` in `HasAnyPendingRequests`.

5. `Features/PersonaInspector/PersonaInboundRequestsTabView.axaml` — third card
   section below "PENDING GROUP INVITES" (copy its `Border` + `ItemsControl`
   block ~L128-179): header `"PENDING PEER INTRODUCTIONS"`; row shows
   `{RemotePeerId}` as requester, `CandidateDisplayName`, `Note`, `CreatedAtUtc`;
   buttons `✓ Allow` / `✕ Decline` bound to the new commands.

6. `Features/PersonaInspector/PersonaConversationsTabView(.axaml/.cs)` —
   add a "🤝 Introduce" `Button` in the composer top-controls row (next to
   "📎 Attach File", ~L191), `IsVisible="{Binding SelectedConversation, Converter={x:Static ObjectConverters.IsNotNull}}"`
   gated further on `!SelectedConversation.IsGroup` (bind `IsVisible` to a new
   `IsDirectConversationSelected` bool set in `OnSelectedConversationChanged`).
   `Button.Flyout` (pattern from desktop `ChatView.axaml` L76-103): `ComboBox`
   of candidate contacts — `Conversations.Where(c => !c.IsGroup && c.RemotePeerId is not null && c.RemotePeerId != SelectedConversation.RemotePeerId)`
   (`ConversationSummaryReadModel` already carries `RemotePeerId`) — a `TextBox`
   for the optional note, and a "Send Introduction" button →
   `_facade.IntroducePeerAsync(SelectedConversation.ChannelId, candidate.RemotePeerId.Value, note)`.

7. Optional: `Features/Scenarios/Model/ScenarioStepDefinition.cs` + runner —
   `IntroducePeer`/`RespondToIntroduction` step types (only if regression
   coverage is wanted now; not required for the UI).

**Done when.** Desktop introduces contact C to sim persona S → S sees a
`PENDING PEER INTRODUCTIONS` row → Allow → consent resolves and the forwarded
card reaches C's channel; initiating an intro from S reaches a desktop peer as a
pending consent.

---

## Ticket 9 — Fix `NerdGlyph.AccountGroup` + distinct create-group icon (bug)

**Files & changes.**

1. `Common/Controls/NerdGlyph.cs`:
   `AccountGroup = 0xF0009` → `AccountGroup = 0xF0849` (verified; 0xF0009 is
   md-account, not the group glyph);
   add `AccountMultiplePlus = 0xF0010, // md-account_multiple_plus` (verified).
2. `Features/Chats/Views/ChatsSidebarView.axaml` (~L91-97) — "Create group"
   button: `GlyphType="AccountGroup"` → `GlyphType="AccountMultiplePlus"`.
   Keep the filter toggle and row badge on `AccountGroup` (now rendering the real
   group glyph).

**Done when.** Groups filter, group badge, and create-group all show proper
group glyphs; create-group is visually distinct (plus variant).

---

## Ticket 10 — Left-rail button sizing & borders (bug)

**Files & changes.**

1. `Features/Transports/Views/TransportsSidebarView.axaml` (~L199-225):
   - Add Connection button → `Classes="icon rail"`; remove `MinWidth/MinHeight`.
   - Pending Requests button → `Classes="icon rail"`; remove `MinWidth/MinHeight`;
     shrink the badge `Grid` to `Width="24" Height="24"` (icon area, not 40×40)
     keeping `FASymbolIcon Symbol="People" FontSize="20"` + the 10px `Ellipse`
     badge at `Margin="0,0,0,0"` (adjust to `HorizontalAlignment="Right"`,
     `VerticalAlignment="Top"`).
   - Apply `icon`/`icon rail` to the other `shell-icon` rail buttons in this
     file (L17, L101, and the row-4 avatar host at L226+ if it uses shell-icon —
     `rail-avatar` stays as-is; it's avatar chrome, not an icon button).

**Done when.** Both rail buttons measure 44×44; no grey outlines; the pending
badge still renders.

---

## Ticket 11 — Sidebar relay header truncation (bug/UX)

**Current state.** `ChatsSidebarViewModel.UpdateHeaderTitle` (~L433-451):
`HeaderTitle = relay.DisplayName` where `RelayStateService` falls back to
`endpoint.ToString()` (`percolator://host:port`) — the scheme eats the 240px
sidebar and ellipsizes to `percolator:…`.

**Files & changes.**

1. `Features/Transports/Services/RelayStateService.cs` (~the `displayName:`
   fallback line) — replace `endpoint.ToString()` with `endpoint.HostPort`
   (`RelayEndpoint.HostPort` exists — used by the inspector's
   `EndpointHostPort`). This fixes the fallback everywhere the alias is missing.
2. `Features/Chats/Views/ChatsSidebarView.axaml` (~L24-27) — title TextBlock:
   `SubtitleTextBlockStyle` → `BodyStrongTextBlockStyle`; add
   `ToolTip.Tip="{Binding HeaderTitle}"`.

**Done when.** Alias-less relays show `host:port` (not the scheme) in the sidebar
header; hover shows the full display name.

---

## Ticket 12 — Replace color emojis in chrome with monochrome icons

**Files & changes** (all codepoints verified):

1. `Common/Controls/NerdGlyph.cs` — add:
   `PackageVariant = 0xF03D7, // md-package_variant`,
   `Sprout = 0xF0E5F, // md-sprout`,
   `EmoticonOutline = 0xF01F2, // md-emoticon_outline`,
   `Plus = 0xF0415, // md-plus`,
   `Attachment = 0xF0064, // md-attachment`,
   `Handshake = 0xF1218, // md-handshake`.
2. `Features/Chats/Views/ChatView.axaml`:
   - Introduce button (L70) `Content="🤝 Introduce"` →
     `StackPanel`: `NerdIcon GlyphType="Handshake" FontSize="14"` +
     `TextBlock "Introduce"`.
   - Pending-introduction banner `🤝` (L126) → `NerdIcon GlyphType="Handshake" FontSize="14"`.
   - Transfer card `📦` (L164) → `NerdIcon GlyphType="PackageVariant" FontSize="14"`;
     `🌱 Seeding` (L181) → `Sprout` + `TextBlock "Seeding"` (keep the pill).
   - Remove the `⏱` chip entirely — covered by Ticket 6.
3. `Features/Chats/Controls/ChatComposer.axaml`:
   - `EmojiButton` `<TextBlock Text="😊"/>` (L231) →
     `NerdIcon GlyphType="EmoticonOutline" FontSize="14"`;
   - attach `+` glyph (L199) → `NerdIcon GlyphType="Plus" FontSize="16"`;
   - attachment-chip `📎` (L165) → `NerdIcon GlyphType="Attachment" FontSize="12"`;
   - drag-drop overlay `📎` (L265) → `NerdIcon GlyphType="Attachment" FontSize="22"`.

**Done when.** No color emoji in shell chrome (message content/reactions are
unaffected); all icons are `NerdIcon`/`FASymbolIcon`.

---

## Ticket 13 — `Button.conversation-row` border removal (polish)

**Files & changes.**

1. `Common/Styles/CustomStyles.axaml` (~L47 `Button.conversation-row`) — add:
   `<Setter Property="BorderThickness" Value="0" />` and
   `<Setter Property="BorderBrush" Value="Transparent" />`.
   Hover/pressed/selected subtle fills already carry the affordance.

**Done when.** Conversation rows render without the 1px box/doubled seams.

---

## Cross-cutting notes

- Files carry "SPECIFICATION GOVERNANCE" headers — update `spec/View.spec.md`,
  `spec/ViewModel.spec.md`, and `spec/Style.spec.md` alongside their views/VMs.
- `shell-flow.md` mentions the epoch badge (~L117), header timer (~L72), and the
  transfers strip (~L81/L110) — keep it in sync (tickets 3, 5, 6).
- Every new `NerdGlyph` codepoint has been verified against the bundled font's
  cmap (including `ArrowUp`/`ArrowDown`/`Attachment`).

## Suggested test coverage (behavioral, low-brittle)

| Area | Case | Observable assertion |
| :--- | :--- | :--- |
| Invite-as-admin | Crown command | Action service receives `ChannelRole.Admin`; candidate removed + success toast on success; `ErrorMessage` on failure; `IsInviteBusy` blocks re-entry |
| Transfer item | State → controls | `CanDismiss`/`HasLocalOutput` only for non-seeding terminal states; `ShowProgress` false when completed |
| Dismissal | Persist + prune | Dismissed id survives a fresh VM/session; pruned ids disappear from the stored setting |
| Transfers strip | Collapse lifecycle | Starts collapsed when all-terminal; expands on new/pending; summary text correct for 0-speed and completed-only |
| Launcher | Reveal | False for missing/unsafe paths; `explorer.exe /select,` argument list on Windows |
| ChatViewModel | Timer removal | No `IsExpiringMessagesEnabled`/`ExpiringTimerLabel` members; unused deps dropped |
| Simulator transfers | Accept flow | Folder picker → `AcceptFileTransferAsync` with chosen path; polling refreshes rows; auto-accept honors folder gate |
| Simulator intro | Consent round-trip | Pending consent appears on `PersonaIntroductionConsentRequestedEvent`; Allow/Decline resolves and removes it |
