using System.ComponentModel;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Domain.Delivery.Hosting;

/// <summary>A hosted post-quantum (ML-KEM-1024) pre-key triple: key id, public half, and its identity-key signature.</summary>
public sealed record HostedPqOneTimePreKey(
    PqPreKeyId KeyId,
    PqPreKeyPublicBytes PublicKey,
    DeviceLinkProof Signature);

/// <summary>
/// Aggregate root representing the pre-key bundle material hosted on a relay for a specific
/// account-device (<see cref="RelayDeviceAccountId"/>). Scoped exclusively to a single device to
/// guarantee sub-millisecond lookups, low memory footprint, and isolated concurrency without
/// cross-mailbox lock contention. Signal-exact: bundles are keyed by the owning account ACI and
/// device, and the relay-visible <see cref="RegistrationId"/> detects stale device registrations.
/// </summary>
public sealed class RelayHostedPreKeyBundle : AggregateRoot<RelayDeviceAccountId>
{
    public const int MaxOneTimePreKeyCapacity = 100;
    public override RelayDeviceAccountId Id => Account;
    public RelayDeviceAccountId Account { get; }
    public DeviceId DeviceId => Account.DeviceId;
    public RegistrationId RegistrationId { get; private set; }
    public IdentityKey IdentityKey { get; }
    public DhPublicKey SignedPreKey { get; private set; }
    public DeviceLinkProof SignedPreKeySignature { get; private set; }
    public SignedPreKeyId SignedPreKeyId { get; private set; }

    /// <summary>The last-resort PQ signed pre-key (<c>PQSPK</c>) dispensed without deletion when the one-time pool is exhausted.</summary>
    public HostedPqOneTimePreKey PqLastResortPreKey { get; private set; }

    private readonly Queue<(uint KeyId, DhPublicKey Key)> _oneTimePreKeys = new();
    public int AvailableOneTimePreKeyCount => _oneTimePreKeys.Count;
    public IReadOnlyCollection<(uint KeyId, DhPublicKey Key)> OneTimePreKeys => _oneTimePreKeys;

    private readonly Queue<HostedPqOneTimePreKey> _pqOneTimePreKeys = new();
    public int AvailablePqOneTimePreKeyCount => _pqOneTimePreKeys.Count;
    public IReadOnlyCollection<HostedPqOneTimePreKey> PqOneTimePreKeys => _pqOneTimePreKeys;

