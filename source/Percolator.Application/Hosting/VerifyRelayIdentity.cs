namespace Percolator.Application.Hosting;

using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;

/// <summary>
/// Shared fail-closed relay identity gate: re-derives the canonical
/// <see cref="PublicIdentityId"/> from live signing key material
/// (<see cref="RelayRegistration.DeriveRelayIdentityId"/>) and compares it
/// against the composed identity plus the operator <see cref="RelayIdentityPin"/>.
/// Any mismatch or unreadable key material is a failure — the host refuses to
/// serve under an identity it cannot prove.
/// </summary>
public static class VerifyRelayIdentity
{
    /// <summary>
    /// Verifies live key material for <paramref name="expectedIdentityId"/> —
    /// the identity the composition already derived and registered — and, when
    /// <paramref name="pin"/> is <see cref="RelayIdentityPin.Pinned"/>, that the
    /// derived identity equals the pin.
    /// </summary>
    /// <returns>Success carrying the derived identity; failure on missing key material or any mismatch.</returns>
    public static async Task<DomainResult<PublicIdentityId>> VerifyAsync(
        IRelaySigningKeyProvider signingKeys,
        PublicIdentityId expectedIdentityId,
        RelayIdentityPin pin,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(signingKeys);
        ArgumentNullException.ThrowIfNull(pin);

        var publicKey = await signingKeys
            .GetSigningPublicKeyAsync(expectedIdentityId, ct)
            .ConfigureAwait(false);
        if (publicKey is null)
        {
            return DomainResult<PublicIdentityId>.Failure(new DomainError(
                RelayLifecycleErrorCodes.IdentityMismatch,
                "No signing key material exists for the composed relay identity."));
        }

        var derived = RelayRegistration.DeriveRelayIdentityId(publicKey);
        if (derived != expectedIdentityId)
        {
            return DomainResult<PublicIdentityId>.Failure(new DomainError(
                RelayLifecycleErrorCodes.IdentityMismatch,
                "The live signing key does not re-derive to the composed relay identity."));
        }

        if (pin is RelayIdentityPin.Pinned pinned && pinned.IdentityId != derived)
        {
            return DomainResult<PublicIdentityId>.Failure(new DomainError(
                RelayLifecycleErrorCodes.IdentityMismatch,
                "The pinned relay identity does not match the live signing key material."));
        }

        return DomainResult<PublicIdentityId>.Success(derived);
    }
}
