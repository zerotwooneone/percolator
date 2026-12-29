using Percolator.Domain.Common;

namespace Percolator.Relay.Adapters.Environment;

/// <summary>
/// Binds the <c>admin</c>-verb env surface into an <see cref="AdminBundle"/>
/// (§2.5): <c>PERCOLATOR_RELAY__POSTGRES__*</c> (shared
/// <see cref="PostgresEnvBinder"/>) plus a required
/// <c>PERCOLATOR_RELAY__RELAYIDENTITYID</c>.
/// <para>
/// Admin isolation is structural: the binder reads no <c>SECRETS__*</c>,
/// <c>STUN__*</c>, <c>BLOBROOT</c>, <c>POLICY__*</c>, <c>LIMITS__*</c>, or
/// <c>TRANSPORT__*</c> keys — the moderation verb supplies the relay identity
/// directly because it never reads the private signing key (§1.1 #5, §3.6
/// <c>admin</c> confinement).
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

        var rawIdentity = EnvParsing.Required(env, EnvParsing.RelayIdentityIdKey);
        if (rawIdentity.IsFailure)
        {
            return DomainResult<AdminBundle>.Failure(rawIdentity.Error);
        }

        var identity = EnvParsing.ParsePublicIdentityId(EnvParsing.RelayIdentityIdKey, rawIdentity.Value);
        if (identity.IsFailure)
        {
            return DomainResult<AdminBundle>.Failure(identity.Error);
        }

        return DomainResult<AdminBundle>.Success(new AdminBundle(postgres.Value, identity.Value));
    }
}
