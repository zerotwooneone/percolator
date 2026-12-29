using Percolator.Relay.Adapters.Environment;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Tests.Adapters.Environment;

[TestFixture]
public class SecretFileReaderTests
{
    private readonly SecretFileReader _reader = new();
    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"t2c-sec-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        if (_tempDir is not null && Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Test]
    public void VerifySecretFile_WhenFileMissing_ReturnsSecretFileUnreadable()
    {
        var result = _reader.VerifySecretFile(MountedPath("no-such-file"));

        AssertUnreadable(result);
    }

    [Test]
    public void ReadPasswordFile_WhenFileMissing_ReturnsSecretFileUnreadable()
    {
        var result = _reader.ReadPasswordFile(MountedPath("no-such-file"));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayHostErrorCodes.SecretFileUnreadable);
    }

    [Test]
    public void VerifySecretFile_WhenFileExistsAndReadable_Succeeds()
    {
        var path = WriteFile("signing-private.key", new byte[32]);

        var result = _reader.VerifySecretFile(MountedPath("signing-private.key"));

        result.IsSuccess.Should().BeTrue();
    }

    [TestCase("s3cret\n", "s3cret")]
    [TestCase("s3cret\r\n", "s3cret")]
    [TestCase("s3cret", "s3cret")]
    public void ReadPasswordFile_TrimsTrailingNewlines(string contents, string expected)
    {
        WriteFile("pw", contents);

        var result = _reader.ReadPasswordFile(MountedPath("pw"));

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(expected);
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("\r\n")]
    public void ReadPasswordFile_WhenEmptyOrWhitespaceOnly_ReturnsSecretFileUnreadable(string contents)
    {
        WriteFile("pw-empty", contents);

        var result = _reader.ReadPasswordFile(MountedPath("pw-empty"));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayHostErrorCodes.SecretFileUnreadable);
    }

    // ── Linux permission gate (mode & 0o077) ────────────────────────────
    // These run only on Linux: the gate is a deployable-Linux concept and
    // File.SetUnixFileMode has no Windows semantics. On other platforms the
    // mode gate is covered by the container integration slice.

    [Test]
    public void VerifySecretFile_WhenGroupReadable_ReturnsSecretFileUnreadable()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Ignore("Unix mode gate is Linux-only; covered by the Linux integration slice.");
        }

        var path = WriteFile("group-readable.key", new byte[32]);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupRead); // 0440

        var result = _reader.VerifySecretFile(MountedPath("group-readable.key"));

        AssertUnreadable(result);
    }

    [Test]
    public void VerifySecretFile_WhenWorldReadable_ReturnsSecretFileUnreadable()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Ignore("Unix mode gate is Linux-only; covered by the Linux integration slice.");
        }

        var path = WriteFile("world-readable.key", new byte[32]);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead); // 0444

        var result = _reader.VerifySecretFile(MountedPath("world-readable.key"));

        AssertUnreadable(result);
    }

    [TestCase(UnixFileMode.UserRead)]                                     // 0400 — preferred
    [TestCase(UnixFileMode.UserRead | UnixFileMode.UserWrite)]            // 0600 — acceptable
    public void VerifySecretFile_WhenOwnerOnly_Succeeds(UnixFileMode mode)
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Ignore("Unix mode gate is Linux-only; covered by the Linux integration slice.");
        }

        var path = WriteFile("owner-only.key", new byte[32]);
        File.SetUnixFileMode(path, mode);

        var result = _reader.VerifySecretFile(MountedPath("owner-only.key"));

        result.IsSuccess.Should().BeTrue();
    }

    [Test]
    public void ReadPasswordFile_WhenGroupReadable_ReturnsSecretFileUnreadable()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Ignore("Unix mode gate is Linux-only; covered by the Linux integration slice.");
        }

        var path = WriteFile("pw-group", "s3cret\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupWrite); // any group bit fails

        var result = _reader.ReadPasswordFile(MountedPath("pw-group"));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayHostErrorCodes.SecretFileUnreadable);
    }

    private MountedFilePath MountedPath(string name)
    {
        var result = MountedFilePath.Create(Path.Combine(_tempDir, name));
        result.IsSuccess.Should().BeTrue();
        return result.Value;
    }

    private string WriteFile(string name, string contents)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, contents);
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return path;
    }

    private string WriteFile(string name, byte[] contents)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllBytes(path, contents);
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return path;
    }

    private static void AssertUnreadable(Percolator.Domain.Common.DomainResult result)
    {
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayHostErrorCodes.SecretFileUnreadable);
    }
}
