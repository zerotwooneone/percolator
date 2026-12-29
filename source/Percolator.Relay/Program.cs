namespace Percolator.Relay;

using System;
using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Percolator.Application.Hosting;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Relay.Adapters.Cli;
using Percolator.Relay.Adapters.Environment;
using Percolator.Relay.Adapters.Secrets;
using Percolator.Relay.Composition;
using Percolator.Relay.Domain;

/// <summary>
/// Thin root dispatcher (§1.3, §2.6): argv split → per-verb bind/compose →
/// <see cref="DomainResult"/> → <see cref="ExitCodeMapper"/>. No business logic
/// lives here. Exit code 1 is deliberately unassigned — an unhandled crash can
/// never collide with a mapped domain outcome.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        try
        {
            return await RunAsync(args, new SystemEnvVarSource()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(
                $"error={RelayHostErrorCodes.StartupFailed} Unexpected host failure: {ex.GetType().Name}: {ex.Message}");
            return (int)HostExitCode.StartupFailed;
        }
    }

    /// <summary>
    /// Dispatch core. The <see cref="IEnvVarSource"/> seam lets smoke tests drive
    /// the parse/binder boundary deterministically without mutating process env.
    /// </summary>
    internal static async Task<int> RunAsync(string[] argv, IEnvVarSource env, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(argv);
        ArgumentNullException.ThrowIfNull(env);

        var renderer = new ConsoleModerationRenderer(Console.Out, Console.Error);

        var parse = CliVerbParser.Parse(argv);
        if (parse.IsFailure)
        {
            renderer.RenderError(parse.Error);
            return ExitCodeMapper.Map(parse);
        }

        return parse.Value switch
        {
            ServeCliVerb => await RunServeAsync(env, renderer, ct).ConfigureAwait(false),
            InitCliVerb init => RunInit(init, renderer),
            IdentityCliVerb => RunIdentity(env, renderer),
            MigrateCliVerb => await RunMigrateAsync(env, renderer, ct).ConfigureAwait(false),
            HealthcheckCliVerb => await RunHealthcheckAsync(env, renderer, ct).ConfigureAwait(false),
            ListRegistrationsCliVerb or DecideRegistrationCliVerb =>
                await RunAdminAsync(env, parse.Value, renderer, ct).ConfigureAwait(false),
            _ => throw new UnreachableException($"Unhandled {nameof(CliVerb)} '{parse.Value.GetType().Name}'."),
        };
    }

    /// <summary><c>serve</c>: Phase-1 env binding → Phase-2 compose → lifecycle workflows → SIGTERM wait → teardown.</summary>
    private static async Task<int> RunServeAsync(
        IEnvVarSource env,
        ConsoleModerationRenderer renderer,
        CancellationToken ct)
    {
        var bound = ServeEnvBinder.Bind(env, new SecretFileReader());
        if (bound.IsFailure)
        {
            renderer.RenderError(bound.Error);
            return ExitCodeMapper.Map(bound);
        }

        IHost host;
        try
        {
            // AddPrivacyClampedLogging is applied to the outer builder inside
            // ServeComposition.Compose — the inner Kestrel WebApplication clamps
            // itself in KestrelPeerTransportServer.StartAsync (§3.6).
            host = ServeComposition.Compose(Host.CreateApplicationBuilder(), bound.Value);
        }
        catch (InvalidOperationException ex)
        {
            // The only realistic InvalidOperationException at compose time is
            // options validation — RelaySecretsOptions.Validate() inside
            // AddConfigFileRelaySecrets and this composition's identity
            // derivation — i.e. a mounted-secret defect. Postgres options were
            // already validated by the Phase-1 binder.
            renderer.RenderError(new DomainError(RelayHostErrorCodes.SecretFileUnreadable, ex.Message));
            return (int)HostExitCode.SecretLoadError;
        }

        using (host)
        {
            var context = host.Services.GetRequiredService<RelayLifecycleContext>();

            var startupResult = await host.Services
                .GetRequiredService<RelayStartupWorkflow>()
                .RunAsync(context, ct)
                .ConfigureAwait(false);
            if (startupResult.IsFailure)
            {
                // The workflow already rolled back started components in reverse order.
                renderer.RenderError(startupResult.Error);
                return ExitCodeMapper.Map(startupResult);
            }

            try
            {
                // Blocks on SIGINT/SIGTERM via the Generic Host's ConsoleLifetime.
                await host.WaitForShutdownAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // External cancellation — still run the orderly teardown below.
            }

            await host.Services
                .GetRequiredService<RelayShutdownWorkflow>()
                .RunAsync(context, CancellationToken.None)
                .ConfigureAwait(false);

            return (int)HostExitCode.Success;
        }
    }

    /// <summary>
    /// <c>admin registrations ...</c>: DB-only composition →
    /// <see cref="ModerationDispatch"/> → <see cref="ConsoleModerationRenderer"/>.
    /// Runs no migrations, binds no sockets, reads no root secrets.
    /// </summary>
    private static async Task<int> RunAdminAsync(
        IEnvVarSource env,
        CliVerb verb,
        ConsoleModerationRenderer renderer,
        CancellationToken ct)
    {
        var bound = AdminEnvBinder.Bind(env, new SecretFileReader());
        if (bound.IsFailure)
        {
            renderer.RenderError(bound.Error);
            return ExitCodeMapper.Map(bound);
        }

        var bundle = bound.Value;

        ServiceProvider provider;
        try
        {
            provider = AdminComposition.BuildProvider(bundle);
        }
        catch (InvalidOperationException ex)
        {
            // Composition-time options validation backstop (a binder-passing
            // Postgres config cannot realistically fail here, but treat it as a
            // config failure rather than a startup failure if it ever does).
            renderer.RenderError(new DomainError(RelayHostErrorCodes.ConfigInvalid, ex.Message));
            return (int)HostExitCode.ConfigurationError;
        }

        await using (provider.ConfigureAwait(false))
        {
            using var scope = provider.CreateScope();
            var dispatch = new ModerationDispatch(
                scope.ServiceProvider.GetRequiredService<IExchangeRegistrationModerationService>());

            return verb switch
            {
                ListRegistrationsCliVerb list =>
                    await DispatchListAsync(dispatch, list, bundle.RelayIdentityId, renderer, ct).ConfigureAwait(false),
                DecideRegistrationCliVerb decide =>
                    await DispatchDecisionAsync(dispatch, decide, bundle.RelayIdentityId, renderer, ct).ConfigureAwait(false),
                _ => throw new UnreachableException($"Unhandled admin {nameof(CliVerb)} '{verb.GetType().Name}'."),
            };
        }
    }

    /// <summary>
    /// <c>admin registrations list</c>. The service returns the list directly —
    /// not a <see cref="DomainResult"/> — so a thrown fault (e.g. DB unreachable)
    /// is mapped to <see cref="HostExitCode.DatabaseUnreachable"/>.
    /// </summary>
    private static async Task<int> DispatchListAsync(
        ModerationDispatch dispatch,
        ListRegistrationsCliVerb verb,
        PublicIdentityId relayIdentityId,
        ConsoleModerationRenderer renderer,
        CancellationToken ct)
    {
        try
        {
            var pending = await dispatch.DispatchAsync(verb, relayIdentityId, ct).ConfigureAwait(false);
            renderer.RenderPendingRegistrations(pending);
            return (int)HostExitCode.Success;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            renderer.RenderError(new DomainError(
                RelayHostErrorCodes.OperationCancelled,
                "Pending-registration read was cancelled."));
            return (int)HostExitCode.Cancelled;
        }
        catch (Exception ex)
        {
            renderer.RenderError(new DomainError(
                RelayHostErrorCodes.DbUnreachable,
                $"Pending-registration read failed: {ex.GetType().Name}: {ex.Message}"));
            return (int)HostExitCode.DatabaseUnreachable;
        }
    }

    /// <summary>
    /// <c>admin registrations approve|reject|block</c> — the service's
    /// <see cref="DomainResult"/> is mapped verbatim; a thrown persistence fault
    /// maps to <see cref="HostExitCode.DatabaseUnreachable"/>.
    /// </summary>
    private static async Task<int> DispatchDecisionAsync(
        ModerationDispatch dispatch,
        DecideRegistrationCliVerb verb,
        PublicIdentityId relayIdentityId,
        ConsoleModerationRenderer renderer,
        CancellationToken ct)
    {
        try
        {
            var result = await dispatch.DispatchAsync(verb, relayIdentityId, ct).ConfigureAwait(false);
            if (result.IsFailure)
            {
                renderer.RenderError(result.Error);
            }

            return ExitCodeMapper.Map(result);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            renderer.RenderError(new DomainError(
                RelayHostErrorCodes.OperationCancelled,
                "Moderation decision was cancelled."));
            return (int)HostExitCode.Cancelled;
        }
        catch (Exception ex)
        {
            renderer.RenderError(new DomainError(
                RelayHostErrorCodes.DbUnreachable,
                $"Moderation decision failed: {ex.GetType().Name}: {ex.Message}"));
            return (int)HostExitCode.DatabaseUnreachable;
        }
    }

    /// <summary>
    /// <c>init --out &lt;dir&gt;</c>: generates the signing keypair and zkgroup
    /// server-secret params as deployment-mounted files (mode <c>0400</c>),
    /// then prints the derived <c>RELAYIDENTITYID</c> — Docker-only bootstrap,
    /// no SDK required on the host.
    /// </summary>
    private static int RunInit(InitCliVerb verb, ConsoleModerationRenderer renderer)
    {
        var generated = RelaySecretGenerator.GenerateToDirectory(verb.OutputDirectory);
        if (generated.IsFailure)
        {
            renderer.RenderError(generated.Error);
            return ExitCodeMapper.Map(generated);
        }

        renderer.RenderKeyValue("wrote", verb.OutputDirectory.Path);
        renderer.RenderKeyValue("RELAYIDENTITYID", generated.Value);
        return (int)HostExitCode.Success;
    }

    /// <summary>
    /// <c>identity</c>: derives and prints <c>RELAYIDENTITYID</c> from the
    /// mounted <em>public</em> signing key (<c>SECRETS__SIGNINGPUBLICKEYFILE</c>)
    /// — private material is never required or read.
    /// </summary>
    private static int RunIdentity(IEnvVarSource env, ConsoleModerationRenderer renderer)
    {
        var identity = DeriveIdentityFromPublicKey(env);
        if (identity.IsFailure)
        {
            renderer.RenderError(identity.Error);
            return ExitCodeMapper.Map(identity);
        }

        renderer.RenderKeyValue("RELAYIDENTITYID", identity.Value);
        return (int)HostExitCode.Success;
    }

    private static DomainResult<PublicIdentityId> DeriveIdentityFromPublicKey(IEnvVarSource env)
    {
        var rawPath = EnvParsing.Optional(env, ServeEnvBinder.SigningPublicKeyFileKey);
        if (rawPath is null)
        {
            return DomainResult<PublicIdentityId>.Failure(new DomainError(
                RelayHostErrorCodes.ConfigMissing,
                $"Required environment variable {ServeEnvBinder.SigningPublicKeyFileKey} is not set."));
        }

        var path = MountedFilePath.Create(rawPath);
        if (path.IsFailure)
        {
            return DomainResult<PublicIdentityId>.Failure(path.Error);
        }

        var fileBytes = new SecretFileReader().ReadSecretBytes(path.Value);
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

        return DomainResult<PublicIdentityId>.Success(
            RelayRegistration.DeriveRelayIdentityId(IdentityKey.FromSpan(keyBytes)));
    }

    /// <summary>
    /// <c>migrate</c>: binds the Postgres surface only, composes the
    /// hosted-service-free provider, and runs <see cref="ApplyMigrationsStep"/>
    /// — the split-role DDL one-shot for Compose
    /// <c>service_completed_successfully</c> / k8s initContainer models.
    /// </summary>
    private static async Task<int> RunMigrateAsync(
        IEnvVarSource env,
        ConsoleModerationRenderer renderer,
        CancellationToken ct)
    {
        var bound = PostgresEnvBinder.Bind(env, new SecretFileReader());
        if (bound.IsFailure)
        {
            renderer.RenderError(bound.Error);
            return ExitCodeMapper.Map(bound);
        }

        try
        {
            var provider = MigrateComposition.BuildProvider(bound.Value);
            await using (provider.ConfigureAwait(false))
            {
                using var scope = provider.CreateScope();
                var migrator = scope.ServiceProvider.GetRequiredService<IRelayDatabaseMigrator>();
                var result = await new ApplyMigrationsStep(migrator)
                    .ExecuteAsync(new RelayLifecycleContext(), ct)
                    .ConfigureAwait(false);
                if (result.IsFailure)
                {
                    renderer.RenderError(result.Error);
                }

                return ExitCodeMapper.Map(result);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            renderer.RenderError(new DomainError(
                RelayHostErrorCodes.OperationCancelled,
                "Migration run was cancelled."));
            return (int)HostExitCode.Cancelled;
        }
        catch (Exception ex)
        {
            renderer.RenderError(new DomainError(
                RelayHostErrorCodes.DbUnreachable,
                $"Migration run failed: {ex.GetType().Name}: {ex.Message}"));
            return (int)HostExitCode.DatabaseUnreachable;
        }
    }

    /// <summary>
    /// <c>healthcheck</c>: opens a local TCP connection to the transport
    /// listener on <c>127.0.0.1</c> (<c>TRANSPORT__PORT</c>, default
    /// <c>5100</c>) — a liveness probe that needs no procps/HTTP surface
    /// inside the minimal runtime-deps image.
    /// </summary>
    private static async Task<int> RunHealthcheckAsync(
        IEnvVarSource env,
        ConsoleModerationRenderer renderer,
        CancellationToken ct)
    {
        var port = EnvParsing.OptionalPort(env, ServeEnvBinder.TransportPortKey, 5100);
        if (port.IsFailure)
        {
            renderer.RenderError(port.Error);
            return ExitCodeMapper.Map(port);
        }

        try
        {
            // Bounded connect: a manual invocation must not hang on the OS TCP
            // timeout when the listener is absent (Docker's own --timeout=5s
            // still applies when the image HEALTHCHECK calls this).
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));

            using var client = new TcpClient();
            await client.ConnectAsync(System.Net.IPAddress.Loopback, port.Value, timeoutCts.Token).ConfigureAwait(false);
            return (int)HostExitCode.Success;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            renderer.RenderError(new DomainError(
                RelayHostErrorCodes.OperationCancelled,
                "Healthcheck probe was cancelled."));
            return (int)HostExitCode.Cancelled;
        }
        catch (OperationCanceledException)
        {
            renderer.RenderError(new DomainError(
                RelayHostErrorCodes.HealthcheckFailed,
                $"Transport listener on 127.0.0.1:{port.Value} timed out during probe."));
            return (int)HostExitCode.Unhealthy;
        }
        catch (Exception ex) when (ex is SocketException or InvalidOperationException)
        {
            renderer.RenderError(new DomainError(
                RelayHostErrorCodes.HealthcheckFailed,
                $"Transport listener on 127.0.0.1:{port.Value} did not accept a probe connection."));
            return (int)HostExitCode.Unhealthy;
        }
    }
}
