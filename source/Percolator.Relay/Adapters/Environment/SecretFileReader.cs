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
/// Raw-vs-base64 secret decoding is deliberately not duplicated here: Phase 1
/// performs existence/readability/mode checks only, while structural decode of
/// the signing pair and ServerSecretParams stays inside
/// <c>RelaySecretsOptions.Validate()</c>/<c>AddConfigFileRelaySecrets</c> at
/// composition (the already-shared loader).
/// </para>
/// </summary>
internal sealed class SecretFileReader
{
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

        var gate = CheckExistsAndMode(path);
        if (gate.IsFailure)
        {
            return gate;
        }

        try
        {
            using (new FileStream(path.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DomainResult.Failure(UnreadableError(path, "cannot be opened for reading"));
        }

        return DomainResult.Success();
    }

    /// <summary>
    /// Reads a mounted password file end-to-end: the same gate as
    /// <see cref="VerifySecretFile"/>, then strict UTF-8 decode and a trailing
    /// <c>\r\n</c>/<c>\n</c> trim. Empty or whitespace-only contents are
    /// rejected. The raw file buffer is zeroized immediately after the
    /// password string is materialized (§3.6); the buffer never escapes this
    /// method.
    /// </summary>
    public DomainResult<string> ReadPasswordFile(MountedFilePath path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var gate = CheckExistsAndMode(path);
        if (gate.IsFailure)
        {
            return DomainResult<string>.Failure(gate.Error);
        }

        byte[] buffer;
        try
        {
            buffer = File.ReadAllBytes(path.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DomainResult<string>.Failure(UnreadableError(path, "cannot be read"));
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
                    UnreadableError(path, "is not valid UTF-8"));
            }

            if (string.IsNullOrWhiteSpace(password))
            {
                return DomainResult<string>.Failure(
                    UnreadableError(path, "is empty or whitespace-only"));
            }

            return DomainResult<string>.Success(password);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    private static DomainResult CheckExistsAndMode(MountedFilePath path)
    {
        if (!File.Exists(path.Path))
        {
            return DomainResult.Failure(UnreadableError(path, "does not exist"));
        }

        if (OperatingSystem.IsLinux())
        {
            UnixFileMode mode;
            try
            {
                mode = File.GetUnixFileMode(path.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return DomainResult.Failure(UnreadableError(path, "mode could not be inspected"));
            }

            if ((mode & GroupOrOtherBits) != 0)
            {
                return DomainResult.Failure(UnreadableError(path,
                    "is group- or world-accessible (mode & 0o077 != 0); restrict to 0400/0600"));
            }
        }

        return DomainResult.Success();
    }

    private static DomainError UnreadableError(MountedFilePath path, string reason) =>
        new(RelayHostErrorCodes.SecretFileUnreadable, $"Secret file '{path.Path}' {reason}.");
}
