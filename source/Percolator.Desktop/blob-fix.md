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

**Status: tickets complete; remediation pending.** All six tickets landed
on `blob-fix` (commits `c7d712e0`, `4d81125a`, `33f7647e`, `2cd02adc`,
`c14153ab`, `0eee5e30`); Desktop tests green on both TFMs, Apps.Chat
274/274. Post-implementation review surfaced fixes R1–R7 — see
"Remaining work — consolidated, implementation-ready" below. Outstanding:
manual Light/Dark visual pass on the restyled cards (selector misses no-op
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
- Decision made: two-layer re-probe only (no `PluginSdk` change); see R1.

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

---

## Remaining work — consolidated, implementation-ready

Every item below is fully specified: file, location, exact code. No lookups or decisions needed. Order is the implementation order.

### R1. Consent-gate TOCTOU [high, HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK]

`source/Percolator.Desktop/Features/Chats/ViewModels/ChatViewModel.cs`, `HandleDownloadAttachmentAsync` (~L1425).

Verified against HEAD — actual member names are `_filePickerService`, `_blobStorage`, `_remotePeerId`, `savedPath`; the download runs inside `OffUiThread.RunAsync` and `BlobDownloadRequest` takes `(BlobReference, PublicIdentityId?)`.

Extract the existing dialog block into:

```csharp
private async Task<bool> ShowRelayConsentAsync(ChatAttachmentModel attachment, string relayEndpointUri)
{
    var result = await _dialogService.ShowAsync(new DialogRequest(
        "External Relay Attachment",
        $"Download {attachment.DisplayName} from unlinked Relay '{relayEndpointUri}'? Connecting discloses your IP address to that Relay.",
        "Download",
        "Skip")).ConfigureAwait(true);
    return result == DialogResult.Primary;
}
```

Then the handler body becomes (click-time re-probe + post-picker re-probe when consent was skipped):

```csharp
var blob = attachment.Attachment.OutOfBandReference;
var inline = attachment.Attachment.InlineBytes;
var isUnlinkedRelay = blob is not null && !string.IsNullOrEmpty(blob.RelayEndpointUri)
    && !IsLinkedRelayUri(blob.RelayEndpointUri);
var consentGranted = false;

if (isUnlinkedRelay)
{
    // Always re-probe (cheap local check) — the merge-time flag can be stale in
    // either direction (evicted since merge, or newly cached by another message).
    var cachedNow = await OffUiThread.RunCpuAsync(
            () => _blobStorage.IsCachedLocally(blob!.Id))
        .ConfigureAwait(true);
    if (!cachedNow)
    {
        consentGranted = await ShowRelayConsentAsync(attachment, blob!.RelayEndpointUri!).ConfigureAwait(true);
        if (!consentGranted) return;
    }
}

var extension = Path.GetExtension(attachment.SuggestedFileName);
if (string.IsNullOrEmpty(extension))
    extension = AttachmentFileNames.ExtensionFor(attachment.MimeType);
var savedPath = await _filePickerService.SaveFileAsync(
        $"Save {attachment.DisplayName}",
        attachment.SuggestedFileName,
        extension,
        AttachmentFileNames.TypeLabel(attachment.MimeType))
    .ConfigureAwait(true);
if (string.IsNullOrEmpty(savedPath))
    return;

try
{
    Stream content;
    if (blob is not null)
    {
        // Eviction can occur while the Save-As dialog is open; if consent was skipped
        // because the blob was cached at click time, re-verify before any fetch can dial.
        if (isUnlinkedRelay && !consentGranted)
        {
            var stillCached = await OffUiThread.RunCpuAsync(
                () => _blobStorage.IsCachedLocally(blob.Id)).ConfigureAwait(true);
            if (!stillCached)
            {
                consentGranted = await ShowRelayConsentAsync(attachment, blob.RelayEndpointUri!).ConfigureAwait(true);
                if (!consentGranted) return;
            }
        }
        var download = await OffUiThread.RunAsync(
                t => _blobStorage.DownloadBlobAsync(
                    new BlobDownloadRequest(blob, _remotePeerId), ct: t).AsTask())
            .ConfigureAwait(true);
        if (download.IsFailure)
        {
            _logger.LogWarning("Attachment download failed for {FileName}: {Error}",
                attachment.DisplayName, download.Error.Description);
            _toastService.Show($"Could not download {attachment.DisplayName}", ToastKind.Error);
            return;
        }
        content = download.Value!.ContentStream;
    }
    // ...rest unchanged: inline branch, FileStream write, Attachments IsCachedLocally
    // flip, "Saved {name}" toast, catch block, IsLinkedRelayUri helper
}
```

(Second re-probe prompts even though a path was picked — correct per adjudication; no file is written on decline since the write follows the fetch.)

### R2. `.bin` extension regression — subsumed in R1

The `extension` lines shown above ARE this fix (prefer `Path.GetExtension(attachment.SuggestedFileName)`; `ExtensionFor` is only the no-extension fallback). No separate edit.

Test: in `ChatViewModelFileTransferAndIntroTests` — document attachment `ContentType="text/csv"`, `FileName="q4-report.csv"` (mime unmapped in `ExtensionFor`) → click → `fakePicker.LastSave!.Extension.Should().Be(".csv")` and `.Label.Should().Be("File")`.

### R3. MIME normalization — `AttachmentFileNames.cs`

Add (before `ExtensionFor`, ~L22):

```csharp
private static string? NormalizeMime(string? contentType)
{
    if (string.IsNullOrWhiteSpace(contentType)) return null;
    var semi = contentType.IndexOf(';');
    var mime = (semi >= 0 ? contentType[..semi] : contentType).Trim();
    return mime.Length == 0 ? null : mime.ToLowerInvariant();
}
```

Then `ExtensionFor(string? contentType) => NormalizeMime(contentType) switch { ... }` and `TypeLabel(string? contentType) => NormalizeMime(contentType) switch { ... }` (switch expressions unchanged; `null` still falls through to `.bin`/`"File"`). `SanitizedFileName` needs no change — `ChatMediaService.SanitizeMediaFileName` already prefix-matches case-insensitively and `;` params can't break `StartsWith`.

Tests in `AttachmentFileNamesTests`: `ExtensionFor("IMAGE/PNG").Should().Be(".png")`; `ExtensionFor("text/plain; charset=utf-8").Should().Be(".txt")`; `TypeLabel("IMAGE/PNG").Should().Be("Image")`; `TypeLabel("application/pdf; name=x").Should().Be("Document")`.

### R4. `BlobId.HexDigest` null guard — `AttachmentFileNames.SuggestSaveFileName`

Replace `var prefix = attachment.BlobId.HexDigest.Length > 6 ? attachment.BlobId.HexDigest[..6] : attachment.BlobId.HexDigest;` with:

```csharp
var hex = attachment.BlobId.HexDigest ?? string.Empty;
var suffix = hex.Length > 0 ? $"-{(hex.Length > 6 ? hex[..6] : hex)}" : string.Empty;
return $"percolator-{stamp}{suffix}{ExtensionFor(attachment.ContentType)}";
```

(`default(BlobId).HexDigest` is null → `hex.Length` NREs; reachable via malformed deserialization/test fixtures.)

Test in `AttachmentFileNamesTests`: `SuggestSaveFileName` on an attachment with `BlobId = default` → returns `"percolator-{stamp}.bin"`-shaped name without throwing (assert no NRE + `Should().StartWith("percolator-")` + `EndWith` mapped ext).

### R5. Cross-platform invalid chars — `ChatMediaService.cs` ~L23

Replace `Path.GetInvalidFileNameChars()` with (returns only `['\0','/']` on Linux/macOS):

```csharp
// Explicit cross-platform set; Path.GetInvalidFileNameChars() is host-dependent.
private static readonly char[] InvalidFileNameChars =
    ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];
```

`ContainsControlChar` already covers `\0`–`\x1F`; no other changes.

Tests in `ChatMediaServiceTests`: extend the hostile-name case with `"evi<l.exe"`, `"evi|l.exe"`, `"evi?l.exe"`, `"evi*l.exe"`, `"evi\"l.exe"` → all `Should().BeNull()`.

### R6. `ChatMessageBubble.axaml` — outgoing-card contrast + pressed-state + token

Decision taken: **neutral card surface on outgoing** (user veto of accent-family ramp — `AccentFillColor{Default,Secondary,Tertiary}` are the same accent at 100/90/80% alpha; alpha-over-same-color is pixel-identical → invisible card/states). `Foreground` and `TextElement.Foreground` are the same Avalonia property (`TextElement.ForegroundProperty` shared via `AddOwner`), so a `TextElement.Foreground` setter in the `:pointerover`/`:pressed` presenter rules overrides the FA theme's per-state `Foreground` flip at matching trigger priority.

Edits to the style block (~L494 onward):

1. `^:outgoing /template/ ItemsControl#PART_Attachments Button.AttachmentCard` — `Background` `SubtleFillColorSecondaryBrush` → `CardBackgroundFillColorDefaultBrush`; `TextElement.Foreground` `TextOnAccentFillColorPrimaryBrush` → `TextFillColorPrimaryBrush`. (Makes outgoing identical to incoming — intended.)
2. `^:outgoing ... Button.AttachmentCard:pointerover /template/ ContentPresenter` — `Background` → `CardBackgroundFillColorSecondaryBrush`; add `<Setter Property="TextElement.Foreground" Value="{DynamicResource TextFillColorPrimaryBrush}" />`.
3. `^:outgoing ... Button.AttachmentCard:pressed /template/ ContentPresenter` — `Background` `SubtleFillColorDisabledBrush` (transparent!) → `SolidBackgroundFillColorTertiaryBrush`; add same `TextElement.Foreground` primary setter.
4. `^:incoming ... Button.AttachmentCard:pointerover|:pressed` presenter rules — add `<Setter Property="TextElement.Foreground" Value="{DynamicResource TextFillColorPrimaryBrush}" />` to each.
5. `^:outgoing ... Border.ActionPill` (~L528): `TextElement.Foreground` `TextOnAccentFillColorPrimaryBrush` → `TextFillColorPrimaryBrush` (its fg now sits on the neutral card, not the accent bubble; bg `SubtleFillColorTertiaryBrush` + `CardStrokeColorDefaultBrush` border stay). Or collapse to match the incoming accent chip — pick `TextFillColorPrimaryBrush` to keep the translucent-pill look.
6. `^:incoming /template/ Button#PART_ReplyQuote` — add `<Setter Property="TextElement.Foreground" Value="{DynamicResource TextFillColorPrimaryBrush}" />`.
7. `^:outgoing /template/ Button#PART_ReplyQuote` — `Background` → `CardBackgroundFillColorDefaultBrush`; `BorderBrush` `TextOnAccentFillColorPrimaryBrush` → `AccentFillColorDefaultBrush`; add `TextElement.Foreground` = `TextFillColorPrimaryBrush`.
8. `Button#PART_ReplyQuote:pointerover /template/ ContentPresenter` — incoming: add `TextElement.Foreground`=`TextFillColorPrimaryBrush`; outgoing: `Background` → `CardBackgroundFillColorSecondaryBrush` + `TextElement.Foreground`=`TextFillColorPrimaryBrush`.
9. `Button#PART_ReplyQuote:pressed /template/ ContentPresenter` — incoming: `Background` `SubtleFillColorDisabledBrush` → `SolidBackgroundFillColorTertiaryBrush` + `TextElement.Foreground`=`TextFillColorPrimaryBrush`; outgoing: `Background` `SubtleFillColorDisabledBrush` → `SolidBackgroundFillColorTertiaryBrush` + `TextElement.Foreground`=`TextFillColorPrimaryBrush`.
10. `^:outgoing /template/ TextBlock.ReplyQuoteAuthor` (~L562) — `Foreground` `TextOnAccentFillColorPrimaryBrush` → `AccentFillColorDefaultBrush` (matches incoming author on the now-neutral card).
11. `Button.RetryAction` `:pointerover`/`:pressed` presenter rules — add `TextElement.Foreground`=`SystemFillColorCriticalBrush` to each (theme would flip it to `ButtonForeground`).
12. `Border.ActionPill` (~L156): `CornerRadius="10"` → `CornerRadius="{StaticResource PillCornerRadius}"` (token exists, `Themes/Spacing.axaml:9`).

Leave `PART_LinkPreview` outgoing (`SubtleFillColorSecondaryBrush` bg + `TextOnAccentFillColorPrimaryBrush` URL) as-is — translucent on accent with on-accent text is the reviewed look; not flagged.

### R7. VM-010 compliance — rewrite the four new tests on fakes

In `source/Percolator.Desktop.Tests/Features/Chats/ChatViewModelFileTransferAndIntroTests.cs`: add private sealed fakes at the file bottom; `CreateViewModel` gains optional overrides `IDialogService? dialogs = null, IFilePickerService? picker = null, IBlobStorageService? blobs = null, IToastService? toasts = null` defaulting to the existing mocks (other tests untouched). Add `using Percolator.Desktop.Common.Windowing;` (for `IWindowHandle`, a marker interface), `using Percolator.PluginSdk;`, and `using System.IO;` if absent. `CreateViewModel()` is currently parameterless (~25 ctor args, positional) — the added optional parameters just feed `dialogs ?? _dialogServiceMock.Object` etc. into the existing ctor slots.

```csharp
private sealed class FakeDialogService : IDialogService
{
    public List<DialogRequest> ShownRequests { get; } = new();
    public DialogResult NextResult { get; set; } = DialogResult.None;
    public Task<DialogResult> ShowAsync(DialogRequest request, CancellationToken ct = default, IWindowHandle? host = null)
    { ShownRequests.Add(request); return Task.FromResult(NextResult); }
}

private sealed class FakeFilePickerService : IFilePickerService
{
    public string? SavePath { get; set; }
    public Action? OnSave { get; set; }
    public (string Title, string SuggestedFileName, string? Extension, string? Label)? LastSave { get; private set; }
    public Task<IReadOnlyList<string>> PickFilesAsync(string title, bool allowMultiple = false, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    public Task<string?> PickFolderAsync(string title, CancellationToken ct = default) => Task.FromResult<string?>(null);
    public Task<string?> SaveFileAsync(string title, string suggestedFileName, string? defaultExtension = null, string? fileTypeLabel = null, CancellationToken ct = default)
    { LastSave = (title, suggestedFileName, defaultExtension, fileTypeLabel); OnSave?.Invoke(); return Task.FromResult(SavePath); }
}

private sealed class FakeBlobStorageService : IBlobStorageService
{
    public HashSet<BlobId> Cached { get; } = new();
    public List<BlobDownloadRequest> DownloadRequests { get; } = new();
    public byte[] DownloadPayload { get; set; } = [9, 8, 7];
    public bool IsCachedLocally(BlobId blobId) => Cached.Contains(blobId);
    public ValueTask<DomainResult<BlobDownloadResult>> DownloadBlobAsync(BlobDownloadRequest request, IProgress<TransferProgress>? progress = null, CancellationToken ct = default)
    {
        DownloadRequests.Add(request);
        return ValueTask.FromResult(DomainResult<BlobDownloadResult>.Success(
            new BlobDownloadResult(new MemoryStream(DownloadPayload), "image/png", DownloadPayload.Length)));
    }
    public ValueTask<DomainResult<BlobUploadResult>> UploadBlobAsync(BlobUploadRequest request, IProgress<TransferProgress>? progress = null, CancellationToken ct = default) => throw new NotSupportedException();
    public ValueTask<DomainResult<BlobUploadResult>> UploadGenesisBlobAsync(BlobUploadRequest request, PublicIdentityId initiatorId, RelayEndpoint relayEndpoint, IProgress<TransferProgress>? progress = null, CancellationToken ct = default) => throw new NotSupportedException();
    public ValueTask DeleteLocalCacheAsync(BlobId blobId, CancellationToken ct = default) { Cached.Remove(blobId); return default; }
}

private sealed class FakeToastService : IToastService
{
    public List<(string Message, ToastKind Kind)> Shown { get; } = new();
    public void Show(string message, ToastKind kind = ToastKind.Info) => Shown.Add((message, kind));
}
```

If `BlobUploadResult`/`BlobDownloadResult`/`PublicIdentityId`/`RelayEndpoint` need extra usings, pull them from `Percolator.PluginSdk` / `Percolator.Domain.Common` / `Percolator.Domain.Delivery.ValueObjects` / `Percolator.Domain.Identities` — match `IBlobStorageService.cs`'s own usings.

New assertions (replace every `Verify` in the four tests):
- Consent-skip test: `fakeDialog.ShownRequests.Should().BeEmpty()` + `fakePicker.LastSave.Should().NotBeNull()`.
- Cancel test: `fakeBlobs.DownloadRequests.Should().BeEmpty()` + `File.Exists(...).Should().BeFalse()`.
- Path/file test: `File.ReadAllBytes(savePath).Should().Equal(payload)` + `fakePicker.LastSave!.Extension.Should().Be(".png")` + `.Label.Should().Be("Image (PNG)")` + `fakeToasts.Shown.Should().Contain(t => t.Message == "...")`.
- Cached-flag test: `attachment.IsCachedLocally.Should().BeTrue()` / `ActionText` asserts — seed `fakeBlobs.Cached.Add(blobId)` pre-load.

New TOCTOU tests (R1):
- "Save-click re-probes cache and prompts when evicted before click": seed `fakeBlobs.Cached.Add(blobId)` pre-load so `IsCachedLocally=true`; after load `fakeBlobs.Cached.Remove(blobId)` → click → `fakeDialog.ShownRequests.Should().HaveCount(1)`; with `NextResult=None` → `fakeBlobs.DownloadRequests.Should().BeEmpty()`.
- "Consent skipped at click re-prompts when evicted during Save-As dialog": keep blob in `Cached`; `fakePicker.OnSave = () => fakeBlobs.Cached.Remove(blobId)` → click → `fakeDialog.ShownRequests.Should().HaveCount(1)` (the post-picker prompt).

`AddMessageAsync` unchanged. Whole-fixture fake migration stays out of scope (follow-up).
