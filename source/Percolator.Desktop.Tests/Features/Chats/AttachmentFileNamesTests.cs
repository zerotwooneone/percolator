namespace Percolator.Desktop.Tests.Features.Chats;

using System;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Apps.Chat.Features.Media;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.PluginSdk;

/// <summary>
/// Deterministic naming tests for privacy-preserving attachment labels:
/// MIME→extension mapping, type labels, sanitized-name preservation, and
/// collision-resistant generated save names (percolator-ts-&lt;blobhex&gt;.ext).
/// </summary>
[TestFixture]
public sealed class AttachmentFileNamesTests
{
    private const string HexA = "a3f9c4d2e1b08675a3f9c4d2e1b08675a3f9c4d2e1b08675a3f9c4d2e1b08675";
    private const string HexB = "b7e1f2a3c4d50698b7e1f2a3c4d50698b7e1f2a3c4d50698b7e1f2a3c4d50698";
    private static readonly DateTimeOffset StampUtc = new(2027, 1, 1, 14, 41, 0, TimeSpan.Zero);

    private static MediaAttachmentDto Attachment(
        string? fileName,
        string contentType,
        string blobHex = HexA,
        BlobReference? reference = null) =>
        new(new BlobId(blobHex), fileName, contentType, 12_345,
            Width: null, Height: null, Waveform: null, InlineBytes: null,
            OutOfBandReference: reference);

    private static BlobReference RemoteRef() => new()
    {
        Id = new BlobId(HexA),
        CiphertextSha256 = new byte[32],
        EncryptionKey = new byte[32],
        BaseNonce = new byte[8],
        PlaintextSizeBytes = 12_345,
        CiphertextSizeBytes = 12_345 + 16,
        MimeType = "image/png",
        ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(14),
        StorageMode = BlobStorageMode.RelayHosted,
        RelayEndpointUri = "https://relay.test/blob",
    };

    [TestCase("image/png", ".png")]
    [TestCase("image/jpeg", ".jpg")]
    [TestCase("image/webp", ".webp")]
    [TestCase("image/gif", ".gif")]
    [TestCase("image/svg+xml", ".svg")]
    [TestCase("video/mp4", ".mp4")]
    [TestCase("video/webm", ".webm")]
    [TestCase("audio/mpeg", ".mp3")]
    [TestCase("audio/wav", ".wav")]
    [TestCase("audio/ogg", ".ogg")]
    [TestCase("application/pdf", ".pdf")]
    [TestCase("application/zip", ".zip")]
    [TestCase("text/plain", ".txt")]
    [TestCase("application/octet-stream", ".bin")]
    [TestCase(null, ".bin")]
    [TestCase("IMAGE/PNG", ".png")]
    [TestCase("Image/JPEG", ".jpg")]
    [TestCase("text/plain; charset=utf-8", ".txt")]
    [TestCase("application/pdf; name=x", ".pdf")]
    public void ExtensionFor_MapsMimeTypesDeterministically(string? contentType, string expected)
    {
        AttachmentFileNames.ExtensionFor(contentType).Should().Be(expected);
    }

    [TestCase("image/png", "Image (PNG)")]
    [TestCase("image/jpeg", "Image (JPEG)")]
    [TestCase("video/mp4", "Video (MP4)")]
    [TestCase("audio/mpeg", "Audio (MP3)")]
    [TestCase("application/pdf", "Document (PDF)")]
    [TestCase("application/zip", "Archive (ZIP)")]
    [TestCase("image/heic", "Image")]
    [TestCase("application/octet-stream", "File")]
    [TestCase("IMAGE/PNG", "Image (PNG)")]
    [TestCase("application/pdf; name=x", "Document (PDF)")]
    public void TypeLabel_ProducesTypeBasedLabels(string? contentType, string expected)
    {
        AttachmentFileNames.TypeLabel(contentType).Should().Be(expected);
    }

    [Test]
    public void SuggestSaveFileName_DocumentAttachment_KeepsSanitizedOriginalName()
    {
        AttachmentFileNames.SuggestSaveFileName(
                Attachment("annual report.pdf", "application/pdf"), StampUtc)
            .Should().Be("annual report.pdf");
    }

    [Test]
    public void SuggestSaveFileName_NullFileName_GeneratesPercolatorName()
    {
        AttachmentFileNames.SuggestSaveFileName(Attachment(null, "image/png"), StampUtc)
            .Should().Be($"percolator-{StampUtc.ToLocalTime():yyyy-MM-dd-HHmmss}-a3f9c4.png");
    }

    [Test]
    public void SuggestSaveFileName_HostileFileName_FallsBackToGeneratedName()
    {
        AttachmentFileNames.SuggestSaveFileName(Attachment("CON.txt", "text/plain"), StampUtc)
            .Should().StartWith("percolator-").And.EndWith(".txt");
    }

    [Test]
    public void SuggestSaveFileName_DefaultBlobId_GeneratesNameWithoutHexSuffix()
    {
        var attachment = new MediaAttachmentDto(default, null, "image/png", 12_345,
            Width: null, Height: null, Waveform: null, InlineBytes: null,
            OutOfBandReference: null);

        AttachmentFileNames.SuggestSaveFileName(attachment, StampUtc)
            .Should().Be($"percolator-{StampUtc.ToLocalTime():yyyy-MM-dd-HHmmss}.png");
    }

    [Test]
    public void SuggestSaveFileName_DistinctBlobIdsInSameSecond_ProduceDistinctNames()
    {
        var a = AttachmentFileNames.SuggestSaveFileName(Attachment(null, "image/png", HexA), StampUtc);
        var b = AttachmentFileNames.SuggestSaveFileName(Attachment(null, "image/png", HexB), StampUtc);
        a.Should().NotBe(b);
    }

    [Test]
    public void ChatAttachmentModel_DisplayName_StrippedMedia_ShowsTypeLabel()
    {
        new ChatAttachmentModel(Attachment(null, "image/png")).DisplayName.Should().Be("Image (PNG)");
    }

    [Test]
    public void ChatAttachmentModel_DisplayName_NamedDocument_ShowsSanitizedFileName()
    {
        new ChatAttachmentModel(Attachment("report.pdf", "application/pdf")).DisplayName.Should().Be("report.pdf");
    }

    [Test]
    public void ChatAttachmentModel_SuggestedFileName_StrippedMedia_HasExtensionAndNoGenericName()
    {
        var name = new ChatAttachmentModel(Attachment(null, "video/mp4"), MessageTimestampUtc: StampUtc).SuggestedFileName;
        name.Should().EndWith(".mp4").And.NotBe("attachment").And.NotContain("attachment.bin");
    }

    [Test]
    public void ChatAttachmentModel_ActionText_RemoteUncachedBlob_IsDownload()
    {
        new ChatAttachmentModel(Attachment(null, "image/png", reference: RemoteRef()), IsCachedLocally: false)
            .ActionText.Should().Be("Download");
    }

    [Test]
    public void ChatAttachmentModel_ActionText_RemoteCachedBlob_IsSave()
    {
        new ChatAttachmentModel(Attachment(null, "image/png", reference: RemoteRef()), IsCachedLocally: true)
            .ActionText.Should().Be("Save");
    }

    [Test]
    public void ChatAttachmentModel_ActionText_InlinePayload_IsSave()
    {
        new ChatAttachmentModel(Attachment(null, "image/png")).ActionText.Should().Be("Save");
    }
}
