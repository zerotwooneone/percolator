# Blob Fix — Attachment Cards, Filenames & Save-As Plan

This application is strictly controlled by the QMS system found in
`/source/Percolator.Desktop/spec` (`Style.spec.md`, `ViewModel.spec.md`,
`CodeBehind.spec.md`).

Scope: fix contrast/interaction violations on chat attachment and sub-card
surfaces, restore privacy-preserving display labels and collision-resistant
download filenames for stripped media attachments, route downloads through the
native Save-As dialog, and close an inbound filename-sanitization gap found
during review.

References: `Style.spec.md` ([STYLE-002], [STYLE-004], [STYLE-005],
[STYLE-007], [STYLE-008]), [HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK].

**Status: complete.** All six tickets landed on `blob-fix` (commits
`c7d712e0`, `4d81125a`, `33f7647e`, `2cd02adc`, `c14153ab`, `0eee5e30`);
Desktop tests green on both TFMs, Apps.Chat 274/274. Outstanding: manual
Light/Dark visual pass on the restyled cards (selector misses no-op
silently, so hover/press needs eyes).

---

## Resolved decisions (review clarifications)

- **Card label vs. Save-As name** (Ticket 2): the attachment card shows a
  human-readable **type label** when `Attachment.FileName` is stripped —
  `Image (PNG)`, `Video (MP4)`, `Audio (MP3)`, `Document (PDF)` — while the
  Save-As dialog is pre-populated with the generated
  `percolator-YYYY-MM-DD-HHMMSS-<blobhex>.<ext>` filename. Documents keep
  their sanitized original filename in both places.
- **Filename timestamp**: use the **message's `TimestampUtc`** (Signal-style:
  deterministic, reflects when the content arrived), converted to local time
  for display familiarity. The value is **passed in** to the name generator —
  never `DateTimeOffset.Now` inside a model getter. Implemented as a pure
  static helper so tests can pin the timestamp exactly.
- **Inline / cached attachments**: the action label becomes context-aware
  (`Save` when the blob is inline or `IBlobStorageService.IsCachedLocally`,
  `Download` when it requires a network fetch). This also fixes the current
  bug where `IsVisible="{Binding RequiresDownload}"` hides the label entirely
  on inline attachments even though clicking still saves. **Threading rule:**
  `BlobStorageService.IsCachedLocally` is sync-over-async
  (`_localChunkStore.HasBlobAsync(...).GetAwaiter().GetResult()` —
  BlobStorageService.cs ~L273) and `new ChatAttachmentModel(a)` is built
  inside `MergeReadModelsLocked` under `lock` on the UI thread
  (ChatViewModel.cs ~L638-641) — so the cache flag MUST be computed during
  the background `OffUiThread.RunAsync` read-model load and passed in as a
  `bool isCachedLocally` ctor arg, never queried in the UI-thread `Select`.
  Since `ChatAttachmentModel` is an immutable `sealed record`, a successful
  remote download must rebuild/refresh that message's attachment models so
  the label flips `Download` → `Save`.
- **Ticket 5**: resolved — text-only secondary actions adopt standard
  FluentAvalonia secondary button chrome (default Button fill + hairline
  border); `Classes="subtle"` is reserved for icon-only toolbar buttons.
  Kept as a low-priority sweep in this plan.

---

## Ticket 1: Fix Attachment Card Contrast, Clickable Button Affordance, and Hover/Press States

**Priority:** High

**Files:**
- `source/Percolator.Desktop/Features/Chats/Themes/ChatMessageBubble.axaml`
  (all styles — bubble-scoped classes live here, NOT `CustomStyles.axaml`,
  per [STYLE-008] class-scoping + ControlTheme co-location)

**Reference:** Style.spec.md ([STYLE-002], [STYLE-004], [STYLE-005],
[STYLE-007], [STYLE-008])

**Problem:**
- On outgoing bubbles (`AccentFillColorDefaultBrush`), the attachment card
  uses `<Button Classes="plain" Background="{DynamicResource SubtleFillColorSecondaryBrush}">`
  (ChatMessageBubble.axaml ~L138-146). FluentAvalonia's Button theme overrides
  inherited `TextOnAccentFillColorPrimaryBrush` with light `ButtonForeground`,
  producing washed-out light text on a bright accent bubble.
