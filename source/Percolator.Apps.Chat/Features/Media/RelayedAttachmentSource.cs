namespace Percolator.Apps.Chat.Features.Media;

/// <summary>
/// One staged local payload to be sanitized, encrypted, and uploaded as a relayed blob
/// attachment (composer "Attach Image / File (Encrypted via Relay)" path).
/// </summary>
public sealed record RelayedAttachmentSource(
    /// <summary>Readable plaintext stream for the staged file. Position must be at the start.</summary>
    Stream ContentStream,
    /// <summary>MIME type sniffed or picked at stage time (e.g. image/jpeg, application/pdf).</summary>
    string ContentType,
    /// <summary>Original file name from the picker; sanitized before transmission.</summary>
    string? FileName = null,
    int? Width = null,
    int? Height = null,
    byte[]? Waveform = null,
    /// <summary>Per-attachment blob TTL override; falls back to the service default.</summary>
    TimeSpan? TimeToLive = null);
