namespace Percolator.Relay.Composition;

using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Percolator.Application.Hosting;
using Percolator.Infrastructure.DependencyInjection;
using Percolator.Infrastructure.Postgres.DependencyInjection;
using Percolator.Relay.Adapters.Environment;

/// <summary>
/// The <c>admin</c> composition root (§1.1 #5, §2.6): a DB-only provider —
/// the Postgres persistence slice <em>minus</em> the hosted pruners, plus
/// <see cref="IExchangeRegistrationModerationService"/>. It deliberately
/// registers no secrets, STUN, blob, or transport surface: the raw
/// <see cref="ServiceProvider"/> runs no migrations, binds no sockets, and
/// starts nothing — the moderation calls traverse
/// <see cref="Percolator.Domain.Delivery.Ports.IPendingMailboxRegistrationRepository"/>
/// directly and decisions latch in Postgres (D-2).
/// </summary>
internal static class AdminComposition
{
    public static ServiceProvider BuildProvider(AdminBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);

        var services = new ServiceCollection();

        // Framework logging exists here only for the persistence slice (EF
        // internal plumbing) — the same privacy floor applies.
        services.AddLogging(logging => logging.AddPrivacyClampedLogging());

        // PostgresRelayStorageOptions.Validate() runs inside the extension as a
        // defense-in-depth backstop; the binder already validated every bound.
        services.AddPercolatorRelayPostgresPersistence(bundle.Postgres);

        // The admin verb is a cold-path one-shot: hosted pruners are excluded at
        // registration time — not merely never started — so the admin registry
        // provably contains no background lifecycle surface (§1.1 #5, §4.3).
        services.RemoveAll<IHostedService>();

        services.AddScoped<IExchangeRegistrationModerationService, ExchangeRegistrationModerationService>();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
        });
    }
}