- Inline `Background` sets a LocalValue (Priority 2), permanently masking
  `:pointerover` and `:pressed` triggers (Priority 3) in violation of
  [STYLE-002].
- No border, cursor affordance, or distinct download action styling makes the
  card look non-interactive.

**Selector correctness note (review fix):** the attachment `<Button>` lives
inside `ItemsControl#PART_Attachments`'s `<DataTemplate>`, not as a direct
template part. `/template/` only crosses `ChatMessageBubble`'s own template
boundary, so `^:outgoing /template/ Button.AttachmentCard` silently never
matches. Target it as a **descendant through the ItemsControl** and run
pseudo-state on the button itself:

```
^:incoming /template/ ItemsControl#PART_Attachments Button.AttachmentCard
^:outgoing /template/ ItemsControl#PART_Attachments Button.AttachmentCard
^:incoming /template/ ItemsControl#PART_Attachments Button.AttachmentCard:pointerover /template/ ContentPresenter
^:outgoing /template/ ItemsControl#PART_Attachments Button.AttachmentCard:pointerover /template/ ContentPresenter
... same for :pressed ...
```

(Verify in the running app that hover/press actually flips — a silent
selector miss is the known [STYLE-004] trap.)

**Scope & Requirements:**
- Give the attachment `<Button>` a scoped class (e.g.
  `Classes="plain AttachmentCard"`) and remove its inline
  `Background`/`CornerRadius`-visual properties; move all surface styling
  into `:incoming` / `:outgoing` style rules in the
  `ChatMessageBubble` ControlTheme using FluentAvalonia dynamic theme
  brushes only (no hardcoded hex).
- Ensure high-contrast foregrounds for filename, file size, and action label
  on both `:incoming` and `:outgoing` bubbles in Light and Dark themes
  (outgoing inherits `TextOnAccentFillColorPrimaryBrush` — the style must set
  `TextElement.Foreground` on the button/card so the Button theme's
  `ButtonForeground` doesn't wash it out).
- Add visible surface separation (background + 1px border),
  `Cursor="Hand"`, and working `:pointerover` / `:pressed` transitions
  targeting `/template/ ContentPresenter`.
- Give the action affordance a clear pill visual with a download/save icon.
  **Use `ui:FASymbolIcon`** (`Symbol="Download"` / `Symbol="Save"` — both
  exist in the WinUI-mirrored `FASymbol` enum, E896/E74E) — already used in
  `PendingRequestsPanelView.axaml`, `ShareInvitationDialog.axaml`,
  `ChatsSidebarView.axaml`, `ChatView.axaml`, `TransportsSidebarView.axaml`.
  `ChatMessageBubble.axaml` does NOT currently declare
  `xmlns:ui="using:FluentAvalonia.UI.Controls"` — add it.
  Do NOT reference `NerdIcon` `DownloadOutline`/`ContentSaveOutline` — those
  `NerdGlyph` members don't exist (NerdGlyph.cs enum is FiraCode-cmap-verified;
  adding new members requires verified codepoints — see Ticket 6). Bind the
  label text to the context-aware action (see Resolved decisions:
  `Download` vs `Save`).

**Acceptance Criteria:**
- Attachment card text, size, and action pill are crisp and readable in both
  Dark and Light themes on both incoming and outgoing bubbles.
- Hovering and pressing the card visibly changes its surface state (verified
  visually — selector miss must not silently no-op).
- Zero inline `Background`/`Foreground`/`BorderBrush` attributes on the
  attachment button ([STYLE-002]).

---

## Ticket 2: Privacy-Preserving Attachment Display Labels, Collision-Resistant Filenames & Inbound Filename Sanitization

**Priority:** High

**Files:**
- `source/Percolator.Desktop/Features/Chats/Models/ChatMessageAuxModels.cs`
- `source/Percolator.Apps.Chat/Features/Media/ChatMediaService.cs`
  (harden `SanitizeMediaFileName` in place — shared by outbound + inbound;
  preserve the media-stripping behavior)
