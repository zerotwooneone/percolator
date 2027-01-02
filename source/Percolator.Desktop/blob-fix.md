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

## Code review — net diff `d2207de2..HEAD` (Closer Look shortlist)

Pre-audit clean (no sleeps, service-locator, bare catches, unbounded
streams). Two candidates survived adversarial verification:

- [high] `source/Percolator.Desktop/Features/Chats/ViewModels/ChatViewModel.cs:1430` —
  TOCTOU on the consent gate (correctness|security,
  [HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK] / SYS-UNTRUSTED-ENDPOINT-CONSENT).
  `attachment.IsCachedLocally` is resolved once at merge; the blob can be
  evicted before the click (`DisappearingMessageEvictionWorker` 30s sweep,
  tombstone handling, `DeleteLocalCacheAsync`), and
  `BlobStorageService.DownloadBlobAsync` (BlobStorageService.cs:228-242)
  silently dials `RelayEndpointUri` on a cache miss — so a stale flag skips
  consent and discloses the IP to an unlinked relay. Window is bounded by
  merge/tick cadence (~30s worker-vs-tick skew, longer on stale cards).
  **Adjudicated fix (round-3 review):** re-probing once at click time still
  leaves a window while the user sits in the Save-As dialog. Two-layer fix:
  (a) re-probe `IsCachedLocally` off-UI-thread at click — uncached gets the
  consent prompt before picking a path; (b) if consent was skipped, re-check
  `IsCachedLocally` immediately before `DownloadBlobAsync` and prompt if
  evicted in the meantime. Airtight alternative (touches PluginSdk): add
  `bool AllowNetwork = true` to `BlobDownloadRequest` — cache-only calls
  return `CACHE_MISS` instead of dialing; the UI prompts before retrying
  with `AllowNetwork = true`.
  Trigger: click a "Save"-labeled card whose blob was evicted after the last
  merge → `DownloadBlobAsync` cache-miss → unlinked relay dial, no prompt.
- [spec-gap] `source/Percolator.Desktop.Tests/Features/Chats/ChatViewModelFileTransferAndIntroTests.cs:491-590` —
  new `Verify(Times.Once/Never)` calls contradict [VM-010]/[VM-011]
  ("MUST NOT assert internal mock call counts"; §2.3 orders their deletion).
  The `Times.Never` consent/network assertions have no observable-state
  equivalent. **Adjudicated fix (round-3 review): do NOT amend [VM-010]** —
  §2.2's sanctioned pattern is in-memory fakes exposing observable state
  (`fakeDialog.ShownRequests.Should().BeEmpty()`,
  `fakeBlobs.DownloadRequests.Should().BeEmpty()`), which keeps the security
  assertions and stays compliant. If migrating the whole fixture off Moq is
  too much churn for this change, keep the new tests on fakes and track the
  fixture migration separately. (168 pre-existing `Verify` calls repo-wide;
  precedent is not an exemption.)
  Check: rewrite the four new tests against fakes per [VM-010] §2.2.

- [correctness] `source/Percolator.Desktop/Features/Chats/Models/AttachmentFileNames.cs:75` —
  added back on round-3 adjudication (was overconfidently "disproven"):
  `BlobId` is `readonly record struct BlobId(string HexDigest)` with no null
  guard, so `default(BlobId).HexDigest` is `null` (malformed deserialized
  payloads, fixtures) → `hex.Length` throws NRE. One-line guard:
  `var hex = attachment.BlobId.HexDigest ?? string.Empty;`

**Disproven (checked and rejected):**
- `_pendingMerge` read-modify-write — `OnMessagesLoaded` only fires on the UI
  context; backward-page merges upsert under `_lock`, so interleaving is benign.
- `FASymbolIcon` on the action pill — inherits `TextElement.Foreground`
  (ForegroundProperty is TextElement's AddOwner), so pill fg styles apply.
- Dual cmap parsers (`find-nerd-glyph.ps1` vs test) — deliberately redundant;
  each is independently validated against the font.
- Merge-chain exception swallow — faulted antecedent can't wedge the chain;
  matches pre-existing fire-and-forget merge behavior.

**Fix-Order Summary:**
- Tier 1: the consent TOCTOU — two-layer re-probe (at click + immediately
  before fetch); airtight variant adds `AllowNetwork` to `BlobDownloadRequest`.
- Tier 2: the `BlobId.HexDigest` null guard (one line).
- Tier 3: the VM-010 spec-gap — rewrite the four new tests on in-memory
  fakes; no spec amendment.
- Human decision needed: whether to take the PluginSdk `AllowNetwork`
  change for the airtight consent fix, or stay with the two-layer re-probe.

---

## Review round 2 — independent review (all items verified, pending fix)

### Must-fix bugs

1. **Outgoing sub-cards still have contrast & pressed-state bugs**
   (`ChatMessageBubble.axaml` ~L494-L558):
   - `Button#PART_ReplyQuote` never sets `TextElement.Foreground` on the
     button — `ReplyPreview.Snippet` inherits FluentAvalonia's light
     `ButtonForeground` on the accent bubble (only the author class is styled).
   - The `:pointerover`/`:pressed` `ContentPresenter` rules set `Background`
     only; the FA Button theme flips `Foreground` to
     `ButtonForegroundPointerOver`/`ButtonForegroundPressed` → light-on-accent
     on outgoing for both `AttachmentCard` and `ReplyQuote`. Add
     `TextElement.Foreground`/`Foreground` setters to those rules.
   - `:outgoing` `AttachmentCard` still uses the ~6% `SubtleFillColorSecondaryBrush`
     wash, and `:pressed` uses `SubtleFillColorDisabledBrush` — **transparent**
     in WinUI tokens, so pressing erases the surface. Consider
     `CardBackgroundFillColorDefaultBrush` + `TextFillColorPrimaryBrush` (an
     opaque neutral card on the accent bubble) plus a visible pressed brush.
2. **Save-As forces `.bin` on documents with unmapped extensions**
   (`ChatViewModel.cs` ~L1445): `ExtensionFor(MimeType)` → `.bin` for
   `text/csv`, `application/json`, `application/octet-stream`, etc., so the
   `File (*.bin)` choice makes Windows append `.bin` over the real
   extension when the user renames. Fix: prefer
   `Path.GetExtension(attachment.SuggestedFileName)` when non-empty; fall
   back to `ExtensionFor` only when the suggested name has no extension.
3. **`ExtensionFor`/`TypeLabel` are case-sensitive and ignore MIME params**
   (`AttachmentFileNames.cs` ~L22-L60): `"IMAGE/PNG"` or
   `"text/plain; charset=utf-8"` miss the switch arms → `.bin`/`"File"`.
   Fix: normalize first — strip `;` parameters, `Trim().ToLowerInvariant()`
   (matching `MediaMetadataSanitizer.Normalize` ~L53-60).

### Minor / spec & cross-platform

4. **`[STYLE-007]` violation:** `Border.ActionPill` hardcodes
   `CornerRadius="10"` (`ChatMessageBubble.axaml` ~L156) — use
   `{StaticResource PillCornerRadius}` (exists, `Spacing.axaml:9`, = 10).
5. **Cross-platform invalid-char gap:** `ChatMediaService.cs` uses
   `Path.GetInvalidFileNameChars()`, which returns only `['\0','/']` on
   Linux/macOS — an explicit cross-platform array
   (`< > : " \ | ? *` + control chars) gives identical sanitization on all
   hosts.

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
