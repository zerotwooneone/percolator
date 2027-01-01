namespace Percolator.Infrastructure.Transport;

using System;
using System.Security.Cryptography;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;

/// <summary>
/// Process-wide rate limiters shared by every gRPC call scope. Both relay endpoints are
/// activated inside a fresh DI scope per call — constructing limiters in the endpoint
/// constructor yields a brand-new, empty bucket per RPC and silently disables all
/// rate limiting. Limiter state must live on a singleton so buckets persist and refill
/// across requests. Limits are captured from the hosting policy at first construction.
/// </summary>
public sealed class RelayEndpointRateLimiters
{
    public InMemoryAuthenticatedMemberRateLimiter UploadFormIssuance { get; }
    public InMemoryAuthenticatedMemberRateLimiter TransferCredentialIssuance { get; }
    public InMemoryAuthenticatedMemberRateLimiter PreKeyFetchPair { get; }
    public InMemoryAuthenticatedMemberRateLimiter InboundEnvelopeBytes { get; }
    public InMemoryAuthenticatedMemberRateLimiter AnonymousPreKeyFetchPair { get; }

    /// <summary>
    /// RAM-only 32-byte HMAC key blinding <c>(caller → target)</c> pre-key-fetch pair
    /// buckets: bucket keys are <c>HMAC-SHA256(PairKeyBlind, caller‖target)</c> so no
    /// cleartext caller→target account edge is retained in limiter state. Generated once
    /// per process — never persisted — so pair edges vanish on restart (metadata
    /// minimization per <c>DEC-SIGNAL-PARITY-RATE-LIMITING</c>).
    /// </summary>
    public byte[] PairKeyBlind { get; } = RandomNumberGenerator.GetBytes(32);

    public RelayEndpointRateLimiters(
        IRelayHostingPolicyProvider policyProvider,
        IDateTimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(policyProvider);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var policy = policyProvider.GetPolicy();
        UploadFormIssuance = CreateBurstRefillLimiter(
            policy.UploadFormIssuanceBurst, policy.UploadFormIssuanceRefillInterval, timeProvider);
        TransferCredentialIssuance = CreateBurstRefillLimiter(
            policy.TransferCredentialIssuanceBurst, policy.TransferCredentialIssuanceRefillInterval, timeProvider);
        PreKeyFetchPair = CreateBurstRefillLimiter(
            policy.PreKeyFetchBurst, policy.PreKeyFetchRefillInterval, timeProvider);
        AnonymousPreKeyFetchPair = CreateBurstRefillLimiter(
            policy.PreKeyFetchBurst, policy.PreKeyFetchRefillInterval, timeProvider);
        InboundEnvelopeBytes = new InMemoryAuthenticatedMemberRateLimiter(
            new AuthenticatedMemberRateLimiterOptions
            {
                MaxRequestsPerMinute = Math.Max(1, policy.MaxInboundEnvelopeBytesPerMinute),
                Window = TimeSpan.FromMinutes(1)
            }, timeProvider);
    }

    private static InMemoryAuthenticatedMemberRateLimiter CreateBurstRefillLimiter(
        int burst, TimeSpan refillInterval, IDateTimeProvider clock) =>
        new(new AuthenticatedMemberRateLimiterOptions
        {
            MaxRequestsPerMinute = Math.Max(1, burst),
            Window = TimeSpan.FromTicks(Math.Max(1, refillInterval.Ticks) * Math.Max(1, burst))
        }, clock);
}
