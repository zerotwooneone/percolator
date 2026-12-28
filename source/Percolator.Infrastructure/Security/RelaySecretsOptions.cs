namespace Percolator.Infrastructure.Security;

using System;
using System.IO;
using System.Text;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// File paths for the relay's deployment-supplied root secrets (§3.2 of
/// postgres-sql.md): the Ed25519 signing pair and the zkgroup
/// <c>ServerSecretParams</c>. Root secrets come from deployment config, not the
/// operational database — after D-6 Postgres holds zero private key material.
/// </summary>
public sealed class RelaySecretsOptions
{
    internal const int Ed25519KeyLength = 32;
    internal const int ServerSecretParamsMinLength = 1;
    internal const int ServerSecretParamsMaxLength = 4096; // mirrors ServerSecretParamsBytes bounds

    /// <summary>Path to the relay's 32-byte Ed25519 signing private key (raw or UTF-8 base64).</summary>
    public string SigningPrivateKeyFile { get; set; } = string.Empty;

    /// <summary>Path to the relay's 32-byte Ed25519 signing public key (raw or UTF-8 base64).</summary>
    public string SigningPublicKeyFile { get; set; } = string.Empty;

    /// <summary>Path to the serialized zkgroup ServerSecretParams, 1–4096 bytes (raw or UTF-8 base64).</summary>
    public string ServerSecretParamsFile { get; set; } = string.Empty;

    /// <summary>
    /// Optional pin: when set, the public key file must derive
    /// (<see cref="RelayRegistration.DeriveRelayIdentityId"/>) to this relay identity.
    /// </summary>
    public PublicIdentityId? ExpectedRelayIdentityId { get; set; }

    /// <summary>
    /// Eagerly verifies every path exists and decodes to a strict-length secret, and
    /// that the public key derives to <see cref="ExpectedRelayIdentityId"/> when set.
    /// </summary>
    public void Validate()
    {
        ReadSecretFile(SigningPrivateKeyFile, Ed25519KeyLength, Ed25519KeyLength, nameof(SigningPrivateKeyFile));
        var publicKey = IdentityKey.FromSpan(
            ReadSecretFile(SigningPublicKeyFile, Ed25519KeyLength, Ed25519KeyLength, nameof(SigningPublicKeyFile)));
        ReadSecretFile(ServerSecretParamsFile, ServerSecretParamsMinLength, ServerSecretParamsMaxLength,
            nameof(ServerSecretParamsFile));

        if (ExpectedRelayIdentityId is { } expected &&
            RelayRegistration.DeriveRelayIdentityId(publicKey) != expected)
        {
            throw new InvalidOperationException(
                "RelaySecretsOptions.SigningPublicKeyFile does not derive to ExpectedRelayIdentityId.");
        }
    }

    /// <summary>Paths only — secret contents are never rendered.</summary>
    public override string ToString() =>
        $"{nameof(SigningPrivateKeyFile)}={SigningPrivateKeyFile}; " +
        $"{nameof(SigningPublicKeyFile)}={SigningPublicKeyFile}; " +
        $"{nameof(ServerSecretParamsFile)}={ServerSecretParamsFile}; " +
        $"{nameof(ExpectedRelayIdentityId)}={ExpectedRelayIdentityId?.ToString() ?? "<unset>"}";

    /// <summary>
    /// Reads a secret file and returns the decoded bytes: raw when the file length is
    /// already within bounds, otherwise UTF-8 base64. Throws when nothing decodes to
    /// the strict length range.
    /// </summary>
    internal static byte[] ReadSecretFile(string path, int minLength, int maxLength, string propertyName)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException($"RelaySecretsOptions.{propertyName} must be set.");
        }

        byte[] fileBytes;
        try
        {
            fileBytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new InvalidOperationException(
                $"RelaySecretsOptions.{propertyName} file is missing or unreadable.", ex);
        }

        if (fileBytes.Length >= minLength && fileBytes.Length <= maxLength)
        {
            return fileBytes;
        }

        try
        {
            var decoded = Convert.FromBase64String(Encoding.UTF8.GetString(fileBytes));
            if (decoded.Length >= minLength && decoded.Length <= maxLength)
            {
                return decoded;
            }
        }
        catch (FormatException)
        {
        }

        throw new InvalidOperationException(
            $"RelaySecretsOptions.{propertyName} must decode to {minLength}–{maxLength} bytes " +
            $"(raw or UTF-8 base64); got a {fileBytes.Length}-byte file.");
    }
}
