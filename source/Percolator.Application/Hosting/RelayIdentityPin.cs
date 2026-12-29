namespace Percolator.Application.Hosting;

using Percolator.Domain.Identities;

/// <summary>
/// Operator pin on the relay's identity. A discriminated record — a nullable
/// <c>PublicIdentityId?</c> pin is unrepresentable: the host either enforces an
/// expected identity (<see cref="Pinned"/>) or trusts the live key material
/// (<see cref="Unpinned"/>).
/// </summary>
public abstract record RelayIdentityPin
{
    private RelayIdentityPin()
    {
    }

    /// <summary>No operator pin — the relay identity is whatever the live signing key material derives.</summary>
    public sealed record Unpinned : RelayIdentityPin;

    /// <summary>Operator-pinned identity — live key material must re-derive to <see cref="IdentityId"/> or startup fails closed.</summary>
    public sealed record Pinned(PublicIdentityId IdentityId) : RelayIdentityPin;
}
