namespace Percolator.Infrastructure.Postgres.Persistence.Entities;

using System;

/// <summary>
/// Relay signing-key row (Ed25519 private/public + profile key). Only relay identity
/// rows are hosted on the Postgres schema — persona vault keys stay client-side.
/// Root secret — loses SQLCipher on Postgres; deployment must supply disk/TDE
/// encryption (§3.2 of postgres-sql.md).
/// </summary>
public sealed class VaultIdentityKeyEntity
{
    public Guid Id { get; set; }
    public byte[] PrivateKey { get; set; } = Array.Empty<byte>();
    public byte[] PublicKey { get; set; } = Array.Empty<byte>();
    public byte[] ProfileKey { get; set; } = Array.Empty<byte>();
    public DateTimeOffset CreatedAtUtc { get; set; }
}