- `source/Percolator.Apps.Chat/Ingress/ChatPayloadHandler.cs`
  (`StripBlockedAttachmentReferencesAsync` — call the shared sanitizer)
- `source/Percolator.Desktop/Features/Chats/ViewModels/ChatViewModel.cs`
  (attachment-model construction site ~L638-641: `isCachedLocally` +
  timestamp wiring; post-download model refresh)
- New/updated unit tests in `Percolator.Desktop.Tests` (fixtures that build
  `ChatAttachmentModel` — e.g. `ChatTranscriptScrollEngineTests.cs` ~L364)
  and `Percolator.Apps.Chat.Tests`

**Problem:**
- `ChatMediaService.SanitizeMediaFileName` intentionally strips `FileName` to
  null for `image/*`, `video/*`, and `audio/*` payloads to protect privacy
  (preventing camera timestamp/device leaks).
- When `Attachment.FileName` is null, `ChatAttachmentModel.FileName` falls
  back to bare `"attachment"` with no extension, even though
  `Attachment.ContentType` and `Attachment.BlobId` are known to both sender
  and receiver. Saving multiple media attachments collides on `"attachment"`
  and produces extensionless files.
- **Security gap (found in review):** only the outbound path
  (`ChatMediaService`, lines ~68/125) calls `SanitizeMediaFileName`. Inbound
  `ChatPayloadHandler.StripBlockedAttachmentReferencesAsync`
  (ChatPayloadHandler.cs ~L476-519) only strips SSRF-blocked blob references —
  `Attachment.FileName` passes through unvalidated. A malicious peer can send
  `FileName = "../../evil.exe"`, `""` (empty string — not caught by `??`),
  whitespace, control characters, or Windows reserved names (`CON`, `NUL`,
  trailing dots/spaces). It flows into `Path.Combine(folder, FileName)`
  (ChatViewModel.cs ~L1408 — path traversal sink) and into dialog titles.

