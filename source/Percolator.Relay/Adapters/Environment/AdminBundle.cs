using Percolator.Domain.Identities;
using Percolator.Infrastructure.Postgres;

namespace Percolator.Relay.Adapters.Environment;

/// <summary>
/// Everything <see cref="AdminEnvBinder"/> bound for the <c>admin</c> verb —
/// deliberately narrow: Postgres credentials + the relay's identity only.
/// Admin binds no sockets, reads no secret files, and runs no migrations
/// (§1.1 #5), so nothing else is carried.
/// </summary>
internal sealed record AdminBundle(
    /// <summary>Postgres operational persistence options (incl. loaded password).</summary>
    PostgresRelayStorageOptions Postgres,
    /// <summary>
    /// The relay's identity — required: moderation calls resolve pending
    /// registrations for this relay without reading the private signing key.
    /// </summary>
    PublicIdentityId RelayIdentityId);
