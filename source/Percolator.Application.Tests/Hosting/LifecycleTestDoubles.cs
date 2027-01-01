namespace Percolator.Application.Tests.Hosting;

using System.Net;
using Percolator.Application.Hosting;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Hand-written recording doubles for the shared relay lifecycle engine. Each
/// appends to a shared <see cref="List{String}"/> so tests assert invocation
/// SEQUENCES and <see cref="DomainError.Code"/> values — never mock-verify
/// counts or description strings.
/// </summary>
internal sealed class RecordingComponentStep : IRelayLifecycleStep
{
    private readonly List<string> _log;
    private readonly DomainResult _result;

    public RecordingComponentStep(string name, List<string> log, DomainResult? result = null)
    {
        Name = name;
        _log = log;
        _result = result ?? DomainResult.Success();
    }

    public string Name { get; }

    public Task<DomainResult> ExecuteAsync(RelayLifecycleContext context, CancellationToken ct = default)
    {
        _log.Add($"start:{Name}");
        if (_result.IsSuccess)
        {
            context.StartedComponents.Push(new RecordingHandle(Name, _log));
        }

        return Task.FromResult(_result);
    }
}

internal sealed class CancellingStep(string name) : IRelayLifecycleStep
{
    public string Name { get; } = name;

    public Task<DomainResult> ExecuteAsync(RelayLifecycleContext context, CancellationToken ct = default)
        => throw new OperationCanceledException(ct);
}

internal sealed class ThrowingStep : IRelayLifecycleStep
{
    private readonly List<string> _log;

    public ThrowingStep(string name, List<string> log)
    {
        Name = name;
        _log = log;
    }

    public string Name { get; }

    public Task<DomainResult> ExecuteAsync(RelayLifecycleContext context, CancellationToken ct = default)
    {
        _log.Add($"throw:{Name}");
        throw new InvalidOperationException($"Step '{Name}' faulted.");
    }
}

internal sealed class RecordingHandle : ILifecycleHandle
{
    private readonly string _name;
    private readonly List<string> _log;

    public RecordingHandle(string name, List<string> log)
    {
        _name = name;
        _log = log;
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        _log.Add($"stop:{_name}");
        return Task.CompletedTask;
    }
}

/// <summary>
/// A handle that honors the stop token: under a cancelled token the stop is
/// skipped (the token throws before the log write) — the shape that made the
/// caller-ct rollback leak components before the CancellationToken.None fix.
/// </summary>
internal sealed class CancellationHonoringHandle : ILifecycleHandle
{
    private readonly string _name;
    private readonly List<string> _log;

    public CancellationHonoringHandle(string name, List<string> log)
    {
        _name = name;
        _log = log;
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _log.Add($"stop:{_name}");
        return Task.CompletedTask;
    }
}

internal sealed class ThrowingHandle : ILifecycleHandle
{
    private readonly string _name;
    private readonly List<string> _log;

    public ThrowingHandle(string name, List<string> log)
    {
        _name = name;
        _log = log;
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        _log.Add($"stop:{_name}");
        throw new InvalidOperationException($"Handle '{_name}' teardown fault.");
    }
}

internal sealed class RecordingMigrator : IRelayDatabaseMigrator
{
    private readonly List<string> _log;

    public RecordingMigrator(List<string> log)
    {
        _log = log;
    }

    public int CallCount { get; private set; }

    public Task MigrateAsync(CancellationToken cancellationToken = default)
    {
        CallCount++;
        _log.Add("migrate");
        return Task.CompletedTask;
    }
}

internal sealed class RecordingStunPort : IStunResponderPort
{
    private readonly List<string> _log;

    public RecordingStunPort(List<string> log)
    {
        _log = log;
    }

    public int StartCallCount { get; private set; }
    public int StopCallCount { get; private set; }
    public IPEndPoint? BoundEndpoint { get; } = new IPEndPoint(IPAddress.Loopback, 3478);

    public Task StartAsync(CancellationToken ct = default)
    {
        StartCallCount++;
        _log.Add("stun:start");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        StopCallCount++;
        _log.Add("stun:stop");
        return Task.CompletedTask;
    }
}

internal sealed class RecordingTransportServer : IPeerTransportServer
{
    private readonly List<string> _log;

    public RecordingTransportServer(List<string> log)
    {
        _log = log;
    }

    public bool IsRunning { get; private set; }
    public PortNumber? BoundPort { get; private set; }
    public IPAddress? BoundAddress { get; private set; }
    public IPAddress? StartedBindAddress { get; private set; }
    public PortNumber? StartedPreferredPort { get; private set; }
    public int StartCallCount { get; private set; }
    public int StopCallCount { get; private set; }

    public Task StartAsync(
        IPAddress? bindAddress = null,
        PortNumber? preferredPort = null,
        CancellationToken ct = default)
    {
        StartCallCount++;
        IsRunning = true;
        StartedBindAddress = bindAddress;
        StartedPreferredPort = preferredPort;
        BoundAddress = bindAddress;
        BoundPort = preferredPort ?? new PortNumber(0);
        _log.Add("transport:start");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        StopCallCount++;
        IsRunning = false;
        _log.Add("transport:stop");
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class RecordingSigningKeyProvider : IRelaySigningKeyProvider
{
    private readonly PublicIdentityId _identityId;
    private readonly IdentityKey _publicKey;
    private readonly List<string> _log;

    public RecordingSigningKeyProvider(PublicIdentityId identityId, IdentityKey publicKey, List<string> log)
    {
        _identityId = identityId;
        _publicKey = publicKey;
        _log = log;
    }

    public int LookupCount { get; private set; }

    public Task<IdentityKey?> GetSigningPublicKeyAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default)
    {
        LookupCount++;
        _log.Add("identity:lookup");
        return Task.FromResult<IdentityKey?>(relayIdentityId == _identityId ? _publicKey : null);
    }

    public Task<EphemeralPrivateKey?> GetSigningPrivateKeyAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default) =>
        Task.FromResult<EphemeralPrivateKey?>(null);
}

internal sealed class RecordingServerSecretParamsProvider : IServerSecretParamsProvider
{
    private readonly List<string> _log;
    private readonly ServerSecretParamsBytes _params =
        ServerSecretParamsBytes.FromSpan(new byte[] { 0xA5, 0x5A, 0x01, 0x02 });

    public RecordingServerSecretParamsProvider(List<string> log)
    {
        _log = log;
    }

    public Exception? Fault { get; set; }
    public int CallCount { get; private set; }
    public PublicIdentityId LastRelayIdentityId { get; private set; }

    public Task<ServerSecretParamsBytes> GetOrCreateAsync(
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        CallCount++;
        LastRelayIdentityId = relayIdentityId;
        _log.Add("params:load");
        if (Fault is not null)
        {
            throw Fault;
        }

        return Task.FromResult(_params);
    }
}
