using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.Extensions.Time.Testing;
using NUnit.Framework;
using Percolator.Simulator.Features.Chaos;

namespace Percolator.Simulator.Tests.Chaos;

[TestFixture]
public sealed class NetworkControlGrpcInterceptorTests
{
    private sealed class TestPolicyProvider : INetworkControlPolicyProvider
    {
        public bool IsTrafficPaused { get; set; }
        public int LatencyMs { get; set; }
        public int JitterMs { get; set; }
        public int PacketDropPercent { get; set; }

        public TaskCompletionSource<bool> PauseTcs = new();

        public async Task WaitIfPausedAsync(CancellationToken ct = default)
        {
            if (IsTrafficPaused)
            {
                await PauseTcs.Task.WaitAsync(ct);
            }
        }
    }

    private static ClientInterceptorContext<string, string> CreateContext(CancellationToken ct = default)
    {
        var method = new Method<string, string>(
            MethodType.Unary,
            "TestService",
            "TestMethod",
            Marshallers.StringMarshaller,
            Marshallers.StringMarshaller);
        return new ClientInterceptorContext<string, string>(method, "localhost", new CallOptions(cancellationToken: ct));
    }

    [Test]
    public async Task Invokes_continuation_normally_when_policy_is_idle()
    {
        var fakeTime = new FakeTimeProvider();
        var policy = new TestPolicyProvider();
        var interceptor = new NetworkControlGrpcInterceptor(policy, fakeTime);

        var called = false;
        Interceptor.AsyncUnaryCallContinuation<string, string> continuation = (req, ctx) =>
        {
            called = true;
            return new AsyncUnaryCall<string>(
                Task.FromResult("response"),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        };

        var call = interceptor.AsyncUnaryCall("request", CreateContext(), continuation);
        var result = await call.ResponseAsync;

        called.Should().BeTrue();
        result.Should().Be("response");
    }

    [Test]
    public void Drops_packet_when_drop_rate_is_100_percent()
    {
        var fakeTime = new FakeTimeProvider();
        var policy = new TestPolicyProvider { PacketDropPercent = 100 };
        var interceptor = new NetworkControlGrpcInterceptor(policy, fakeTime);

        Interceptor.AsyncUnaryCallContinuation<string, string> continuation = (req, ctx) =>
        {
            return new AsyncUnaryCall<string>(
                Task.FromResult("response"),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        };

        var call = interceptor.AsyncUnaryCall("request", CreateContext(), continuation);
        var act = async () => await call.ResponseAsync;

        act.Should().ThrowAsync<RpcException>()
            .Where(ex => ex.StatusCode == StatusCode.Unavailable);
    }

    [Test]
    public async Task Pauses_traffic_until_resumed()
    {
        var fakeTime = new FakeTimeProvider();
        var policy = new TestPolicyProvider { IsTrafficPaused = true };
        var interceptor = new NetworkControlGrpcInterceptor(policy, fakeTime);

        Interceptor.AsyncUnaryCallContinuation<string, string> continuation = (req, ctx) =>
        {
            return new AsyncUnaryCall<string>(
                Task.FromResult("response"),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        };

        var call = interceptor.AsyncUnaryCall("request", CreateContext(), continuation);
        call.ResponseAsync.IsCompleted.Should().BeFalse();

        // Release pause
        policy.IsTrafficPaused = false;
        policy.PauseTcs.SetResult(true);

        var result = await call.ResponseAsync;
        result.Should().Be("response");
    }
}
