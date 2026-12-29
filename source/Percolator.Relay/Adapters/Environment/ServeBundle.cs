using Percolator.Application.Hosting;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Infrastructure.Postgres;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Transport;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Adapters.Environment;

/// <summary>
/// Blob-store retention bounds bound from <c>PERCOLATOR_RELAY__BLOBS__*</c>
/// (§5.4). <see cref="MaxQuotaBytes"/> feeds both <c>LocalFileChunkStore</c>'s
/// cache quota and <c>RelayBlobRetentionPruner</c>'s LRU watermark;
/// <see cref="Ttl"/> feeds the pruner's expiry sweep.
/// </summary>
internal sealed record BlobStoreLimits(long MaxQuotaBytes, TimeSpan Ttl);

/// <summary>
/// Everything <see cref="ServeEnvBinder"/> bound for the <c>serve</c> verb —
/// the typed inputs <c>ServeComposition</c> consumes (§2.5, §2.6). Internal
/// record carrying bound options/VOs only; no behavior.
/// </summary>
internal sealed record ServeBundle(
    /// <summary>Postgres operational persistence options (incl. loaded password).</summary>
    PostgresRelayStorageOptions Postgres,
    /// <summary>gRPC serving endpoint — explicit non-ephemeral port guaranteed by the VO.</summary>
    ServeBindEndpoint BindEndpoint,
    /// <summary>UDP STUN responder options (bound only when SwarmTracker is feature-enabled).</summary>
    UdpStunResponderOptions Stun,
    /// <summary>Mounted root-secret file paths; contents load at composition via AddConfigFileRelaySecrets.</summary>
    RelaySecretsOptions Secrets,
    /// <summary>Operator pin on the relay identity — Unpinned unless RELAYIDENTITYID was supplied.</summary>
    RelayIdentityPin IdentityPin,
    /// <summary>Hosting policy: strategy/quotas/TTL/feature flags. AutoApproveLocalhost pinned false (§3.4).</summary>
    RelayHostingPolicy HostingPolicy,
    /// <summary>Authenticated-member rate limiter bounds.</summary>
    AuthenticatedMemberRateLimiterOptions RateLimit,
    /// <summary>H-1 Kestrel/HTTP-2/gRPC bounds; unpacked onto PeerTransportServerOptions at composition (T3A).</summary>
    TransportLimits TransportLimits,
    /// <summary>Bounded blind blob store root (EnsureCreated already performed by the binder).</summary>
    WritableDirectoryPath BlobRoot,
    /// <summary>Blob quota/TTL for the chunk store and retention pruner.</summary>
    BlobStoreLimits BlobLimits,
    /// <summary>Whether the composition includes ApplyMigrationsStep.</summary>
    StartupMigrationPolicy MigrationPolicy);
