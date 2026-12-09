namespace Percolator.Domain.Delivery.ValueObjects;

/// <summary>
/// Short-lived credential issued by the relay authorizing file-transfer operations
/// (tracker announce / pipe open). Expires at <see cref="ExpiresAtUtc"/>; the caller is
/// responsible for acquiring a fresh credential rather than reusing expired ones.
/// </summary>
public sealed record RelayTransferCredential(string Token, DateTimeOffset ExpiresAtUtc)
{
    public bool IsExpired(DateTimeOffset utcNow) => utcNow >= ExpiresAtUtc;
}
