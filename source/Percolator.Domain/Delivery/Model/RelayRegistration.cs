using System.ComponentModel;
using System.Security.Cryptography;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Delivery.Model;

/// <summary>
/// Aggregate representing a relay known to this vault, along with the local identity devices
/// linked to mailboxes hosted on it. Id is the relay's PublicIdentityId.
/// </summary>
public sealed class RelayRegistration : AggregateRoot<PublicIdentityId>
{
    private static readonly byte[] RelayIdentityDomainPrefix = "Percolator.RelayIdentity.v1"u8.ToArray();

    private readonly List<RelayMailboxBinding> _bindings = [];

    public override PublicIdentityId Id { get; }
    public RelayEndpoint Endpoint { get; private set; }
    public CertificatePin? PinnedCertificate { get; private set; }
    public IdentityKey RelaySigningPublicKey { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public IReadOnlyCollection<RelayMailboxBinding> Bindings => _bindings.AsReadOnly();

    private RelayRegistration(
        PublicIdentityId id,
        RelayEndpoint endpoint,
        CertificatePin? pinnedCertificate,
        IdentityKey relaySigningPublicKey,
        DateTimeOffset createdAtUtc)
    {
        Id = id;
        Endpoint = endpoint;
        PinnedCertificate = pinnedCertificate;
        RelaySigningPublicKey = relaySigningPublicKey;
        CreatedAtUtc = createdAtUtc;
    }

    /// <summary>
    /// Canonical relay identity: the first 16 bytes of
    /// <c>SHA-256("Percolator.RelayIdentity.v1" || relaySigningPublicKey)</c>. Two peers on
    /// different endpoints (LAN/WAN) agree on the same <see cref="PublicIdentityId"/> for a
    /// relay because it binds to the relay's Ed25519 signing key, not its mutable URL.
    /// </summary>
    public static PublicIdentityId DeriveRelayIdentityId(IdentityKey relaySigningPublicKey)
    {
        ArgumentNullException.ThrowIfNull(relaySigningPublicKey);
        Span<byte> preimage = stackalloc byte[RelayIdentityDomainPrefix.Length + 32];
        RelayIdentityDomainPrefix.CopyTo(preimage);
        relaySigningPublicKey.Span.CopyTo(preimage[RelayIdentityDomainPrefix.Length..]);
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(preimage, hash);
        return PublicIdentityId.FromBytes(hash[..16]);
    }

    public static DomainResult<RelayRegistration> Create(
        PublicIdentityId relayIdentityId,
        RelayEndpoint endpoint,
        CertificatePin? pinnedCertificate,
        IDateTimeProvider timeProvider,
        IdentityKey relaySigningPublicKey)
    {
        if (!relayIdentityId.IsValid)
        {
            return DomainResult<RelayRegistration>.Failure(
                new DomainError("INVALID_RELAY_ID", "Relay identity ID must be valid."));
        }

        if (DeriveRelayIdentityId(relaySigningPublicKey) != relayIdentityId)
        {
            return DomainResult<RelayRegistration>.Failure(
                new DomainError("RELAY_ID_KEY_MISMATCH", "RelayIdentityId does not match SHA-256 derivation of RelaySigningPublicKey."));
        }

        var registration = new RelayRegistration(
            relayIdentityId,
            endpoint,
            pinnedCertificate,
            relaySigningPublicKey,
            timeProvider.UtcNow);

        return DomainResult<RelayRegistration>.Success(registration);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static RelayRegistration Rehydrate(
        PublicIdentityId relayIdentityId,
        RelayEndpoint endpoint,
        CertificatePin? pinnedCertificate,
        DateTimeOffset createdAtUtc,
        IEnumerable<RelayMailboxBinding> bindings,
        IdentityKey relaySigningPublicKey)
    {
        if (!relayIdentityId.IsValid)
        {
            throw new ArgumentException("RelayIdentityId cannot be empty.", nameof(relayIdentityId));
        }

        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(bindings);

        if (DeriveRelayIdentityId(relaySigningPublicKey) != relayIdentityId)
        {
            throw new ArgumentException(
                "RelayIdentityId does not match SHA-256 derivation of RelaySigningPublicKey.",
                nameof(relaySigningPublicKey));
        }

        var registration = new RelayRegistration(
            relayIdentityId,
            endpoint,
            pinnedCertificate,
            relaySigningPublicKey,
            createdAtUtc);

        registration._bindings.AddRange(bindings);
        return registration;
    }

    /// <summary>
    /// Links a local identity device to a mailbox on this relay, generating a fresh random
    /// per-device drain token and 14-bit registration ID. Idempotent: re-linking an already
    /// linked account-device returns the existing binding, preserving its CSPRNG credentials.
    /// </summary>
    public DomainResult<RelayMailboxBinding> LinkIdentity(
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        IDateTimeProvider timeProvider,
        DrainToken? drainToken = null,
        RegistrationId? registrationId = null)
    {
        if (!ownerIdentityId.IsValid)
        {
            return DomainResult<RelayMailboxBinding>.Failure(
                new DomainError("INVALID_OWNER_ID", "Owner identity ID must be valid."));
        }

        if (!deviceId.IsValid)
        {
            return DomainResult<RelayMailboxBinding>.Failure(
                new DomainError("INVALID_DEVICE_ID", "Device ID must be valid."));
        }

        var existing = _bindings.FirstOrDefault(b => b.OwnerIdentityId == ownerIdentityId && b.DeviceId == deviceId);
        if (existing is not null)
        {
            return DomainResult<RelayMailboxBinding>.Success(existing);
        }

        var binding = new RelayMailboxBinding(
            ownerIdentityId,
            deviceId,
            drainToken ?? DrainToken.GenerateRandom(),
            registrationId ?? RegistrationId.GenerateRandom(),
            timeProvider.UtcNow);

        _bindings.Add(binding);
        return DomainResult<RelayMailboxBinding>.Success(binding);
    }

    /// <summary>
    /// Removes the identity device's mailbox binding. No-op if the device is not linked.
    /// </summary>
    public DomainResult UnlinkIdentity(PublicIdentityId ownerIdentityId, DeviceId deviceId)
    {
        _bindings.RemoveAll(b => b.OwnerIdentityId == ownerIdentityId && b.DeviceId == deviceId);
        return DomainResult.Success();
    }

    /// <summary>
    /// Updates the operational status (Active/Inactive) of an identity device's mailbox binding.
    /// </summary>
    public DomainResult SetBindingStatus(PublicIdentityId ownerIdentityId, DeviceId deviceId, RelayBindingStatus status)
    {
        var index = _bindings.FindIndex(b => b.OwnerIdentityId == ownerIdentityId && b.DeviceId == deviceId);
        if (index < 0)
        {
            return DomainResult.Failure(
                new DomainError("MAILBOX_BINDING_NOT_FOUND", "Identity device is not linked to this relay."));
        }

        _bindings[index] = _bindings[index] with { Status = status };
        return DomainResult.Success();
    }


    /// <summary>
    /// Generates a fresh drain token for the linked device mailbox, retaining the
    /// prior token in PreviousDrainToken for RegisterMailboxRequest.existing_drain_token.
    /// </summary>
    public DomainResult<RelayMailboxBinding> RotateDrainToken(PublicIdentityId ownerIdentityId, DeviceId deviceId)
    {
        var index = _bindings.FindIndex(b => b.OwnerIdentityId == ownerIdentityId && b.DeviceId == deviceId);
        if (index < 0)
        {
            return DomainResult<RelayMailboxBinding>.Failure(
                new DomainError("MAILBOX_BINDING_NOT_FOUND", "Identity device is not linked to this relay."));
        }

        var existing = _bindings[index];
        var rotated = existing with
        {
            DrainToken = DrainToken.GenerateRandom(),
            PreviousDrainToken = existing.DrainToken
        };

        _bindings[index] = rotated;
        return DomainResult<RelayMailboxBinding>.Success(rotated);
    }

    /// <summary>
    /// Stamps the linked device binding as relay-side provisioned. Callers compare
    /// <see cref="RelayMailboxBinding.MailboxProvisionedUtc"/> against their freshness
    /// window to keep provisioning idempotent across reconnects.
    /// </summary>
    public DomainResult MarkMailboxProvisioned(PublicIdentityId ownerIdentityId, DeviceId deviceId, IDateTimeProvider timeProvider)
    {
        var index = _bindings.FindIndex(b => b.OwnerIdentityId == ownerIdentityId && b.DeviceId == deviceId);
        if (index < 0)
        {
            return DomainResult.Failure(
                new DomainError("MAILBOX_BINDING_NOT_FOUND", "Identity device is not linked to this relay."));
        }

        _bindings[index] = _bindings[index] with { MailboxProvisionedUtc = timeProvider.UtcNow };
        return DomainResult.Success();
    }

    /// <summary>
    /// Updates the relay's network endpoint only. The certificate pin is unchanged;
    /// use <see cref="SetCertificatePin"/> or <see cref="ClearCertificatePin"/> to modify it.
    /// </summary>
    public DomainResult UpdateEndpoint(RelayEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);

        Endpoint = endpoint;
        return DomainResult.Success();
    }

    /// <summary>
    /// Sets or replaces the certificate pin.
    /// </summary>
    public DomainResult SetCertificatePin(CertificatePin pinnedCertificate)
    {
        ArgumentNullException.ThrowIfNull(pinnedCertificate);

        PinnedCertificate = pinnedCertificate;
        return DomainResult.Success();
    }

    /// <summary>
    /// Removes the certificate pin. No-op if no pin is set.
    /// </summary>
    public DomainResult ClearCertificatePin()
    {
        PinnedCertificate = null;
        return DomainResult.Success();
    }
}
