namespace Percolator.Infrastructure.Security;

using System;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Domain.Identities.Ports;

/// <summary>
/// DI registration for deployment-supplied relay root secrets
/// (<see cref="RelaySecretsOptions"/>) — the <c>ZkConfig</c>-parity half of the
/// relay composition root (§3.2 of postgres-sql.md).
/// </summary>
public static class RelaySecretsServiceCollectionExtensions
{
    /// <summary>
    /// Validates the options eagerly (files readable, strict lengths, public key
    /// derives to the expected identity when pinned) and registers
    /// <see cref="IRelaySigningKeyProvider"/> and
    /// <see cref="IRelayServerSecretParamsProvider"/> as singletons backed by the
    /// configured files. Complements <c>AddPercolatorRelayPostgresPersistence</c>,
    /// which deliberately does not supply root secrets.
    /// </summary>
    public static IServiceCollection AddConfigFileRelaySecrets(
        this IServiceCollection services, RelaySecretsOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        // Factory (not instance) registration: DI disposes disposable objects it
        // creates via factory, so the provider's cached private key is zeroized at
        // host shutdown — an AddSingleton(instance) registration would never be disposed.
        services.AddSingleton<IRelaySigningKeyProvider>(_ => new ConfigFileRelaySigningKeyProvider(options));
        services.AddSingleton<IRelayServerSecretParamsProvider>(_ => new ConfigFileRelayServerSecretParamsProvider(options));
        return services;
    }
}
