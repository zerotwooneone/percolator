namespace Percolator.Infrastructure.Transport;

using System;
using System.Net;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using Grpc.AspNetCore.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Percolator.Application.Ports;
using Percolator.Domain.Delivery.Ports;
using Percolator.Infrastructure.DependencyInjection;
using Percolator.Infrastructure.Transport.Endpoints;

public sealed class KestrelPeerTransportServer : IPeerTransportServer, IHostedService
{
    private readonly ITransportCertificateProvider _certificateProvider;
    private readonly IServiceProvider _serviceProvider;
    private readonly PeerTransportServerOptions _options;
    private readonly ILogger<KestrelPeerTransportServer>? _logger;
    private readonly object _lock = new();

    private WebApplication? _app;
    private bool _isRunning;
    private bool _disposed;

    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _isRunning;
            }
        }
    }

    public PortNumber? BoundPort { get; private set; }
    public IPAddress? BoundAddress { get; private set; }

    public KestrelPeerTransportServer(
        ITransportCertificateProvider certificateProvider,
        IServiceProvider serviceProvider,
        PeerTransportServerOptions options,
        ILogger<KestrelPeerTransportServer>? logger = null)
    {
        _certificateProvider = certificateProvider ?? throw new ArgumentNullException(nameof(certificateProvider));
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger;
    }

    public async Task StartAsync(
        IPAddress? bindAddress = null,
        PortNumber? preferredPort = null,
        CancellationToken ct = default)
    {
        var targetBindAddress = bindAddress ?? _options.BindAddress;
        ArgumentNullException.ThrowIfNull(targetBindAddress);

        var cert = await _certificateProvider.GetOrCreateServerCertificateAsync(ct).ConfigureAwait(false);

        WebApplication app;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isRunning)
            {
                return;
            }

            var requestedPort = preferredPort?.Value ?? 0;
            var builder = WebApplication.CreateBuilder();

            // The inner WebApplication owns its own ILoggingBuilder — the outer host's
            // privacy clamp cannot reach it, so the Warning floor is re-applied here.
            builder.Logging.AddPrivacyClampedLogging();

            builder.WebHost.ConfigureKestrel(options =>
            {
                ApplyTransportLimits(_options, options.Limits);
                options.Listen(targetBindAddress, requestedPort, listenOptions =>
                {
                    listenOptions.Protocols = HttpProtocols.Http2;
                    listenOptions.UseHttps(cert, httpsOptions =>
                    {
                        httpsOptions.SslProtocols = SslProtocols.Tls13;
                        ApplyTlsLimits(_options, httpsOptions);
                    });
                });
            });

            builder.Services.AddSingleton(_serviceProvider.GetRequiredService<IPreAuthRateLimiter>());

            builder.Services.AddGrpc(grpcOptions =>
            {
                ApplyGrpcLimits(_options, grpcOptions);
                grpcOptions.Interceptors.Add<PreAuthIngressInterceptor>();
            });

            // Bridge endpoint activation to the parent Stage 2 DI container per request
            builder.Services.AddSingleton<IGrpcServiceActivator<UnauthenticatedDeliveryEndpoint>>(
                new ParentContainerServiceActivator<UnauthenticatedDeliveryEndpoint>(_serviceProvider));
            builder.Services.AddSingleton<IGrpcServiceActivator<AuthenticatedRelayEndpoint>>(
                new ParentContainerServiceActivator<AuthenticatedRelayEndpoint>(_serviceProvider));
            builder.Services.AddSingleton<IGrpcServiceActivator<AnonymousGroupRelayEndpoint>>(
                new ParentContainerServiceActivator<AnonymousGroupRelayEndpoint>(_serviceProvider));
            builder.Services.AddSingleton<IGrpcServiceActivator<ExchangeSwarmTrackerEndpoint>>(
                new ParentContainerServiceActivator<ExchangeSwarmTrackerEndpoint>(_serviceProvider));
            builder.Services.AddSingleton<IGrpcServiceActivator<ExchangeTransferPipeEndpoint>>(
                new ParentContainerServiceActivator<ExchangeTransferPipeEndpoint>(_serviceProvider));

            app = builder.Build();
            app.MapGrpcService<UnauthenticatedDeliveryEndpoint>();
            app.MapGrpcService<AuthenticatedRelayEndpoint>();
            app.MapGrpcService<AnonymousGroupRelayEndpoint>();
            app.MapGrpcService<ExchangeSwarmTrackerEndpoint>();
            app.MapGrpcService<ExchangeTransferPipeEndpoint>();

            _app = app;
        }

        try
        {
            await app.StartAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            lock (_lock)
            {
                _app = null;
                _isRunning = false;
                BoundPort = null;
                BoundAddress = null;
            }
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        lock (_lock)
        {
            _isRunning = true;
            BoundAddress = targetBindAddress;

            var server = app.Services.GetService<IServer>();
            var addressFeature = server?.Features.Get<IServerAddressesFeature>();
            if (addressFeature != null)
            {
                foreach (var address in addressFeature.Addresses)
                {
                    if (Uri.TryCreate(address, UriKind.Absolute, out var uri))
                    {
                        BoundPort = new PortNumber(uri.Port);
                        if (IPAddress.TryParse(uri.Host, out var parsedIp))
                        {
                            BoundAddress = parsedIp;
                        }
                        break;
                    }
                }
            }
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        WebApplication? appToStop;
        lock (_lock)
        {
            if (!_isRunning || _app == null)
            {
                return;
            }

            appToStop = _app;
            _app = null;
            _isRunning = false;
            BoundPort = null;
            BoundAddress = null;
        }

        try
        {
            await appToStop.StopAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            await appToStop.DisposeAsync().ConfigureAwait(false);
        }
    }

    Task IHostedService.StartAsync(CancellationToken cancellationToken)
    {
        return StartAsync(_options.BindAddress, ct: cancellationToken);
    }

    Task IHostedService.StopAsync(CancellationToken cancellationToken)
    {
        return StopAsync(ct: cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        await StopAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Applies the configured H-1 bounds to Kestrel's limits. Every unset
    /// (<c>null</c>) option field leaves the corresponding framework default untouched.
    /// </summary>
    internal static void ApplyTransportLimits(PeerTransportServerOptions options, KestrelServerLimits limits)
    {
        if (options.MaxConcurrentConnections is { } maxConcurrentConnections)
        {
            limits.MaxConcurrentConnections = maxConcurrentConnections;
        }

        var http2 = options.Http2;
        if (http2.MaxStreamsPerConnection is { } maxStreamsPerConnection)
        {
            limits.Http2.MaxStreamsPerConnection = maxStreamsPerConnection;
        }

        if (http2.InitialConnectionWindowSize is { } initialConnectionWindowSize)
        {
            limits.Http2.InitialConnectionWindowSize = initialConnectionWindowSize;
        }

        if (http2.InitialStreamWindowSize is { } initialStreamWindowSize)
        {
            limits.Http2.InitialStreamWindowSize = initialStreamWindowSize;
        }

        if (http2.KeepAlivePingDelay is { } keepAlivePingDelay)
        {
            limits.Http2.KeepAlivePingDelay = keepAlivePingDelay;
        }

        if (http2.KeepAlivePingTimeout is { } keepAlivePingTimeout)
        {
            limits.Http2.KeepAlivePingTimeout = keepAlivePingTimeout;
        }

        if (options.RequestHeadersTimeout is { } requestHeadersTimeout)
        {
            limits.RequestHeadersTimeout = requestHeadersTimeout;
        }

        if (options.KeepAliveTimeout is { } keepAliveTimeout)
        {
            limits.KeepAliveTimeout = keepAliveTimeout;
        }

        if (options.MaxRequestHeaderCount is { } maxRequestHeaderCount)
        {
            limits.MaxRequestHeaderCount = maxRequestHeaderCount;
        }

        if (options.MaxRequestHeadersTotalSize is { } maxRequestHeadersTotalSize)
        {
            limits.MaxRequestHeadersTotalSize = maxRequestHeadersTotalSize;
        }
    }

    /// <summary>
    /// Applies the configured TLS bounds to the per-endpoint HTTPS adapter options.
    /// Unset option fields keep the framework defaults (a null
    /// <c>TlsHandshakeTimeout</c> preserves the 10 s framework ceiling).
    /// </summary>
    internal static void ApplyTlsLimits(PeerTransportServerOptions options, HttpsConnectionAdapterOptions httpsOptions)
    {
        if (options.TlsHandshakeTimeout is { } tlsHandshakeTimeout)
        {
            httpsOptions.HandshakeTimeout = tlsHandshakeTimeout;
        }
    }

    /// <summary>
    /// Applies the configured gRPC bounds. Unset option fields keep the framework
    /// defaults (null <c>MaxReceiveMessageSize</c> on the options preserves the
    /// 4 MiB framework ceiling rather than unbounding it).
    /// </summary>
    internal static void ApplyGrpcLimits(PeerTransportServerOptions options, GrpcServiceOptions grpcOptions)
    {
        if (options.MaxReceiveMessageSize is { } maxReceiveMessageSize)
        {
            grpcOptions.MaxReceiveMessageSize = maxReceiveMessageSize;
        }
    }

    private sealed class ParentContainerServiceActivator<TService> : IGrpcServiceActivator<TService> where TService : class
    {
        private readonly IServiceProvider _parentProvider;

        public ParentContainerServiceActivator(IServiceProvider parentProvider)
        {
            _parentProvider = parentProvider;
        }

        public GrpcActivatorHandle<TService> Create(IServiceProvider serviceProvider)
        {
            var scope = _parentProvider.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<TService>();
            return new GrpcActivatorHandle<TService>(service, true, scope);
        }

        public ValueTask ReleaseAsync(GrpcActivatorHandle<TService> handle)
        {
            if (handle.State is IAsyncDisposable asyncDisposable)
            {
                return asyncDisposable.DisposeAsync();
            }

            if (handle.State is IDisposable disposable)
            {
                disposable.Dispose();
            }

            return ValueTask.CompletedTask;
        }
    }
}
