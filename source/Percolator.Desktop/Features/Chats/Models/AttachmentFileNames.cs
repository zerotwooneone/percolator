// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Models;

using System;
using Percolator.Apps.Chat.Features.Media;

/// <summary>
/// Pure helpers for privacy-preserving attachment display names and collision-resistant
/// suggested save filenames. Media filenames are stripped on the wire (Section 2.6), so
/// stripped attachments get a type-based card label and a generated
/// percolator-YYYY-MM-DD-HHMMSS-&lt;blobhex&gt;.&lt;ext&gt; save name keyed on the message
/// timestamp (deterministic — the timestamp is passed in, never read from a clock).
/// </summary>
internal static class AttachmentFileNames
{
    /// <summary>Sender-supplied filename after wire sanitization; null when stripped or hostile.</summary>
    public static string? SanitizedFileName(MediaAttachmentDto attachment) =>
        ChatMediaService.SanitizeMediaFileName(attachment.FileName, attachment.ContentType);

    /// <summary>Lowercases and strips `;` parameters so "IMAGE/PNG" and "text/plain; charset=utf-8" map correctly.</summary>
    private static string? NormalizeMime(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return null;
        }
        var semi = contentType.IndexOf(';');
        var mime = (semi >= 0 ? contentType[..semi] : contentType).Trim();
        return mime.Length == 0 ? null : mime.ToLowerInvariant();
    }

    /// <summary>Deterministic MIME → extension map; unknown types fall back to .bin.</summary>
    public static string ExtensionFor(string? contentType) => NormalizeMime(contentType) switch
    {
        "image/png" => ".png",
        "image/jpeg" or "image/jpg" => ".jpg",
        "image/webp" => ".webp",
        "image/gif" => ".gif",
        "image/svg+xml" => ".svg",
        "video/mp4" => ".mp4",
        "video/webm" => ".webm",
        "audio/mpeg" => ".mp3",
        "audio/wav" => ".wav",
        "audio/ogg" => ".ogg",
        "application/pdf" => ".pdf",
        "application/zip" => ".zip",
        "text/plain" => ".txt",
        _ => ".bin",
    };

    /// <summary>Human-readable card label for stripped attachments ("Image (PNG)", etc.).</summary>
    public static string TypeLabel(string? contentType) => NormalizeMime(contentType) switch
    {
        "image/png" => "Image (PNG)",
        "image/jpeg" or "image/jpg" => "Image (JPEG)",
        "image/webp" => "Image (WEBP)",
        "image/gif" => "Image (GIF)",
        "image/svg+xml" => "Image (SVG)",
        { } c when c.StartsWith("image/", StringComparison.OrdinalIgnoreCase) => "Image",
        "video/mp4" => "Video (MP4)",
        "video/webm" => "Video (WEBM)",
        { } c when c.StartsWith("video/", StringComparison.OrdinalIgnoreCase) => "Video",
        "audio/mpeg" => "Audio (MP3)",
        "audio/wav" => "Audio (WAV)",
        "audio/ogg" => "Audio (OGG)",
        { } c when c.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) => "Audio",
        "application/pdf" => "Document (PDF)",
        "application/zip" => "Archive (ZIP)",
        "text/plain" => "Text file",
        _ => "File",
    };

    /// <summary>
    /// Save-As filename: the sanitized sender filename when present, otherwise
    /// percolator-YYYY-MM-DD-HHMMSS-&lt;6-char blob hex prefix&gt;.&lt;ext&gt; built from the
    /// message timestamp (local time, matching Signal's signal-YYYY-MM-DD-HHMMSS convention).
    /// </summary>
    public static string SuggestSaveFileName(MediaAttachmentDto attachment, DateTimeOffset messageTimestampUtc)
    {
        var sanitized = SanitizedFileName(attachment);
        if (!string.IsNullOrEmpty(sanitized))
        {
            return sanitized;
        }

        var hex = attachment.BlobId.HexDigest ?? string.Empty;
        var suffix = hex.Length > 0 ? $"-{(hex.Length > 6 ? hex[..6] : hex)}" : string.Empty;
        var stamp = messageTimestampUtc.ToLocalTime().ToString("yyyy-MM-dd-HHmmss");
        return $"percolator-{stamp}{suffix}{ExtensionFor(attachment.ContentType)}";
    }
}
