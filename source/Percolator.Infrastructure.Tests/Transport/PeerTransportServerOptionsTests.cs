namespace Percolator.Infrastructure.Tests.Transport;

using System;
using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Grpc.AspNetCore.Server;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Percolator.Application.Ports;
using Percolator.Domain.Delivery.Ports;
using Percolator.Infrastructure.Common;
using Percolator.Infrastructure.Transport;

[TestFixture]
public sealed class PeerTransportServerOptionsTests
{
    [Test]
    public void Defaults_LeaveKestrelAndGrpcFrameworkLimitsUntouched()
    {
        var baselineKestrel = new KestrelServerOptions();
        var appliedKestrel = new KestrelServerOptions();
        var grpc = new GrpcServiceOptions();
        var baselineGrpcMaxReceive = grpc.MaxReceiveMessageSize;

        var options = new PeerTransportServerOptions();
        KestrelPeerTransportServer.ApplyTransportLimits(options, appliedKestrel.Limits);
        KestrelPeerTransportServer.ApplyGrpcLimits(options, grpc);

        appliedKestrel.Limits.MaxConcurrentConnections.Should().Be(baselineKestrel.Limits.MaxConcurrentConnections);
        appliedKestrel.Limits.Http2.MaxStreamsPerConnection.Should().Be(baselineKestrel.Limits.Http2.MaxStreamsPerConnection);
        appliedKestrel.Limits.Http2.InitialConnectionWindowSize.Should().Be(baselineKestrel.Limits.Http2.InitialConnectionWindowSize);
        appliedKestrel.Limits.Http2.InitialStreamWindowSize.Should().Be(baselineKestrel.Limits.Http2.InitialStreamWindowSize);
        appliedKestrel.Limits.Http2.KeepAlivePingDelay.Should().Be(baselineKestrel.Limits.Http2.KeepAlivePingDelay);
        appliedKestrel.Limits.Http2.KeepAlivePingTimeout.Should().Be(baselineKestrel.Limits.Http2.KeepAlivePingTimeout);
        grpc.MaxReceiveMessageSize.Should().Be(baselineGrpcMaxReceive);
    }

    [Test]
    public void ConfiguredBounds_AreAppliedToKestrelLimits()
    {
        var options = new PeerTransportServerOptions { MaxConcurrentConnections = 512 };
        options.Http2.MaxStreamsPerConnection = 64;
        options.Http2.InitialConnectionWindowSize = 1024 * 1024;
        options.Http2.InitialStreamWindowSize = 256 * 1024;
        options.Http2.KeepAlivePingDelay = TimeSpan.FromSeconds(30);
        options.Http2.KeepAlivePingTimeout = TimeSpan.FromSeconds(10);

        var limits = new KestrelServerOptions().Limits;
        KestrelPeerTransportServer.ApplyTransportLimits(options, limits);

        limits.MaxConcurrentConnections.Should().Be(512);
        limits.Http2.MaxStreamsPerConnection.Should().Be(64);
        limits.Http2.InitialConnectionWindowSize.Should().Be(1024 * 1024);
        limits.Http2.InitialStreamWindowSize.Should().Be(256 * 1024);
        limits.Http2.KeepAlivePingDelay.Should().Be(TimeSpan.FromSeconds(30));
        limits.Http2.KeepAlivePingTimeout.Should().Be(TimeSpan.FromSeconds(10));
    }

    [Test]
    public void MaxReceiveMessageSize_WhenConfigured_IsAppliedToGrpcOptions()
    {
        var grpc = new GrpcServiceOptions();
        KestrelPeerTransportServer.ApplyGrpcLimits(
            new PeerTransportServerOptions { MaxReceiveMessageSize = 8 * 1024 * 1024 },
            grpc);

        grpc.MaxReceiveMessageSize.Should().Be(8 * 1024 * 1024);
    }

    [Test]
    public void TlsHandshakeTimeout_WhenConfigured_IsAppliedToHttpsOptions()
    {
        var https = new HttpsConnectionAdapterOptions();
        var baseline = https.HandshakeTimeout;

        KestrelPeerTransportServer.ApplyTlsLimits(new PeerTransportServerOptions(), https);
        https.HandshakeTimeout.Should().Be(baseline);

        KestrelPeerTransportServer.ApplyTlsLimits(
            new PeerTransportServerOptions { TlsHandshakeTimeout = TimeSpan.FromSeconds(5) }, https);
        https.HandshakeTimeout.Should().Be(TimeSpan.FromSeconds(5));
    }

    [Test]
    public async Task StartAsync_WithAllBoundsConfigured_StillBindsAndStops()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITransportCertificateProvider, InMemoryTransportCertificateProvider>();
        services.AddSingleton<IPreAuthRateLimiter>(
            new InMemoryPreAuthRateLimiter(new PreAuthRateLimiterOptions(), new SystemDateTimeProvider()));
        var sp = services.BuildServiceProvider();
        var cert = sp.GetRequiredService<ITransportCertificateProvider>();

        var options = new PeerTransportServerOptions
        {
            BindAddress = IPAddress.Loopback,
            MaxConcurrentConnections = 256,
            MaxReceiveMessageSize = 4 * 1024 * 1024
        };
        options.Http2.MaxStreamsPerConnection = 32;
        options.Http2.InitialConnectionWindowSize = 1024 * 1024;
        options.Http2.InitialStreamWindowSize = 256 * 1024;
        options.Http2.KeepAlivePingDelay = TimeSpan.FromSeconds(30);
        options.Http2.KeepAlivePingTimeout = TimeSpan.FromSeconds(10);

        await using var server = new KestrelPeerTransportServer(cert, sp, options);
        await server.StartAsync(IPAddress.Loopback, new PortNumber(0));

        server.IsRunning.Should().BeTrue();
        server.BoundPort.Should().NotBeNull();
        server.BoundAddress.Should().Be(IPAddress.Loopback);

        await server.StopAsync();
        server.IsRunning.Should().BeFalse();
    }
}
