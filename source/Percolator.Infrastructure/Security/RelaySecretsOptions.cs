namespace Percolator.Infrastructure.Security;

using System;
using System.Buffers;
using System.Buffers.Text;
using System.IO;
using System.Security.Cryptography;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;
using Signal.Interop;

/// <summary>
/// File paths for the relay's deployment-supplied root secrets (§3.2 of
/// postgres-sql.md): the Ed25519 signing pair and the zkgroup
/// <c>ServerSecretParams</c>. Root secrets come from deployment config, not the
/// operational database — after D-6 Postgres holds zero private key material.
/// </summary>
public sealed class RelaySecretsOptions
{
    internal const int Ed25519KeyLength = 32;

    /// <summary>Path to the relay's 32-byte Ed25519 signing private key (raw or UTF-8 base64).</summary>
    public string SigningPrivateKeyFile { get; set; } = string.Empty;

    /// <summary>Path to the relay's 32-byte Ed25519 signing public key (raw or UTF-8 base64).</summary>
    public string SigningPublicKeyFile { get; set; } = string.Empty;

    /// <summary>
    /// Path to the serialized zkgroup ServerSecretParams (raw or UTF-8 base64). The
    /// content is validated structurally — it must deserialize via
    /// <c>SignalCrypto.DeserializeServerSecretParams</c> — because raw-vs-base64
    /// cannot be disambiguated by length (a base64 params file fits the 1–4096 raw
    /// window and would silently decode to garbage).
    /// </summary>
    public string ServerSecretParamsFile { get; set; } = string.Empty;

    /// <summary>
    /// Optional pin: when set, the public key file must derive
    /// (<see cref="RelayRegistration.DeriveRelayIdentityId"/>) to this relay identity.
    /// </summary>
    public PublicIdentityId? ExpectedRelayIdentityId { get; set; }

    /// <summary>
    /// Eagerly verifies every path exists and decodes to a valid secret, and that
    /// the public key derives to <see cref="ExpectedRelayIdentityId"/> when set.
    /// </summary>
    public void Validate()
    {
        var privateKey = ReadSecretFile(SigningPrivateKeyFile, Ed25519KeyLength, Ed25519KeyLength,
            nameof(SigningPrivateKeyFile));
        try
        {
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateKey);
        }