    private RelayHostedPreKeyBundle(
        RelayDeviceAccountId account,
        RegistrationId registrationId,
        IdentityKey identityKey,
        DhPublicKey signedPreKey,
        DeviceLinkProof signedPreKeySignature,
        SignedPreKeyId signedPreKeyId,
        HostedPqOneTimePreKey pqLastResortPreKey)
    {
        Account = account;
        RegistrationId = registrationId;
        IdentityKey = identityKey;
        SignedPreKey = signedPreKey;
        SignedPreKeySignature = signedPreKeySignature;
        SignedPreKeyId = signedPreKeyId;
        PqLastResortPreKey = pqLastResortPreKey;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static RelayHostedPreKeyBundle Rehydrate(
        RelayDeviceAccountId account,
        RegistrationId registrationId,
        IdentityKey identityKey,
        DhPublicKey signedPreKey,
        DeviceLinkProof signedPreKeySignature,
        SignedPreKeyId signedPreKeyId,
        HostedPqOneTimePreKey pqLastResortPreKey,
        IEnumerable<(uint KeyId, DhPublicKey Key)>? oneTimePreKeys = null,
        IEnumerable<HostedPqOneTimePreKey>? pqOneTimePreKeys = null)
    {
        if (!account.IsValid) throw new ArgumentException("Account cannot be empty.", nameof(account));
        if (!registrationId.IsValid) throw new ArgumentException("RegistrationId must be in range 1..16383.", nameof(registrationId));
        ArgumentNullException.ThrowIfNull(identityKey);
        ArgumentNullException.ThrowIfNull(signedPreKey);
        ArgumentNullException.ThrowIfNull(signedPreKeySignature);
        ArgumentNullException.ThrowIfNull(pqLastResortPreKey);

        var bundle = new RelayHostedPreKeyBundle(account, registrationId, identityKey, signedPreKey, signedPreKeySignature, signedPreKeyId, pqLastResortPreKey);
        if (oneTimePreKeys != null)
        {
            var seenIds = new HashSet<uint>();
            foreach (var key in oneTimePreKeys)
            {
                if (!seenIds.Add(key.KeyId))
                {
                    throw new ArgumentException($"Duplicate one-time prekey ID {key.KeyId}.", nameof(oneTimePreKeys));
                }
                bundle._oneTimePreKeys.Enqueue(key);
            }

            if (bundle._oneTimePreKeys.Count > MaxOneTimePreKeyCapacity)
            {
                throw new ArgumentException($"Cannot rehydrate more than {MaxOneTimePreKeyCapacity} one-time prekeys.", nameof(oneTimePreKeys));
            }
        }

        if (pqOneTimePreKeys != null)
        {
            var seenPqIds = new HashSet<PqPreKeyId>();
            foreach (var key in pqOneTimePreKeys)
            {
                if (!seenPqIds.Add(key.KeyId))
                {
                    throw new ArgumentException($"Duplicate PQ one-time prekey ID {key.KeyId}.", nameof(pqOneTimePreKeys));
                }
                bundle._pqOneTimePreKeys.Enqueue(key);
            }

            if (bundle._pqOneTimePreKeys.Count > MaxOneTimePreKeyCapacity)
            {
                throw new ArgumentException($"Cannot rehydrate more than {MaxOneTimePreKeyCapacity} PQ one-time prekeys.", nameof(pqOneTimePreKeys));
            }
        }
        return bundle;
    }

    public static DomainResult<RelayHostedPreKeyBundle> Create(
        RelayDeviceAccountId account,
        RegistrationId registrationId,
        IdentityKey identityKey,
        DhPublicKey signedPreKey,
        DeviceLinkProof signedPreKeySignature,
        SignedPreKeyId signedPreKeyId,
        IEnumerable<(uint KeyId, DhPublicKey Key)> oneTimePreKeys,
        HostedPqOneTimePreKey pqLastResortPreKey,
        IEnumerable<HostedPqOneTimePreKey> pqOneTimePreKeys,
        RelayHostingPolicy policy,
        ICryptoEngine cryptoEngine)
    {
        if (policy == null || !policy.IsAcceptingPreKeys)
        {
            return DomainResult<RelayHostedPreKeyBundle>.Failure(
                new DomainError("RELAY_PREKEYS_REJECTED", "Relay is not currently accepting pre-key bundle submissions."));
        }

        if (!account.IsValid || !registrationId.IsValid)
        {
            return DomainResult<RelayHostedPreKeyBundle>.Failure(
                new DomainError("INVALID_ACCOUNT_OR_REGISTRATION", "Account and registration id must be valid."));
        }

        if (identityKey == null || signedPreKey == null || signedPreKeySignature == null)
        {
            return DomainResult<RelayHostedPreKeyBundle>.Failure(
                new DomainError("NULL_KEY_MATERIAL", "Identity key, signed prekey, and signature cannot be null."));
        }

        if (!cryptoEngine.VerifyEd25519Signature(identityKey, signedPreKey.Span, signedPreKeySignature.Span))
        {
            return DomainResult<RelayHostedPreKeyBundle>.Failure(
                new DomainError("INVALID_PREKEY_SIGNATURE", "Signed prekey signature failed verification against identity key."));
        }

        if (pqLastResortPreKey == null)
        {
            return DomainResult<RelayHostedPreKeyBundle>.Failure(
                new DomainError("NULL_KEY_MATERIAL", "PQ last-resort prekey cannot be null."));
        }

        if (!cryptoEngine.VerifyEd25519Signature(identityKey, pqLastResortPreKey.PublicKey.Span, pqLastResortPreKey.Signature.Span))
        {
            return DomainResult<RelayHostedPreKeyBundle>.Failure(
                new DomainError("INVALID_PQ_PREKEY_SIGNATURE", "PQ last-resort prekey signature failed verification against identity key."));
        }

        var bundle = new RelayHostedPreKeyBundle(account, registrationId, identityKey, signedPreKey, signedPreKeySignature, signedPreKeyId, pqLastResortPreKey);

        if (oneTimePreKeys != null)
        {
            var incoming = oneTimePreKeys as IReadOnlyCollection<(uint KeyId, DhPublicKey Key)> ?? oneTimePreKeys.ToList();
            if (incoming.Count > policy.MaxOneTimePreKeysPerIdentity)
            {
                return DomainResult<RelayHostedPreKeyBundle>.Failure(
                    new DomainError("PREKEY_QUOTA_EXCEEDED", $"Cannot exceed max limit of {policy.MaxOneTimePreKeysPerIdentity} one-time prekeys."));
            }

            foreach (var key in incoming)
            {
                bundle._oneTimePreKeys.Enqueue(key);
            }
        }

        if (pqOneTimePreKeys != null)
        {
            var incomingPq = pqOneTimePreKeys as IReadOnlyCollection<HostedPqOneTimePreKey> ?? pqOneTimePreKeys.ToList();
            if (incomingPq.Count > policy.MaxOneTimePreKeysPerIdentity)
            {
                return DomainResult<RelayHostedPreKeyBundle>.Failure(
                    new DomainError("PREKEY_QUOTA_EXCEEDED", $"Cannot exceed max limit of {policy.MaxOneTimePreKeysPerIdentity} PQ one-time prekeys."));
            }

            foreach (var key in incomingPq)
            {
                if (!cryptoEngine.VerifyEd25519Signature(identityKey, key.PublicKey.Span, key.Signature.Span))
                {
                    return DomainResult<RelayHostedPreKeyBundle>.Failure(
                        new DomainError("INVALID_PQ_PREKEY_SIGNATURE", $"PQ one-time prekey {key.KeyId} signature failed verification against identity key."));
                }

                bundle._pqOneTimePreKeys.Enqueue(key);
            }
        }

        return DomainResult<RelayHostedPreKeyBundle>.Success(bundle);
    }

    public DomainResult UpdateSignedPreKey(
        DhPublicKey signedPreKey,
        DeviceLinkProof signedPreKeySignature,
        SignedPreKeyId signedPreKeyId,
        RelayHostingPolicy policy,
        ICryptoEngine cryptoEngine)
    {
        if (policy == null || !policy.IsAcceptingPreKeys)
        {
            return DomainResult.Failure(
                new DomainError("RELAY_PREKEYS_REJECTED", "Relay is not currently accepting pre-key bundle submissions."));
        }

        if (signedPreKey == null || signedPreKeySignature == null)
        {
            return DomainResult.Failure(
                new DomainError("NULL_KEY_MATERIAL", "Signed prekey and signature cannot be null."));
        }

        if (!cryptoEngine.VerifyEd25519Signature(IdentityKey, signedPreKey.Span, signedPreKeySignature.Span))
        {
            return DomainResult.Failure(
                new DomainError("INVALID_PREKEY_SIGNATURE", "Signed prekey signature failed verification against identity key."));
        }

        SignedPreKey = signedPreKey;
        SignedPreKeySignature = signedPreKeySignature;
        SignedPreKeyId = signedPreKeyId;
        return DomainResult.Success();
    }

    public DomainResult UpdatePqLastResortPreKey(
        HostedPqOneTimePreKey pqLastResortPreKey,
        RelayHostingPolicy policy,
        ICryptoEngine cryptoEngine)
    {
        if (policy == null || !policy.IsAcceptingPreKeys)
        {
            return DomainResult.Failure(
                new DomainError("RELAY_PREKEYS_REJECTED", "Relay is not currently accepting pre-key bundle submissions."));
        }

        if (pqLastResortPreKey == null)
        {
            return DomainResult.Failure(
                new DomainError("NULL_KEY_MATERIAL", "PQ last-resort prekey cannot be null."));
        }

        if (!cryptoEngine.VerifyEd25519Signature(IdentityKey, pqLastResortPreKey.PublicKey.Span, pqLastResortPreKey.Signature.Span))
        {
            return DomainResult.Failure(
                new DomainError("INVALID_PQ_PREKEY_SIGNATURE", "PQ last-resort prekey signature failed verification against identity key."));
        }

        PqLastResortPreKey = pqLastResortPreKey;
        return DomainResult.Success();
    }

    public DomainResult ReplenishPqOneTimePreKeys(
        IEnumerable<HostedPqOneTimePreKey> newPreKeys,
        RelayHostingPolicy policy,
        ICryptoEngine cryptoEngine)
    {
        if (policy == null || !policy.IsAcceptingPreKeys)
        {
            return DomainResult.Failure(
                new DomainError("RELAY_PREKEYS_REJECTED", "Relay is not currently accepting pre-key bundle submissions."));
        }

        if (newPreKeys == null)
        {
            return DomainResult.Success();
        }

        var incoming = newPreKeys as IReadOnlyCollection<HostedPqOneTimePreKey> ?? newPreKeys.ToList();
        if (incoming.Count > policy.MaxOneTimePreKeysPerIdentity)
        {
            return DomainResult.Failure(
                new DomainError("PREKEY_QUOTA_EXCEEDED", $"Cannot exceed max limit of {policy.MaxOneTimePreKeysPerIdentity} PQ one-time prekeys."));
        }

        foreach (var key in incoming)
        {
            if (!cryptoEngine.VerifyEd25519Signature(IdentityKey, key.PublicKey.Span, key.Signature.Span))
            {
                return DomainResult.Failure(
                    new DomainError("INVALID_PQ_PREKEY_SIGNATURE", $"PQ one-time prekey {key.KeyId} signature failed verification against identity key."));
            }
        }

        // Newest-wins within the cap, mirroring the ECC one-time prekey pool.
        while (_pqOneTimePreKeys.Count + incoming.Count > policy.MaxOneTimePreKeysPerIdentity)
        {
            _pqOneTimePreKeys.Dequeue();
        }

        foreach (var key in incoming)
        {
            _pqOneTimePreKeys.Enqueue(key);
        }

        return DomainResult.Success();
    }

    public DomainResult ReplenishOneTimePreKeys(
        IEnumerable<(uint KeyId, DhPublicKey Key)> newPreKeys,
        RelayHostingPolicy policy)
    {
        if (policy == null || !policy.IsAcceptingPreKeys)
        {
            return DomainResult.Failure(
                new DomainError("RELAY_PREKEYS_REJECTED", "Relay is not currently accepting pre-key bundle submissions."));
        }

        if (newPreKeys == null)
        {
            return DomainResult.Success();
        }

        var incoming = newPreKeys as IReadOnlyCollection<(uint KeyId, DhPublicKey Key)> ?? newPreKeys.ToList();
        if (incoming.Count > policy.MaxOneTimePreKeysPerIdentity)
        {
            return DomainResult.Failure(
                new DomainError("PREKEY_QUOTA_EXCEEDED", $"Cannot exceed max limit of {policy.MaxOneTimePreKeysPerIdentity} one-time prekeys."));
        }

        // Newest-wins within the cap: publishers allocate fresh key ids per batch,
        // so rejecting a replenish on a full bucket would wedge the bundle at a
        // stale key set. Evict the oldest unconsumed keys instead — the cap still
        // bounds total hosted keys, and consumption order is FIFO either way.
        while (_oneTimePreKeys.Count + incoming.Count > policy.MaxOneTimePreKeysPerIdentity)
        {
            _oneTimePreKeys.Dequeue();
        }

        foreach (var key in incoming)
        {
            _oneTimePreKeys.Enqueue(key);
        }

        return DomainResult.Success();
    }

    public DomainResult UpdateRegistrationId(RegistrationId registrationId)
    {
        if (!registrationId.IsValid)
        {
            return DomainResult.Failure(new DomainError(
                "INVALID_REGISTRATION_ID", "Registration id must be in range 1..16383."));
        }

        RegistrationId = registrationId;
        return DomainResult.Success();
    }

    public DomainResult<PreKeyBundle> ConsumeBundle()
    {
        (uint KeyId, DhPublicKey Key)? oneTimeKey = null;
        if (_oneTimePreKeys.Count > 0)
        {
            oneTimeKey = _oneTimePreKeys.Dequeue();
        }

        // Dispense one PQ one-time pre-key (atomically deleting it), falling back to the
        // last-resort PQ signed pre-key (retained) when the pool is exhausted.
        HostedPqOneTimePreKey pqKey;
        if (_pqOneTimePreKeys.Count > 0)
        {
            pqKey = _pqOneTimePreKeys.Dequeue();
        }
        else
        {
            pqKey = PqLastResortPreKey;
        }

        var bundle = new PreKeyBundle(
            DeviceId,
            RegistrationId,
            IdentityKey,
            SignedPreKey,
            SignedPreKeySignature,
            SignedPreKeyId,
            pqKey.KeyId,
            pqKey.PublicKey,
            pqKey.Signature,
            oneTimeKey?.Key,
            oneTimeKey?.KeyId ?? 0);

        return DomainResult<PreKeyBundle>.Success(bundle);
    }
}
