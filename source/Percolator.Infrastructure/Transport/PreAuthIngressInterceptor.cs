namespace Percolator.Infrastructure.Transport;

using System;
using System.Net;
using System.Threading.Tasks;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.AspNetCore.Http;
using Percolator.Domain.Delivery.Ports;

/// <summary>
/// Connection-fairness gate at the gRPC edge: every inbound call consumes one
/// permit from the source's blinded-IP ingress bucket before any handler or
/// credential work runs. Streaming calls additionally run the auth-failure
/// window inside the endpoint's first-frame authentication.
/// </summary>
public sealed class PreAuthIngressInterceptor : Interceptor
{
    private readonly IPreAuthRateLimiter _rateLimiter;

    public PreAuthIngressInterceptor(IPreAuthRateLimiter rateLimiter)
    {
        _rateLimiter = rateLimiter ?? throw new ArgumentNullException(nameof(rateLimiter));
    }

    public override Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request,
        ServerCallContext context,
        UnaryServerMethod<TRequest, TResponse> continuation)
    {
        if (!_rateLimiter.TryConsume(ResolveRemoteIp(context)))
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded."));
        }

        return continuation(request, context);
    }

    public override Task ServerStreamingServerHandler<TRequest, TResponse>(
        TRequest request,
        IServerStreamWriter<TResponse> responseStream,
        ServerCallContext context,
        ServerStreamingServerMethod<TRequest, TResponse> continuation)
    {
        if (!_rateLimiter.TryConsume(ResolveRemoteIp(context)))
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded."));
        }

        return continuation(request, responseStream, context);
    }

    public override Task<TResponse> ClientStreamingServerHandler<TRequest, TResponse>(
        IAsyncStreamReader<TRequest> requestStream,
        ServerCallContext context,
        ClientStreamingServerMethod<TRequest, TResponse> continuation)
    {
        if (!_rateLimiter.TryConsume(ResolveRemoteIp(context)))
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded."));
        }

        return continuation(requestStream, context);
    }

    public override Task DuplexStreamingServerHandler<TRequest, TResponse>(
        IAsyncStreamReader<TRequest> requestStream,
        IServerStreamWriter<TResponse> responseStream,
        ServerCallContext context,
        DuplexStreamingServerMethod<TRequest, TResponse> continuation)
    {
        if (!_rateLimiter.TryConsume(ResolveRemoteIp(context)))
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded."));
        }

        return continuation(requestStream, responseStream, context);
    }

    private static IPAddress? ResolveRemoteIp(ServerCallContext context)
    {
        try
        {
            return context.GetHttpContext()?.Connection.RemoteIpAddress;
        }
        catch
        {
            return null;
        }
    }
}
