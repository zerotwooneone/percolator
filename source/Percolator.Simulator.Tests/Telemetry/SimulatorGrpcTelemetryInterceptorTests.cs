using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.Extensions.Time.Testing;
using NUnit.Framework;
using Percolator.Simulator.Features.Telemetry;

namespace Percolator.Simulator.Tests.Telemetry;

[TestFixture]
public sealed class SimulatorGrpcTelemetryInterceptorTests
{
    private sealed class TestTelemetrySink : IProtocolTelemetrySink
    {
        public List<ProtocolTelemetryEvent> Events = new();
        public void Record(ProtocolTelemetryEvent telemetryEvent) => Events.Add(telemetryEvent);
    }

    private static ClientInterceptorContext<string, string> CreateContext()
    {
        var method = new Method<string, string>(
            MethodType.Unary,
            "TestService",
            "TestMethod",
            Marshallers.StringMarshaller,
            Marshallers.StringMarshaller);
        return new ClientInterceptorContext<string, string>(method, "localhost:5100", new CallOptions());
    }

    [Test]
    public async Task Client_interceptor_records_telemetry_event_on_successful_call()
    {
        var fakeTime = new FakeTimeProvider();
        fakeTime.SetUtcNow(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        var sink = new TestTelemetrySink();
        var interceptor = new SimulatorGrpcTelemetryClientInterceptor(sink, "AlicePersona", fakeTime);

        Interceptor.AsyncUnaryCallContinuation<string, string> continuation = (req, ctx) =>
        {
            fakeTime.Advance(TimeSpan.FromMilliseconds(42));
            return new AsyncUnaryCall<string>(
                Task.FromResult("pong"),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        };

        var call = interceptor.AsyncUnaryCall("ping", CreateContext(), continuation);
        var result = await call.ResponseAsync;

        result.Should().Be("pong");
        sink.Events.Should().HaveCount(1);
        var recorded = sink.Events[0];
        recorded.SourceLabel.Should().Be("AlicePersona");
        recorded.DestinationLabel.Should().Be("localhost:5100");
        recorded.RpcOrEventName.Should().Be("TestMethod");
        recorded.StatusText.Should().Be("OK");
        recorded.IsError.Should().BeFalse();
        recorded.DurationMs.Should().Be(42);
    }

    [Test]
    public async Task Client_interceptor_records_telemetry_event_on_rpc_exception()
    {
        var fakeTime = new FakeTimeProvider();
        var sink = new TestTelemetrySink();
        var interceptor = new SimulatorGrpcTelemetryClientInterceptor(sink, "AlicePersona", fakeTime);

        Interceptor.AsyncUnaryCallContinuation<string, string> continuation = (req, ctx) =>
        {
            return new AsyncUnaryCall<string>(
                Task.FromException<string>(new RpcException(new Status(StatusCode.NotFound, "Mailbox Not Found"))),
                Task.FromResult(new Metadata()),
                () => new Status(StatusCode.NotFound, "Mailbox Not Found"),
                () => new Metadata(),
                () => { });
        };

        var call = interceptor.AsyncUnaryCall("ping", CreateContext(), continuation);
        var act = async () => await call.ResponseAsync;

        await act.Should().ThrowAsync<RpcException>();
        sink.Events.Should().HaveCount(1);
        var recorded = sink.Events[0];
        recorded.IsError.Should().BeTrue();
        recorded.StatusText.Should().Contain("NotFound");
    }
}
