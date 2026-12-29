using System;
using System.IO;
using System.Security.Cryptography;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Security;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Adapters.Secrets;

/// <summary>
/// Cold-path provisioning adapter behind <c>init --out &lt;dir&gt;</c>: writes
/// freshly generated relay key material (Ed25519 signing keypair + zkgroup
/// <c>ServerSecretParams</c>) as deployment-mounted files at mode <c>0400</c>
/// (Linux), and derives the canonical <see cref="PublicIdentityId"/> from the
/// public key. Generation itself lives in
/// <see cref="RelayKeyMaterialGenerator"/> so the libsignal shim stays
/// confined to the Infrastructure layer.
/// <para>
/// Existing files are never overwritten — clobbering live key material under
/// an in-use identity must be an explicit operator act.
/// </para>
/// </summary>
internal static class RelaySecretGenerator
{
    /// <summary>Ed25519 public-key length — the single key-length constant for this assembly.</summary>
    internal const int PublicSigningKeyLength = RelayPublicKeyCodec.KeyLength;

    internal const string SigningPrivateKeyFileName = "relay_signing_private_key";
    internal const string SigningPublicKeyFileName = "relay_signing_public_key";
    internal const string ServerSecretParamsFileName = "relay_server_secret_params";

    /// <summary>
    /// Writes the three secret files into <paramref name="outputDirectory"/>
    /// (created if absent) and returns the derived relay identity.
    /// </summary>
    public static DomainResult<PublicIdentityId> GenerateToDirectory(WritableDirectoryPath outputDirectory)
    {
        ArgumentNullException.ThrowIfNull(outputDirectory);

        var privateKeyPath = Path.Combine(outputDirectory.Path, SigningPrivateKeyFileName);
        var publicKeyPath = Path.Combine(outputDirectory.Path, SigningPublicKeyFileName);
        var paramsPath = Path.Combine(outputDirectory.Path, ServerSecretParamsFileName);

        if (File.Exists(privateKeyPath) || File.Exists(publicKeyPath) || File.Exists(paramsPath))
        {
            return DomainResult<PublicIdentityId>.Failure(new DomainError(
                RelayHostErrorCodes.ConfigInvalid,
                "Output directory already contains relay secret files; remove them explicitly to regenerate."));
        }

        RelayKeyMaterial material;
        try
        {
            material = RelayKeyMaterialGenerator.Generate();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return DomainResult<PublicIdentityId>.Failure(new DomainError(
                RelayHostErrorCodes.StartupFailed,
                $"Secret material generation failed: {ex.GetType().Name}."));
        }

        try
        {
            Directory.CreateDirectory(outputDirectory.Path);
            WriteSecret(privateKeyPath, material.SigningPrivateKey);
            WriteSecret(publicKeyPath, material.SigningPublicKey);
            WriteSecret(paramsPath, material.ServerSecretParams);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DomainResult<PublicIdentityId>.Failure(new DomainError(
                RelayHostErrorCodes.ConfigInvalid,
                $"Secret files could not be written to the output directory: {ex.Message}"));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(material.SigningPrivateKey);
            CryptographicOperations.ZeroMemory(material.ServerSecretParams);
        }

        var identity = RelayRegistration.DeriveRelayIdentityId(
            IdentityKey.FromSpan(material.SigningPublicKey));
        return DomainResult<PublicIdentityId>.Success(identity);
    }

    /// <summary>
    /// Atomically creates a secret file: <c>O_CREAT | O_EXCL</c> (kernel-
    /// enforced no-overwrite) at <c>0600</c> from the first syscall — no
    /// umask window where key material is group/world-readable — then
    /// finalizes to <c>0400</c> on the open handle.
    /// </summary>
    private static void WriteSecret(string path, ReadOnlySpan<byte> bytes)
    {
        if (!OperatingSystem.IsLinux())
        {
            File.WriteAllBytes(path, bytes);
            return;
        }

        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        };
        using var stream = new FileStream(path, options);
        stream.Write(bytes);
        File.SetUnixFileMode(stream.SafeFileHandle, UnixFileMode.UserRead);
    }
}
