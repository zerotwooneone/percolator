// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

// Lives in the Integration namespace so the AvaloniaHeadlessSetup SetUpFixture applies —
// Bitmap decode/encode requires the Skia render interface it registers.
namespace Percolator.Desktop.Tests.Integration;

using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Desktop.Common.Services;

[TestFixture]
public sealed class ImageDownscalerServiceTests
{
    private ImageDownscalerService _service = null!;
    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _service = new ImageDownscalerService();
        _tempDir = Path.Combine(Path.GetTempPath(), $"downscaler-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private string WritePng(int width, int height)
    {
        var path = Path.Combine(_tempDir, $"{Guid.NewGuid():N}.png");
        using (var bitmap = new WriteableBitmap(
                   new PixelSize(width, height),
                   new Vector(96, 96),
                   PixelFormat.Bgra8888))
        {
            bitmap.Save(path, new PngBitmapEncoderOptions());
        }

        return path;
    }

    [Test]
    public async Task LoadDownscaledPng_OversizedImage_DownscalesToAtMost256px()
    {
        var path = WritePng(512, 300);

        var bytes = await _service.LoadDownscaledPngAsync(path);

        bytes.Should().NotBeNull();
        using var decoded = new Bitmap(new MemoryStream(bytes!));
        Math.Max(decoded.PixelSize.Width, decoded.PixelSize.Height).Should().BeLessThanOrEqualTo(256);
        decoded.PixelSize.Width.Should().Be(256); // aspect ratio preserved on the long edge
    }

    [Test]
    public async Task LoadDownscaledPng_SmallImage_PassesThroughWithinByteCap()
    {
        var path = WritePng(64, 48);

        var bytes = await _service.LoadDownscaledPngAsync(path);

        bytes.Should().NotBeNull();
        bytes!.Length.Should().BeLessThanOrEqualTo(Percolator.Domain.Identities.ValueObjects.AvatarPng.MaxBytes);
        using var decoded = new Bitmap(new MemoryStream(bytes));
        decoded.PixelSize.Should().Be(new PixelSize(64, 48));
    }

    [Test]
    public async Task LoadDownscaledPng_NonImageFile_ReturnsNull()
    {
        var path = Path.Combine(_tempDir, "not-an-image.png");
        await File.WriteAllTextAsync(path, "definitely not an image");

        var bytes = await _service.LoadDownscaledPngAsync(path);

        bytes.Should().BeNull();
    }

    [Test]
    public async Task LoadDownscaledPng_MissingFile_ReturnsNull()
    {
        var bytes = await _service.LoadDownscaledPngAsync(Path.Combine(_tempDir, "missing.png"));

        bytes.Should().BeNull();
    }
}
