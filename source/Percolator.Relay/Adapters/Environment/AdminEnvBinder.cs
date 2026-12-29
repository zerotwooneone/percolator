using System.Security.Cryptography;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Relay.Adapters.Secrets;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Adapters.Environment;

/// <summary>
/// Binds the <c>admin</c>-verb env surface into an <see cref="AdminBundle"/>
/// (§2.5): <c>PERCOLATOR_RELAY__POSTGRES__*</c> (shared
/// <see cref="PostgresEnvBinder"/>) plus the relay identity — supplied
/// directly via <c>PERCOLATOR_RELAY__RELAYIDENTITYID</c>, or derived from the
/// mounted <em>public</em> signing key when
/// <c>SECRETS__SIGNINGPUBLICKEYFILE</c> is set.
/// <para>
/// Admin isolation is structural: the binder reads no private secret material
/// and no <c>STUN__*</c>, <c>BLOBROOT</c>, <c>POLICY__*</c>, <c>LIMITS__*</c>,
/// or <c>TRANSPORT__*</c> keys — the moderation verb never touches the private
/// signing key (§1.1 #5, §3.6 <c>admin</c> confinement). The public-key
/// fallback exists so <c>admin</c> works inside a provisioned container
/// without copy-pasting the derived identity.
/// </para>
/// </summary>
internal static class AdminEnvBinder
{
    public static DomainResult<AdminBundle> Bind(IEnvVarSource env, SecretFileReader secrets)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(secrets);

        var postgres = PostgresEnvBinder.Bind(env, secrets);
        if (postgres.IsFailure)
        {
            return DomainResult<AdminBundle>.Failure(postgres.Error);
        }

        var identity = BindRelayIdentity(env, secrets);
        if (identity.IsFailure)
        {
            return DomainResult<AdminBundle>.Failure(identity.Error);
        }

        return DomainResult<AdminBundle>.Success(new AdminBundle(postgres.Value, identity.Value));
    }

    private static DomainResult<PublicIdentityId> BindRelayIdentity(IEnvVarSource env, SecretFileReader secrets)
    {
        var rawIdentity = EnvParsing.Optional(env, EnvParsing.RelayIdentityIdKey);
        if (rawIdentity is not null)
        {
            return EnvParsing.ParsePublicIdentityId(EnvParsing.RelayIdentityIdKey, rawIdentity);
        }

        // Fallback: derive the identity from the mounted PUBLIC signing key —
        // no private material is read or required.
        var publicKeyPath = EnvParsing.Optional(env, ServeEnvBinder.SigningPublicKeyFileKey);
        if (publicKeyPath is null)
        {
            return DomainResult<PublicIdentityId>.Failure(new DomainError(
                RelayHostErrorCodes.ConfigMissing,
                $"Required environment variable {EnvParsing.RelayIdentityIdKey} is not set " +
                $"(or set {ServeEnvBinder.SigningPublicKeyFileKey} to derive it from the public key)."));
        }

        var path = MountedFilePath.Create(publicKeyPath);
        if (path.IsFailure)
        {
            return DomainResult<PublicIdentityId>.Failure(path.Error);
        }

        var fileBytes = secrets.ReadSecretBytes(path.Value);
        if (fileBytes.IsFailure)
        {
            return DomainResult<PublicIdentityId>.Failure(fileBytes.Error);
        }

        // Shared raw-or-base64 decode — the same convention `serve` applies.
        var keyBytes = RelayPublicKeyCodec.DecodeRawOrBase64Utf8(fileBytes.Value);
        CryptographicOperations.ZeroMemory(fileBytes.Value);
        if (keyBytes is null)
        {
            return DomainResult<PublicIdentityId>.Failure(new DomainError(
                RelayHostErrorCodes.SecretFileUnreadable,
                $"Public signing key file must be a raw or base64 Ed25519 key ({RelayPublicKeyCodec.KeyLength} bytes)."));
        }

        var identity = RelayRegistration.DeriveRelayIdentityId(IdentityKey.FromSpan(keyBytes));
        return DomainResult<PublicIdentityId>.Success(identity);
    }
}
