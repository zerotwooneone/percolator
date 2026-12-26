using Percolator.Domain.Common;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class InMemoryPrivatePreKeyStore : IPrivatePreKeyStore
{
    private readonly Dictionary<(PublicIdentityId, DeviceId, uint), StoredSignedPreKey> _signedPreKeys = [];
    private readonly Dictionary<(PublicIdentityId, DeviceId), uint> _currentSignedPreKeyIds = [];
    private readonly Dictionary<(PublicIdentityId, DeviceId, uint), OneTimePreKeyMaterial> _oneTimePreKeys = [];
    private readonly Dictionary<(PublicIdentityId, DeviceId, uint), StoredPqPreKey> _pqSignedPreKeys = [];
    private readonly Dictionary<(PublicIdentityId, DeviceId), uint> _currentPqSignedPreKeyIds = [];
    private readonly Dictionary<(PublicIdentityId, DeviceId, uint), StoredPqPreKey> _pqOneTimePreKeys = [];
    private readonly Dictionary<(PublicIdentityId, DeviceId), uint> _nextPqKeyIds = [];
    private readonly HashSet<(PublicIdentityId, DeviceId, uint, uint, byte[])> _usedPreKeyBaseKeys =
        new(new UsedBaseKeyComparer());
    private readonly IDateTimeProvider _timeProvider;

    public InMemoryPrivatePreKeyStore(IDateTimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _timeProvider = timeProvider;
    }

    public Task<EphemeralPrivateKey?> GetSignedPreKeyPrivateAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        SignedPreKeyId? signedPreKeyId = null,
        CancellationToken cancellationToken = default)
    {
        uint keyId;
        if (signedPreKeyId.HasValue)
        {
            keyId = signedPreKeyId.Value.Value;
        }
        else if (!_currentSignedPreKeyIds.TryGetValue((ownerId, deviceId), out keyId))
        {
            return Task.FromResult<EphemeralPrivateKey?>(null);
        }

        _signedPreKeys.TryGetValue((ownerId, deviceId, keyId), out var stored);
        // Shared generation — return an owned clone; callers Dispose() after use
        // and must not zeroize the retained generation.
        return Task.FromResult(stored == null ? null : EphemeralPrivateKey.FromSpan(stored.PrivateKey.Span));
    }

    public Task<EphemeralPrivateKey?> TryConsumeOneTimePreKeyPrivateAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        uint keyId,
        CancellationToken cancellationToken = default)
    {
        if (_oneTimePreKeys.Remove((ownerId, deviceId, keyId), out var material))
        {
            return Task.FromResult<EphemeralPrivateKey?>(material.PrivateKey);
        }

        return Task.FromResult<EphemeralPrivateKey?>(null);
    }

    public Task<EphemeralPrivateKey?> GetOneTimePreKeyPrivateAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        uint keyId,
        CancellationToken cancellationToken = default)
    {
        // Non-destructive read — owned clone; the responder consumes only after AEAD verifies.
        if (_oneTimePreKeys.TryGetValue((ownerId, deviceId, keyId), out var material))
        {
            return Task.FromResult<EphemeralPrivateKey?>(EphemeralPrivateKey.FromSpan(material.PrivateKey.Span));
        }

        return Task.FromResult<EphemeralPrivateKey?>(null);
    }

    public Task<bool> TryRecordPreKeyHandshakeUsedAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        PqPreKeyId pqPreKeyId,
        SignedPreKeyId signedPreKeyId,
        DhPublicKey initiatorBaseKey,
        DateTimeOffset usedAtUtc,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(_usedPreKeyBaseKeys.Add(
            (ownerId, deviceId, pqPreKeyId.Value, signedPreKeyId.Value, initiatorBaseKey.Span.ToArray())));
    }

    public Task<StoredSignedPreKey?> GetSignedPreKeyAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        CancellationToken cancellationToken = default)
    {
        StoredSignedPreKey? stored = null;
        if (_currentSignedPreKeyIds.TryGetValue((ownerId, deviceId), out var keyId))
        {
            _signedPreKeys.TryGetValue((ownerId, deviceId, keyId), out stored);
        }
        return Task.FromResult(stored == null ? null : stored with
        {
            PrivateKey = EphemeralPrivateKey.FromSpan(stored.PrivateKey.Span)
        });
    }

    public Task<SignedPreKeyId> StoreSignedPreKeyAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        EphemeralPrivateKey privateKey,
        DhPublicKey publicKey,
        DeviceLinkProof signature,
        CancellationToken cancellationToken = default)
    {
        var nextKeyId = _signedPreKeys.Keys
            .Where(k => k.Item1 == ownerId && k.Item2 == deviceId)
            .Select(k => k.Item3)
            .DefaultIfEmpty(0u)
            .Max() + 1u;

        _signedPreKeys[(ownerId, deviceId, nextKeyId)] =
            new StoredSignedPreKey(new SignedPreKeyId(nextKeyId), EphemeralPrivateKey.FromSpan(privateKey.Span), publicKey, signature, _timeProvider.UtcNow);
        _currentSignedPreKeyIds[(ownerId, deviceId)] = nextKeyId;
        return Task.FromResult(new SignedPreKeyId(nextKeyId));
    }

    public Task<int> PruneSignedPreKeysAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        DateTimeOffset olderThanUtc,
        int minRetainedCount = 3,
        CancellationToken cancellationToken = default)
    {
        _currentSignedPreKeyIds.TryGetValue((ownerId, deviceId), out var currentKeyId);

        var generations = _signedPreKeys
            .Where(kv => kv.Key.Item1 == ownerId && kv.Key.Item2 == deviceId)
            .Select(kv => (KeyId: kv.Key.Item3, Record: kv.Value))
            .OrderByDescending(g => g.KeyId)
            .ToList();

        var candidates = generations
            .Where(g => g.KeyId != currentKeyId && g.Record.CreatedAtUtc < olderThanUtc)
            .ToList();
        var retained = generations.Count - candidates.Count;
        var toDelete = candidates
            .OrderBy(g => g.KeyId)
            .Take(Math.Max(0, candidates.Count - Math.Max(0, minRetainedCount - retained)))
            .ToList();

        foreach (var g in toDelete)
        {
            _signedPreKeys.Remove((ownerId, deviceId, g.KeyId));
        }
        return Task.FromResult(toDelete.Count);
    }

    public Task<int> CountAvailableOneTimePreKeysAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        CancellationToken cancellationToken = default)
    {
        var count = _oneTimePreKeys.Keys.Count(k => k.Item1 == ownerId && k.Item2 == deviceId);
        return Task.FromResult(count);
    }

    public Task StoreOneTimePreKeysAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        IEnumerable<OneTimePreKeyMaterial> keys,
        CancellationToken cancellationToken = default)
    {
        foreach (var material in keys)
        {
            // Clone the private half — publishers Dispose() generated materials
            // after storing, which would otherwise zero the stored key.
            _oneTimePreKeys[(ownerId, deviceId, material.KeyId)] = new OneTimePreKeyMaterial(
                material.KeyId,
                EphemeralPrivateKey.FromSpan(material.PrivateKey.Span),
                material.PublicKey);
        }

        return Task.CompletedTask;
    }

    public Task<uint> GetNextOneTimePreKeyIdAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        CancellationToken cancellationToken = default)
    {
        var maxId = _oneTimePreKeys.Keys
            .Where(k => k.Item1 == ownerId && k.Item2 == deviceId)
            .Select(k => (uint?)k.Item3)
            .Max();

        return Task.FromResult((maxId ?? 0u) + 1u);
    }

    public Task<PqPreKeyId> StorePqSignedPreKeyAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        PqPreKeyPrivateBytes privateKey,
        PqPreKeyPublicBytes publicKey,
        DeviceLinkProof signature,
        CancellationToken cancellationToken = default)
    {
        var nextKeyId = NextPqKeyId(ownerId, deviceId);
        // Clone the private half — callers Dispose() their copy after storing.
        _pqSignedPreKeys[(ownerId, deviceId, nextKeyId)] = new StoredPqPreKey(
            new PqPreKeyId(nextKeyId),
            PqPreKeyPrivateBytes.FromBytesOwned(privateKey.ToArray()),
            publicKey,
            signature,
            IsLastResort: true,
            _timeProvider.UtcNow);
        _currentPqSignedPreKeyIds[(ownerId, deviceId)] = nextKeyId;
        return Task.FromResult(new PqPreKeyId(nextKeyId));
    }

    public Task<StoredPqPreKey?> GetPqSignedPreKeyAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        PqPreKeyId? keyId = null,
        CancellationToken cancellationToken = default)
    {
        uint id;
        if (keyId.HasValue)
        {
            id = keyId.Value.Value;
        }
        else if (!_currentPqSignedPreKeyIds.TryGetValue((ownerId, deviceId), out id))
        {
            return Task.FromResult<StoredPqPreKey?>(null);
        }

        if (!_pqSignedPreKeys.TryGetValue((ownerId, deviceId, id), out var stored))
        {
            return Task.FromResult<StoredPqPreKey?>(null);
        }

        // Shared generation — return an owned clone; callers Dispose() after use
        // and must not zeroize the retained generation.
        return Task.FromResult<StoredPqPreKey?>(stored with
        {
            PrivateKey = PqPreKeyPrivateBytes.FromBytesOwned(stored.PrivateKey.ToArray())
        });
    }

    public Task<int> PrunePqSignedPreKeysAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        DateTimeOffset olderThanUtc,
        int minRetainedCount = 3,
        CancellationToken cancellationToken = default)
    {
        _currentPqSignedPreKeyIds.TryGetValue((ownerId, deviceId), out var currentKeyId);

        var generations = _pqSignedPreKeys
            .Where(kv => kv.Key.Item1 == ownerId && kv.Key.Item2 == deviceId)
            .Select(kv => (KeyId: kv.Key.Item3, Record: kv.Value))
            .OrderByDescending(g => g.KeyId)
            .ToList();

        var candidates = generations
            .Where(g => g.KeyId != currentKeyId && g.Record.CreatedAtUtc < olderThanUtc)
            .ToList();
        var retained = generations.Count - candidates.Count;
        var toDelete = candidates
            .OrderBy(g => g.KeyId)
            .Take(Math.Max(0, candidates.Count - Math.Max(0, minRetainedCount - retained)))
            .ToList();

        foreach (var g in toDelete)
        {
            _pqSignedPreKeys.Remove((ownerId, deviceId, g.KeyId));
        }
        return Task.FromResult(toDelete.Count);
    }

    public Task<StoredPqPreKey?> TryConsumePqOneTimePreKeyAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        PqPreKeyId keyId,
        CancellationToken cancellationToken = default)
    {
        if (_pqOneTimePreKeys.Remove((ownerId, deviceId, keyId.Value), out var stored))
        {
            // Consumed keys transfer ownership — no clone needed.
            return Task.FromResult<StoredPqPreKey?>(stored);
        }

        return Task.FromResult<StoredPqPreKey?>(null);
    }

    public Task<StoredPqPreKey?> GetPqOneTimePreKeyAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        PqPreKeyId keyId,
        CancellationToken cancellationToken = default)
    {
        // Non-destructive read — owned clone; the responder consumes only after AEAD verifies.
        if (_pqOneTimePreKeys.TryGetValue((ownerId, deviceId, keyId.Value), out var stored))
        {
            return Task.FromResult<StoredPqPreKey?>(stored with
            {
                PrivateKey = PqPreKeyPrivateBytes.FromBytesOwned(stored.PrivateKey.ToArray())
            });
        }

        return Task.FromResult<StoredPqPreKey?>(null);
    }

    public Task StorePqOneTimePreKeysAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        IEnumerable<PqPreKeyMaterial> keys,
        CancellationToken cancellationToken = default)
    {
        foreach (var material in keys)
        {
            // Clone the private half — publishers Dispose() generated materials
            // after storing, which would otherwise zero the stored key.
            _pqOneTimePreKeys[(ownerId, deviceId, material.KeyId.Value)] = new StoredPqPreKey(
                material.KeyId,
                PqPreKeyPrivateBytes.FromBytesOwned(material.PrivateKey.ToArray()),
                material.PublicKey,
                material.Signature,
                IsLastResort: false,
                DateTimeOffset.UtcNow);
        }

        return Task.CompletedTask;
    }

    public Task<int> CountAvailablePqOneTimePreKeysAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        CancellationToken cancellationToken = default)
    {
        var count = _pqOneTimePreKeys.Keys.Count(k => k.Item1 == ownerId && k.Item2 == deviceId);
        return Task.FromResult(count);
    }

    public Task<PqPreKeyId> GetNextPqPreKeyIdAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        CancellationToken cancellationToken = default)
    {
        // Peek without consuming — the ECC provisioner pattern allocates a contiguous
        // batch starting at this value, so the counter only advances on Store.
        return Task.FromResult(new PqPreKeyId(PeekNextPqKeyId(ownerId, deviceId)));
    }

    private uint NextPqKeyId(PublicIdentityId ownerId, DeviceId deviceId)
    {
        var id = PeekNextPqKeyId(ownerId, deviceId);
        _nextPqKeyIds[(ownerId, deviceId)] = id + 1u;
        return id;
    }

    private uint PeekNextPqKeyId(PublicIdentityId ownerId, DeviceId deviceId)
    {
        if (_nextPqKeyIds.TryGetValue((ownerId, deviceId), out var next))
        {
            return next;
        }

        var maxSigned = _pqSignedPreKeys.Keys
            .Where(k => k.Item1 == ownerId && k.Item2 == deviceId)
            .Select(k => (uint?)k.Item3)
            .Max() ?? 0u;
        var maxOneTime = _pqOneTimePreKeys.Keys
            .Where(k => k.Item1 == ownerId && k.Item2 == deviceId)
            .Select(k => (uint?)k.Item3)
            .Max() ?? 0u;
        return Math.Max(maxSigned, maxOneTime) + 1u;
    }

    private sealed class UsedBaseKeyComparer : IEqualityComparer<(PublicIdentityId, DeviceId, uint, uint, byte[])>
    {
        public bool Equals(
            (PublicIdentityId, DeviceId, uint, uint, byte[]) x,
            (PublicIdentityId, DeviceId, uint, uint, byte[]) y)
            => x.Item1 == y.Item1 && x.Item2 == y.Item2 && x.Item3 == y.Item3 && x.Item4 == y.Item4
                && x.Item5.AsSpan().SequenceEqual(y.Item5);

        public int GetHashCode((PublicIdentityId, DeviceId, uint, uint, byte[]) obj)
        {
            var hash = new HashCode();
            hash.Add(obj.Item1);
            hash.Add(obj.Item2);
            hash.Add(obj.Item3);
            hash.Add(obj.Item4);
            foreach (var b in obj.Item5)
            {
                hash.Add(b);
            }
            return hash.ToHashCode();
        }
    }
}
