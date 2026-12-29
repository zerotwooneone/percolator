namespace Percolator.Application.Hosting;

using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;

/// <summary>
/// Fails closed on relay identity before any socket binds: re-derives the
/// canonical identity from live signing key material and enforces the operator
/// <see cref="RelayIdentityPin"/> via <see cref="VerifyRelayIdentity"/>, then
/// eagerly loads/validates the zkgroup <c>ServerSecretParams</c> so a corrupt
/// params file aborts boot early.
/// </summary>
public sealed class ResolveRelayIdentityStep : IRelayLifecycleStep
{
    private readonly IRelaySigningKeyProvider _signingKeys;
    private readonly IServerSecretParamsProvider _serverSecretParams;
    private readonly PublicIdentityId _expectedIdentityId;
    private readonly RelayIdentityPin _pin;

    public ResolveRelayIdentityStep(
        IRelaySigningKeyProvider signingKeys,
        IServerSecretParamsProvider serverSecretParams,
        PublicIdentityId expectedIdentityId,
        RelayIdentityPin pin)
    {
        ArgumentNullException.ThrowIfNull(signingKeys);
        ArgumentNullException.ThrowIfNull(serverSecretParams);
        ArgumentNullException.ThrowIfNull(pin);
        _signingKeys = signingKeys;
        _serverSecretParams = serverSecretParams;
        _expectedIdentityId = expectedIdentityId;
        _pin = pin;
    }

    public string Name => "ResolveRelayIdentity";

    public async Task<DomainResult> ExecuteAsync(
        RelayLifecycleContext context,
        CancellationToken ct = default)
    {
        var identity = await VerifyRelayIdentity
            .VerifyAsync(_signingKeys, _expectedIdentityId, _pin, ct)
            .ConfigureAwait(false);
        if (identity.IsFailure)
        {
            return DomainResult.Failure(identity.Error);
        }

        try
        {
            await _serverSecretParams
                .GetOrCreateAsync(identity.Value, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return DomainResult.Failure(new DomainError(
                RelayLifecycleErrorCodes.SecretParamsInvalid,
                $"Relay ServerSecretParams could not be loaded or validated: {ex.Message}"));
        }

        return DomainResult.Success();
    }
}
