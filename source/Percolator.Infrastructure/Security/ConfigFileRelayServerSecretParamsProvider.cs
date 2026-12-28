namespace Percolator.Infrastructure.Security;

using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// <see cref="IRelayServerSecretParamsProvider"/> over a deployment-supplied
/// ServerSecretParams file (<see cref="RelaySecretsOptions"/>). Never generates —
/// a configured relay must arrive with its zkgroup root. When
/// <see cref="RelaySecretsOptions.ExpectedRelayIdentityId"/> is set, requests for
/// any other identity fail loud.
/// </summary>
public sealed class ConfigFileRelayServerSecretParamsProvider : IRelayServerSecretParamsProvider
{
    private readonly ServerSecretParamsBytes _params;
    private readonly PublicIdentityId? _expectedRelayIdentityId;

    public ConfigFileRelayServerSecretParamsProvider(RelaySecretsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var paramsBytes = RelaySecretsOptions.ReadSecretParamsFile(
            options.ServerSecretParamsFile, nameof(RelaySecretsOptions.ServerSecretParamsFile));
        try
        {
            _params = ServerSecretParamsBytes.FromSpan(paramsBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(paramsBytes);
        }

        _expectedRelayIdentityId = options.ExpectedRelayIdentityId;
    }

    /// <inheritdoc/>
    public Task<ServerSecretParamsBytes> GetOrCreateAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default)
    {
        if (_expectedRelayIdentityId is { } expected && relayIdentityId != expected)
        {
            throw new InvalidOperationException(
                "Relay ServerSecretParams are pinned to a different relay identity " +
                "(RelaySecretsOptions.ExpectedRelayIdentityId).");
        }

        return Task.FromResult(_params);
    }
}
