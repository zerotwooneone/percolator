using System.Security.Cryptography;
using System.Text;
using Percolator.Domain.Common;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Adapters.Environment;

/// <summary>
/// Owns all mounted-secret-file I/O (§2.5, §3.6) so the path VOs stay pure:
/// existence + readability checks, the Linux permission gate, and
/// <c>PASSWORDFILE</c> materialization. Returns <see cref="DomainResult"/> —
/// a missing, unreadable, empty, or unsafe-permission file is a
/// <see cref="RelayHostErrorCodes.SecretFileUnreadable"/> failure, never an
/// exception.
/// <para>
/// Linux permission gate: fails closed when the file is group- or
/// world-accessible (<c>mode &amp; 0o077 != 0</c>) — <c>0400</c> preferred,
/// <c>0600</c> acceptable — preventing accidental world-readable mounts. The
/// gate is skipped off-Linux because the deployable is Linux-only and Unix
/// mode bits are meaningless on Windows dev/test runs.
/// </para>
/// <para>
/// Race safety: the file is opened exactly once and the permission mode is
/// inspected on the open file handle (<c>fstat</c>), so a path swap between a
/// stat and a later open can never race the gate past a permissive file.
/// </para>
/// <para>
/// Raw-vs-base64 secret decoding is deliberately not duplicated here: Phase 1
/// performs existence/readability/mode checks only, while structural decode of
/// the signing pair and ServerSecretParams stays inside
/// <c>RelaySecretsOptions.Validate()</c>/<c>AddConfigFileRelaySecrets</c> at
/// composition (the already-shared loader).
/// </para>
/// </summary>
internal sealed class SecretFileReader
{
    /// <summary>Password/secret files beyond this size are rejected before allocation.</summary>
    private const long MaxSecretFileBytes = 64 * 1024;

    private const UnixFileMode GroupOrOtherBits =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    /// <summary>
    /// Phase-1 secret-path check: the file exists, carries safe permissions,
    /// and can be opened for reading. File contents are never loaded here.
    /// </summary>
    public DomainResult VerifySecretFile(MountedFilePath path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var open = OpenAndGate(path);
        if (open.IsFailure)
        {
            return DomainResult.Failure(open.Error);
        }

        open.Value.Dispose();
        return DomainResult.Success();
    }

    /// <summary>
    /// Reads a mounted password file end-to-end: the same single-open gate as
    /// <see cref="VerifySecretFile"/>, then strict UTF-8 decode and a trailing
    /// <c>\r\n</c>/<c>\n</c> trim. Empty or whitespace-only contents are
    /// rejected. The raw file buffer is zeroized immediately after the
    /// password string is materialized (§3.6); the buffer never escapes this
    /// method.
    /// </summary>
    public DomainResult<string> ReadPasswordFile(MountedFilePath path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var open = OpenAndGate(path);
        if (open.IsFailure)
        {
            return DomainResult<string>.Failure(open.Error);
        }

        byte[] buffer;
        using (var stream = open.Value)
        {
            if (stream.Length > MaxSecretFileBytes)
            {
                return DomainResult<string>.Failure(
                    UnreadableError("exceeds the 64 KiB secret-file ceiling"));
            }

            buffer = new byte[stream.Length];
            try
            {
                stream.ReadExactly(buffer);
            }
            catch (Exception ex) when (ex is IOException or EndOfStreamException)
            {
                CryptographicOperations.ZeroMemory(buffer);
                return DomainResult<string>.Failure(UnreadableError("cannot be read"));
            }
        }

        try
        {
            string password;
            try
            {
                password = StrictUtf8.GetString(buffer).TrimEnd('\r', '\n');
            }
            catch (DecoderFallbackException)
            {
                return DomainResult<string>.Failure(
                    UnreadableError("is not valid UTF-8"));
            }

            if (string.IsNullOrWhiteSpace(password))
            {
                return DomainResult<string>.Failure(
                    UnreadableError("is empty or whitespace-only"));
            }

            return DomainResult<string>.Success(password);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    /// <summary>
    /// Reads a mounted secret/public-key file end-to-end under the same
    /// single-open gate and 64 KiB ceiling, returning the raw bytes. Callers
    /// zeroize the returned buffer when the material is sensitive.
    /// </summary>
    public DomainResult<byte[]> ReadSecretBytes(MountedFilePath path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var open = OpenAndGate(path);
        if (open.IsFailure)
        {
            return DomainResult<byte[]>.Failure(open.Error);
        }

        using var stream = open.Value;
        if (stream.Length > MaxSecretFileBytes)
        {
            return DomainResult<byte[]>.Failure(
                UnreadableError("exceeds the 64 KiB secret-file ceiling"));
        }

        if (stream.Length == 0)
        {
            return DomainResult<byte[]>.Failure(
                UnreadableError("is empty"));
        }

        var buffer = new byte[stream.Length];
        try
        {
            stream.ReadExactly(buffer);
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException)
        {
            CryptographicOperations.ZeroMemory(buffer);
            return DomainResult<byte[]>.Failure(UnreadableError("cannot be read"));
        }

        return DomainResult<byte[]>.Success(buffer);
    }

    /// <summary>
    /// Opens the file once and inspects the permission mode on the open handle
    /// — the gate can never be raced by a path swap between stat and open.
    /// </summary>
    private static DomainResult<FileStream> OpenAndGate(MountedFilePath path)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(path.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return DomainResult<FileStream>.Failure(UnreadableError("does not exist"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DomainResult<FileStream>.Failure(UnreadableError("cannot be opened for reading"));
        }

        if (OperatingSystem.IsLinux())
        {
            UnixFileMode mode;
            try
            {
                mode = File.GetUnixFileMode(stream.SafeFileHandle);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                stream.Dispose();
                return DomainResult<FileStream>.Failure(
                    UnreadableError("mode could not be inspected"));
            }

            if ((mode & GroupOrOtherBits) != 0)
            {
                stream.Dispose();
                return DomainResult<FileStream>.Failure(UnreadableError(
                    "is group- or world-accessible (mode & 0o077 != 0); restrict to 0400/0600"));
            }
        }

        return DomainResult<FileStream>.Success(stream);
    }

    private static DomainError UnreadableError(string reason) =>
        new(RelayHostErrorCodes.SecretFileUnreadable, $"Secret file {reason}.");
}