**Scope & Requirements:**
- **Harden `ChatMediaService.SanitizeMediaFileName` in place** (review fix —
  don't leave it "reference only"): today it only does `Replace('\\','/')` +
  `Path.GetFileName` + `IsNullOrWhiteSpace` (~L41-43) and misses control
  characters, `:`, Windows reserved device names (`CON`, `NUL`,
  `COM1`–`COM9`, `LPT1`–`LPT9` — including with extensions like `CON.txt`),
  and trailing dots/spaces. Keep the existing `image/*`/`video/*`/`audio/*`
  strip-to-null behavior, then call that **single shared method** from both
  the outbound paths (ChatMediaService ~L68/~L125) and inbound
  `ChatPayloadHandler.StripBlockedAttachmentReferencesAsync` (~L476-519).
- **Inbound sanitization:** apply the hardened sanitizer on ingress in
  `StripBlockedAttachmentReferencesAsync` (null result → treat as stripped;
  the model's generated-name path handles it), and defensively re-validate in
  `ChatAttachmentModel` before any value reaches `SuggestedFileName` /
  `Path.Combine` / the OS dialog.
- Add a deterministic MIME-to-extension mapper covering common media and
  document types (`image/png` → `.png`, `image/jpeg` → `.jpg`,
  `image/webp` → `.webp`, `image/gif` → `.gif`, `image/svg+xml` → `.svg`,
  `video/mp4` → `.mp4`, `video/webm` → `.webm`, `audio/mpeg` → `.mp3`,
  `audio/wav` → `.wav`, `audio/ogg` → `.ogg`, `application/pdf` → `.pdf`,
  `application/zip` → `.zip`, `text/plain` → `.txt`, fallback `.bin`).
- Expose distinct members on `ChatAttachmentModel` (or a dedicated pure
  helper it delegates to):
  - **Display name** (bubble UI): sanitized `Attachment.FileName` when
    present; otherwise the type label (`Image (PNG)`, `Video (MP4)`,
    `Audio (MP3)`, `Document (PDF)`, generic fallback `File`).
  - **Suggested save filename**: sanitized `Attachment.FileName` when
    present; otherwise `percolator-YYYY-MM-DD-HHMMSS-<4-6 char BlobId hex
    prefix>.<ext>` (e.g., `percolator-2027-01-01-144100-a3f9.png`). The hex
    prefix is `Attachment.BlobId.HexDigest[..6]` — populated for both inline
    and out-of-band attachments (`MediaAttachmentDto.FromOutOfBand` copies
    `reference.Id`), so collision-resistance holds either way.
- **Determinism (review fix):** `ChatAttachmentModel` wraps
  `MediaAttachmentDto` and has no timestamp — do NOT call
  `DateTimeOffset.Now` in a property getter (non-deterministic per read,
  untestable). Generate the suggested filename from the message's
  `TimestampUtc` (available on `ChatMessageViewModel`/`ChatMessageModel`),
  passed into a pure static helper — e.g.
  `AttachmentFileNames.SuggestSaveFileName(attachment, messageTimestampUtc)` —
  or thread it into `ChatAttachmentModel` at construction. Local-time
  formatting matches Signal's `signal-...` convention; tests pin the
  `DateTimeOffset`.
- **Wiring (review fix):** `ChatAttachmentModel` is constructed in
  `MergeReadModelsLocked` on the UI thread under `lock` (ChatViewModel.cs
  ~L638-641). `IsCachedLocally` is sync-over-async
  (`HasBlobAsync(...).GetAwaiter().GetResult()`, BlobStorageService.cs
  ~L273), so calling it inside the `Select` blocks the UI thread per
  attachment. Resolve cache flags in a background pass instead:
  `ChatReloadCoordinator` already wraps `GetMessagesAsync` in
  `OffUiThread.RunAsync` (ChatReloadCoordinator.cs) — add an
  `OffUiThread.RunAsync` step over the page's attachment `BlobId`s
  (`Dictionary<BlobId, bool>`) in every merge entry point
  (`LoadInitialMessagesAsync`/`ReloadImmediateAsync` → `OnMessagesLoaded`,
  `LoadOlderMessagesAsync` → `MergeReadModels`) and pass
  `isCachedLocally` + `TimestampUtc` into the `ChatAttachmentModel` ctor.
  After a successful remote download, refresh that message's attachment
  models so the immutable record's label flips `Download` → `Save`.
  Existing fixtures constructing `ChatAttachmentModel` (e.g.
  `ChatTranscriptScrollEngineTests.cs` ~L364) take defaulted
  `false`/pinned-timestamp args.

**Acceptance Criteria:**
- Documents retain their sanitized original filename for both display and
  download.
- Stripped media attachments never show generic "attachment" and never save
  without a file extension.
- Downloading multiple stripped media attachments from the same message or
  within the same second generates distinct filenames.
- Inbound `FileName` values containing path separators, traversal segments,
  control characters, reserved device names, or trailing dots/spaces are
  neutralized (null → generated name) before reaching any disk path or
  dialog.
- Unit tests cover MIME-to-extension mapping, null/empty `FileName`,
  document preservation, collision avoidance across distinct `BlobId`s, and
  the hostile-filename cases above.

---

## Ticket 3: Use Standard Save-As File Dialog for Attachment Downloads

**Priority:** High

**Files:**
- `source/Percolator.Desktop/Common/Services/IFilePickerService.cs`
- `source/Percolator.Desktop/Common/Services/AvaloniaFilePickerService.cs`
- `source/Percolator.Desktop/Features/Chats/ViewModels/ChatViewModel.cs`
- `source/Percolator.Desktop.Tests/Features/Chats/ChatViewModelFileTransferAndIntroTests.cs`

**Problem:**
- `HandleDownloadAttachmentAsync` calls
  `PickFolderAsync($"Save {attachment.FileName} to")`
  (ChatViewModel.cs ~L1370) and writes to
  `Path.Combine(folder, attachment.FileName)` (~L1408).
- On Windows, the folder picker is confusing for saving a single file,
  offers no filename preview/rename affordance, and silently overwrites
  existing files of the same name.

**Scope & Requirements:**
- Add `Task<string?> SaveFileAsync(string title, string suggestedFileName,
  string? defaultExtension = null, string? fileTypeLabel = null,
  CancellationToken ct = default)` to `IFilePickerService`. **[VM-002]: the
  interface stays Avalonia-free** (ViewModel.spec.md L19 — primitives and
  flat records only; `IFilePickerService` currently has zero `Avalonia.*`
  imports). Do NOT put `Avalonia.Platform.Storage.FilePickerFileType` on the
  signature — construct `FilePickerFileType` + `FilePickerFileTypes.All`
  inside `AvaloniaFilePickerService` from `defaultExtension`/`fileTypeLabel`.
  ([VM-014] / [CB-007] governance comments already cite both specs.)
- Implement it in `AvaloniaFilePickerService` via
  `StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { ... })`
  with `ShowOverwritePrompt = true`, returning `file.TryGetLocalPath()`.
- **Avalonia details (review fix):** `DefaultExtension` takes the extension
  **without** a leading dot (`"png"`, not `".png"`), and
  `FileTypeChoices` must be populated (a `FilePickerFileType` built from
  `fileTypeLabel` + `defaultExtension`, plus `FilePickerFileTypes.All`) —
  otherwise the Windows "Save as type:" dropdown is blank and the OS may
  not append the extension when the user renames.
- Update `HandleDownloadAttachmentAsync` to call `SaveFileAsync` using the
  attachment's suggested filename + extension from Ticket 2, and write
  directly to the returned file path (no `Path.Combine` — removes the
  traversal sink entirely).
- Preserve the existing unlinked-relay IP-disclosure consent prompt
  ([HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK]) — it currently fires **before** the
  picker opens (~L1356-1368); keep that order, and keep disk I/O off the UI
  thread (`OffUiThread.RunAsync`). **Exception:** skip the prompt when the
  blob is already cached locally (`attachment.IsCachedLocally` from Ticket
  2) — `DownloadBlobAsync` then serves from local cache with zero network
  traffic, so no IP is disclosed and the prompt is misleading noise.

**Acceptance Criteria:**
- Clicking Download opens the native OS Save File dialog pre-populated with
  the filename and extension (user can click Save immediately or rename).
- Canceling the dialog aborts cleanly without network download or error
  toast.
- Toast notification reflects the actual saved filename
  (`Path.GetFileName(savedPath)`).
- Existing and new `ChatViewModel` tests pass against the updated
  `IFilePickerService` mock.

---

## Ticket 4: Fix Outgoing Bubble Contrast & [STYLE-002] Violations on Other Bubble Sub-Cards

**Priority:** Medium

**Files:**
- `ChatMessageBubble.axaml` (`PART_ReplyQuote`, ~L108-130)
- `ChatMessageBubble.axaml` (`PART_LinkPreview`, ~L180-202)
- `ChatMessageBubble.axaml` (`PART_FailedRow` Retry button, ~L306-313)

**Problem:**
- `PART_ReplyQuote` has the same `<Button Classes="plain">` + inline
  `Background`/`BorderBrush` bug, plus its left accent stripe
  (`BorderBrush="AccentFillColorDefaultBrush"`) and parent-author text
  (`Foreground="AccentFillColorDefaultBrush"`) render blue-on-blue on
  outgoing bubbles.
- `PART_LinkPreview` renders its canonical URL in
  `AccentTextFillColorPrimaryBrush` on top of an outgoing
  `AccentFillColorDefaultBrush` bubble (washed out), on a faint
  `SubtleFillColorSecondaryBrush` surface.
- The failed-send Retry button sets `Foreground` inline on
  `<Button Classes="plain">`, masking hover/press foreground triggers.

**Scope & Requirements:**
- Move `PART_ReplyQuote` visual styling (`Background`, `BorderBrush`,
  `Foreground`, author-header foreground) into `:incoming` / `:outgoing`
  style rules on `Button#PART_ReplyQuote` / its child TextBlocks inside the
  ControlTheme — no inline visual attributes ([STYLE-002]) — plus
  `Cursor="Hand"` and hover/press feedback via
  `... :pointerover /template/ ContentPresenter`. (`PART_ReplyQuote` IS a
  direct template part, so `^ /template/ Button#PART_ReplyQuote` works;
  only DataTemplate contents need the descendant-through-ItemsControl form.)
- Style `PART_LinkPreview` surface and URL foreground per `:incoming` /
  `:outgoing` (`TextElement.Foreground` on the Border + a specific setter
  for the URL TextBlock) so all text has accessible contrast on accent
  bubbles.
- Replace inline `Foreground` on the Retry button with a scoped class
  (e.g., `Button.RetryAction`) styled in the same ControlTheme.

**Acceptance Criteria:**
- Reply quotes, link previews, and Retry actions have clear contrast in both
  Dark and Light themes for both incoming and outgoing messages.
- Clicking/hovering `PART_ReplyQuote` and Retry shows responsive hover/press
  states.

---

## Ticket 5: Adopt Secondary Button Chrome for Text-Only Actions (was: audit `Classes="subtle"`)

**Priority:** Low — decision resolved (see Resolved decisions)

**Files:**
- `ChatView.axaml` (🤝 Introduce), #L138 (Decline), #L193-L228 (P2P transfer
  actions)
- `ChatComposer.axaml` (Cancel)
- `ChatTranscriptView.axaml` (Load older messages)
- `ProfileInspectorView.axaml` (Change avatar, Remove avatar)

**Scope & Requirements:**
- Replace `Classes="subtle"` on the listed **text-only** actions with the
  default FluentAvalonia Button (subtle fill + hairline border at rest).
- Reserve `Classes="subtle"` for icon-only toolbar buttons.

**Acceptance Criteria:**
- Consistent visual distinction between clickable text actions and static
  labels across chat header, transfer banners, and profile inspector.

---

## Ticket 6: Nerd Font Codepoint Lookup Tooling + `cmap` Guardrail Test

**Priority:** Medium (blocks any future `NerdGlyph` additions; Ticket 1
already routes around it via `FASymbolIcon`)

**Files:**
- New lookup script — `scripts/find-nerd-glyph` (**not Python**: `python`/
  `py` are absent on this machine, and fontTools would add a runtime dep —
  implement as a PowerShell script or small C# tool; repo currently has
  loose root scripts, no `scripts/` dir yet)
- New test in `source/Percolator.Desktop.Tests` (e.g.
  `Common/Controls/NerdGlyphFontCoverageTests.cs`)
- `source/Percolator.Desktop/Common/Controls/NerdGlyph.cs`
  (members added only via the verified workflow below)
- Optional: short curated reference table in `docs/` or appended to
  `Style.spec.md` — generated by the script, never hand-written

**Problem:**
- LLMs are notoriously unreliable at Nerd Font v3 codepoints — especially
  the `0xF0000`–`0xF1FFF` Material Design range, which shifted in v3 — so
  guessed members land as silent tofu-box (`□`) rendering bugs.
- `NerdGlyph.cs` already requires codepoints be "verified against
  `Assets/Fonts/FiraCodeNerdFontMono-Regular.ttf` cmap", but nothing in the
  repo makes that verification cheap or enforced — a comment-only contract.
- A static cheat sheet of ~50–100 common icons helps browsing but doesn't
  scale: the first icon outside the list gets guessed again.

**Scope & Requirements:**
- **Selection order stays per README §3.2 (~L162):** prefer FluentAvalonia
  `ui:FASymbolIcon` for universal UX actions (strongly typed, zero
  codepoint risk); reserve `NerdGlyph`/`NerdIcon` for domain-specific
  P2P/mesh/security/status glyphs.
- Add a `find-nerd-glyph <keyword>` lookup that searches the checked-in
  `.ttf`'s `cmap` + `post` glyph-name table and prints verified
  `name → codepoint` matches guaranteed present in the embedded font
  (PowerShell with an embedded TTF table reader, or a small C# tool —
  Python/fontTools is NOT available on this machine). Same tool can emit
  the optional curated reference table.
- Add a guardrail test in `Percolator.Desktop.Tests`: parse the
  `cmap` of `FiraCodeNerdFontMono-Regular.ttf` (format 4 + format 12
  subtables — MD glyphs live above BMP) and assert every `NerdGlyph` member
  resolves to a non-zero glyph ID. ~30 lines with a minimal subtable reader
  or a small font-parsing dependency; makes hallucinated codepoints fail CI.
- `NerdGlyph.cs` remains the single code source of truth; new members are
  added only with a codepoint produced by the lookup script (and thus
  covered by the test).

**Acceptance Criteria:**
- `find-nerd-glyph download` (etc.) returns verified codepoints from the
  embedded font in ~1s.
- A deliberately wrong codepoint added to `NerdGlyph` fails the new test.
- No codepoint is added to `NerdGlyph` without lookup-script + test
  coverage.

---

## Verification & QMS gates (all tickets)

- `Percolator.Desktop.Tests` — including
  `Architecture/DesktopArchitectureBoundaryTests` (IL/reflection guardrails
  for [VM-003]/[VM-006]/[VM-010]/[VM-011]: no repository/store refs on
  ViewModels, no service-locator or nullable-optional ctor deps; plus the
  XAML virtualized-list invariant). New `IFilePickerService.SaveFileAsync`
  surface and any new ctor deps must pass these.
- `Percolator.Apps.Chat.Tests` — ingress sanitization coverage for
  `StripBlockedAttachmentReferencesAsync`.
- Spec governance comments: `ChatMessageAuxModels.cs`/`IFilePickerService.cs`
  → `ViewModel.spec.md`; `AvaloniaFilePickerService.cs` →
  `CodeBehind.spec.md`; `ChatMessageBubble.axaml` → `Style.spec.md`.
- Visual check in both Light and Dark themes for every card touched
  (selectors that silently miss are the failure mode).

---

## Follow-on improvements (candidate tickets — ordered by impact)

Ranked highest-impact / closest-to-Signal-parity first. Groom into the plan
as capacity allows; none block Tickets 1-5.

1. **Inline image previews & click-to-view lightbox** — biggest deviation
   from Signal. Even inline images (≤32 KB, already in memory) and locally
   cached blobs (sender's own + already-downloaded) render only a paperclip
   card. `IBlobStorageService.IsCachedLocally` (IBlobStorageService.cs#L46)
   already powers cache-only rendering in `PeerAvatarQueryService.cs` ~L47,
   so inline/cached thumbnails are achievable with **zero passive network
   traffic**.
2. **Download/upload progress + re-entrancy guard** —
   `HandleDownloadAttachmentAsync` ignores the wired
   `IProgress<TransferProgress>` parameter on `DownloadBlobAsync`
   (IBlobStorageService.cs#L40) and has no in-flight guard: 3 clicks on a
   50 MB blob launches 3 concurrent downloads and 3 Save dialogs.
   `ChatComposerViewModel` (~L368) likewise passes no progress to
   `UploadManyAsync`. Signal shows an in-card progress ring + cancel.
3. **Post-save affordance** — after save, only a transient toast; Signal
   offers "Open" / "Show in folder".
4. **Image dimensions & EXIF orientation bug** — `StageFiles` never
   populates `Width`/`Height` on `RelayedAttachmentSource`
   (ChatComposerViewModel.cs ~L508-509) though the fields exist on both the
   source record and `MediaAttachmentDto`. Worse,
   `MediaMetadataSanitizer` strips JPEG APP1 (EXIF) **without auto-rotating
   pixels** — portrait phone photos with EXIF Orientation ≠ 1 arrive rotated
   90°/180° (Signal auto-orients before stripping).
5. **`SniffContentType` coverage gaps** — misses `.ico`, `.heic`, `.avif`,
   `.bmp`, `.mov`, `.m4a`, `.flac`, Office docs (ChatComposerViewModel.cs
   ~L876); e.g. `.ico` falls back to `application/octet-stream`.
6. **Relay blob TTL / expiry UX** — relayed blobs expire after
   `DefaultTimeToLive = 14d` (RelayedAttachmentUploadService.cs#L18); a
   404/expired download shows a generic "Could not download …" toast rather
   than "this attachment has expired on the relay".
7. **Clipboard image paste & thumbnail chips** — Signal allows Ctrl+V image
   paste and shows image thumbnails in the staged strip; the composer only
   supports picker/drag-drop and text filename chips.
8. **Legacy `AttachmentFileNames` cleanup** — `ChatMessageModel` /
   `ChatMessageViewModel` keep both `AttachmentFileNames` and `Attachments`
   (`HasAttachments` checks both — ChatMessageViewModel.cs ~L100). Derive or
   retire `AttachmentFileNames`.