        var publicKeyBytes = ReadSecretFile(SigningPublicKeyFile, Ed25519KeyLength, Ed25519KeyLength,
            nameof(SigningPublicKeyFile));
        try
        {
            if (ExpectedRelayIdentityId is { } expected &&
                RelayRegistration.DeriveRelayIdentityId(IdentityKey.FromSpan(publicKeyBytes)) != expected)
            {
                throw new InvalidOperationException(
                    "RelaySecretsOptions.SigningPublicKeyFile does not derive to ExpectedRelayIdentityId.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(publicKeyBytes);
        }

        var serverParams = ReadSecretParamsFile(ServerSecretParamsFile, nameof(ServerSecretParamsFile));
        try
        {
        }
        finally
        {
            CryptographicOperations.ZeroMemory(serverParams);
        }
    }

    /// <summary>Paths only — secret contents are never rendered.</summary>
    public override string ToString() =>
        $"{nameof(SigningPrivateKeyFile)}={SigningPrivateKeyFile}; " +
        $"{nameof(SigningPublicKeyFile)}={SigningPublicKeyFile}; " +
        $"{nameof(ServerSecretParamsFile)}={ServerSecretParamsFile}; " +
        $"{nameof(ExpectedRelayIdentityId)}={ExpectedRelayIdentityId?.ToString() ?? "<unset>"}";

    /// <summary>
    /// Reads a strict-length secret file and returns caller-owned decoded bytes:
    /// raw when the file length is already within bounds, otherwise UTF-8 base64.
    /// All intermediate buffers are zeroized; the caller must zeroize the result
    /// after constructing a value object from it.
    /// </summary>
    internal static byte[] ReadSecretFile(string path, int minLength, int maxLength, string propertyName)
    {
        var fileBytes = ReadFileBytes(path, propertyName);
        try
        {
            if (fileBytes.Length >= minLength && fileBytes.Length <= maxLength)
            {
                return fileBytes.ToArray();
            }

            var decoded = TryDecodeBase64Utf8(fileBytes);
            try
            {
                if (decoded != null && decoded.Length >= minLength && decoded.Length <= maxLength)
                {
                    var result = decoded;
                    decoded = null;
                    return result;
                }
            }
            finally
            {
                if (decoded != null)
                {
                    CryptographicOperations.ZeroMemory(decoded);
                }
            }

            throw new InvalidOperationException(
                $"RelaySecretsOptions.{propertyName} must decode to {minLength}–{maxLength} bytes " +
                $"(raw or UTF-8 base64); got a {fileBytes.Length}-byte file.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fileBytes);
        }
    }

    /// <summary>
    /// Reads the ServerSecretParams file and returns caller-owned decoded bytes.
    /// Candidates are validated <em>structurally</em> (raw first, then UTF-8
    /// base64): the blob must parse via <c>SignalCrypto.DeserializeServerSecretParams</c>,
    /// which also rejects corrupted-but-length-plausible raw content.
    /// </summary>
    internal static byte[] ReadSecretParamsFile(string path, string propertyName)
    {
        var fileBytes = ReadFileBytes(path, propertyName);
        try
        {
            if (IsValidServerSecretParams(fileBytes))
            {
                return fileBytes.ToArray();
            }

            var decoded = TryDecodeBase64Utf8(fileBytes);
            try
            {
                if (decoded != null && IsValidServerSecretParams(decoded))
                {
                    var result = decoded;
                    decoded = null;
                    return result;
                }
            }
            finally
            {
                if (decoded != null)
                {
                    CryptographicOperations.ZeroMemory(decoded);
                }
            }

            throw new InvalidOperationException(
                $"RelaySecretsOptions.{propertyName} is not a valid ServerSecretParams blob " +
                "(raw serialized or UTF-8 base64-encoded).");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fileBytes);
        }
    }

    /// <summary>Group/other permission bits rejected on Linux secret files (mirrors the bind-time gate in <c>SecretFileReader</c>).</summary>
    private const UnixFileMode GroupOrOtherBits =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private static byte[] ReadFileBytes(string path, string propertyName)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException($"RelaySecretsOptions.{propertyName} must be set.");
        }

        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new InvalidOperationException(
                $"RelaySecretsOptions.{propertyName} file is missing or unreadable.", ex);
        }

        // Open-then-gate: inspect the mode on the live handle so a chmod/symlink
        // swap between a bind-time check and this definitive load cannot smuggle a
        // world-readable secret file through (the bind-time check in
        // SecretFileReader is phase-1 only; AddConfigFileRelaySecrets callers may
        // bypass it entirely).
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
                throw new InvalidOperationException(
                    $"RelaySecretsOptions.{propertyName} file mode could not be inspected.", ex);
            }

            if ((mode & GroupOrOtherBits) != 0)
            {
                stream.Dispose();
                throw new InvalidOperationException(
                    $"RelaySecretsOptions.{propertyName} file is group- or world-accessible " +
                    "(mode & 0o077 != 0); restrict to 0400/0600.");
            }
        }

        try
        {
            using (stream)
            {
                var bytes = new byte[stream.Length];
                var offset = 0;
                while (offset < bytes.Length)
                {
                    var read = stream.Read(bytes, offset, bytes.Length - offset);
                    if (read == 0)
                    {
                        throw new InvalidOperationException(
                            $"RelaySecretsOptions.{propertyName} file changed size while reading.");
                    }
                    offset += read;
                }
                return bytes;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new InvalidOperationException(
                $"RelaySecretsOptions.{propertyName} file is missing or unreadable.", ex);
        }
    }

    /// <summary>Decodes UTF-8 base64 without a string intermediate; null when not base64.</summary>
    private static byte[]? TryDecodeBase64Utf8(byte[] utf8)
    {
        // Files written by `echo <b64> > key` carry a trailing newline that
        // DecodeFromUtf8 (unlike Convert.FromBase64String) does not tolerate.
        var input = utf8.AsSpan().TrimEnd("\r\n \t"u8);
        var buffer = new byte[input.Length];
        var status = Base64.DecodeFromUtf8(input, buffer, out var consumed, out var written);
        if (status != OperationStatus.Done || consumed != input.Length || written == 0)
        {
            CryptographicOperations.ZeroMemory(buffer);
            return null;
        }

        var result = buffer[..written];
        CryptographicOperations.ZeroMemory(buffer);
        return result;
    }

    private static bool IsValidServerSecretParams(ReadOnlySpan<byte> bytes)
    {
        try
        {
            using var handle = SignalCrypto.DeserializeServerSecretParams(bytes);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
