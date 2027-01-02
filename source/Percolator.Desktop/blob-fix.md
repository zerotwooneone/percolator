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
