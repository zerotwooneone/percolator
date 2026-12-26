using System.Buffers.Binary;
using System.ComponentModel;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Security.Model;

/// <summary>
/// Session provenance mirroring libsignal <c>tahini.rs</c>: <c>LocalNew</c> is a locally
/// initiated session the peer has not yet acknowledged; <c>LocalAcked</c> is a local
/// initiation the peer replied on; <c>Remote</c> is a peer-initiated session. (Dev-only
/// greenfield DBs — no <c>Legacy</c> migration state.)
/// </summary>
public enum RatchetSessionOrigin
{
    LocalNew = 1,
    LocalAcked = 2,
    Remote = 3
}

public sealed record SkippedMessageKeySnapshot(uint Counter, byte[] SeedBytes);

public sealed record SenderChainSnapshot(
    DhPublicKey RatchetPublicKey,
    byte[]? EphemeralPrivateKeyBytes,
    byte[]? ChainKeyBytes,
    uint NextCounter);

public sealed record ReceiverChainSnapshot(
    DhPublicKey? SenderRatchetPublicKey,
    byte[]? ChainKeyBytes,
    uint NextCounter,
    IReadOnlyList<SkippedMessageKeySnapshot> SkippedMessageKeys);

public sealed record DirectRatchetSessionSnapshot(
    byte[] RootKey,
    uint PreviousSendingChainLength,
    SenderChainSnapshot? SendingChain,
    IReadOnlyList<ReceiverChainSnapshot> ReceiverChains,
    IdentityKey LocalIdentityKey,
    IdentityKey RemoteIdentityKey,
    DhPublicKey InitiatorBaseKey,
    RatchetSessionOrigin Origin,
    UnacknowledgedPreKeyState? PendingPreKey);

/// <summary>
/// Single-session Double Ratchet state matching libsignal's <c>SessionStructure</c>:
/// one sending chain plus up to <see cref="MaxReceiverChains"/> live receiver chains
/// (keyed by the remote peer's sender ratchet public key) so out-of-order messages
/// delayed across 2+ DH turns still decrypt after reload — prior <c>ChainKey</c>s are
/// never killed on DH turns and <c>PN</c> is only authenticated, never used for staging.
/// </summary>
public sealed class DirectRatchetSession : IEntity<SessionId>, ISensitiveSecret
{
    public const uint MaxSkipThreshold = 2000;
    public const int MaxReceiverChains = 5;
    public const int MaxSkippedKeysPerChain = 2000;
    public const uint MaxForwardJumps = 25_000;
    public const int MaxArchivedSessions = 3;
    public const int MaxDirectionChanges = 5;
    public static readonly TimeSpan MaxUnacknowledgedAge = TimeSpan.FromDays(30);

    public SessionId Id { get; }
    public PublicIdentityId OwnerIdentityId { get; }
    public DeviceId OwnerDeviceId { get; }
    public PublicIdentityId RemotePeerId { get; }
    public DeviceId RemoteDeviceId { get; }
    public IdentityKey LocalIdentityKey { get; }
    public IdentityKey RemoteIdentityKey { get; }
    /// <summary>The session's unique initiation ID (<c>alice_base_key</c>) used by the Tahini tie-breaker.</summary>
    public DhPublicKey InitiatorBaseKey { get; }
    public RatchetSessionOrigin Origin { get; private set; }
    public bool IsKnownByPeer => Origin is RatchetSessionOrigin.LocalAcked or RatchetSessionOrigin.Remote;
    /// <summary>Non-null while an unacknowledged local initiation must keep wrapping sends in PreKey headers (populated in INT-REF-04D).</summary>
    public UnacknowledgedPreKeyState? PendingPreKey { get; private set; }
    public uint PreviousSendingChainLength { get; private set; }
    public bool IsZeroized { get; private set; }

    private ChainKey? _rootKey;
    private SenderChainState? _sendingChain;
    private readonly List<ReceiverChainState> _receiverChains = [];

    public DhPublicKey? LocalEphemeralPublicKey => _sendingChain?.RatchetPublicKey;
    public DhPublicKey? RemoteEphemeralPublicKey => _receiverChains.Count > 0 ? _receiverChains[^1].SenderRatchetPublicKey : null;
    public uint SendingCounter => _sendingChain?.NextCounter ?? 0;
    public uint ReceivingCounter => _receiverChains.Count > 0 ? _receiverChains[^1].NextCounter : 0;
    public int SkippedKeyCount => _receiverChains.Sum(static c => c.SkippedKeys.Count);

    private DirectRatchetSession(
        PublicIdentityId ownerIdentityId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        IdentityKey localIdentityKey,
        IdentityKey remoteIdentityKey,
        DhPublicKey initiatorBaseKey,
        RatchetSessionOrigin origin,
        SessionId? sessionId)
    {
        if (!ownerIdentityId.IsValid) throw new ArgumentException("OwnerIdentityId cannot be empty.", nameof(ownerIdentityId));
        if (!remotePeerId.IsValid) throw new ArgumentException("RemotePeerId cannot be empty.", nameof(remotePeerId));
        if (ownerIdentityId == remotePeerId) throw new ArgumentException("Cannot create session with self.", nameof(remotePeerId));
        if (!ownerDeviceId.IsValid) throw new ArgumentException("OwnerDeviceId cannot be empty.", nameof(ownerDeviceId));
        if (!remoteDeviceId.IsValid) throw new ArgumentException("RemoteDeviceId cannot be empty.", nameof(remoteDeviceId));

        Id = sessionId ?? SessionId.New();
        OwnerIdentityId = ownerIdentityId;
        OwnerDeviceId = ownerDeviceId;
        RemotePeerId = remotePeerId;
        RemoteDeviceId = remoteDeviceId;
        LocalIdentityKey = localIdentityKey ?? throw new ArgumentNullException(nameof(localIdentityKey));
        RemoteIdentityKey = remoteIdentityKey ?? throw new ArgumentNullException(nameof(remoteIdentityKey));
        InitiatorBaseKey = initiatorBaseKey ?? throw new ArgumentNullException(nameof(initiatorBaseKey));
        Origin = origin;
    }

    private sealed class SenderChainState
    {
        public SenderChainState(DhPublicKey ratchetPublicKey, EphemeralPrivateKey? privateKey, ChainKey? chainKey, uint nextCounter)
        {
            RatchetPublicKey = ratchetPublicKey;
            PrivateKey = privateKey;
            ChainKey = chainKey;
            NextCounter = nextCounter;
        }

        public DhPublicKey RatchetPublicKey { get; }
        public EphemeralPrivateKey? PrivateKey { get; }
        public ChainKey? ChainKey { get; set; }
        public uint NextCounter { get; set; }

        public SenderChainState Clone()
            => new(
                RatchetPublicKey,
                PrivateKey != null ? EphemeralPrivateKey.FromSpan(PrivateKey.Span) : null,
                ChainKey != null ? ChainKey.FromSpan(ChainKey.Span) : null,
                NextCounter);

        public void Zeroize()
        {
            PrivateKey?.Dispose();
            ChainKey?.Dispose();
        }
    }

    private sealed class ReceiverChainState
    {
        public ReceiverChainState(DhPublicKey? senderRatchetPublicKey, ChainKey? chainKey, uint nextCounter)
        {
            SenderRatchetPublicKey = senderRatchetPublicKey;
            ChainKey = chainKey;
            NextCounter = nextCounter;
            SkippedKeys = [];
        }

        public ReceiverChainState(ReceiverChainState other)
        {
            SenderRatchetPublicKey = other.SenderRatchetPublicKey;
            ChainKey = other.ChainKey != null ? ChainKey.FromSpan(other.ChainKey.Span) : null;
            NextCounter = other.NextCounter;
            SkippedKeys = other.SkippedKeys.ToDictionary(
                static kvp => kvp.Key,
                static kvp => MessageKey.FromSpan(kvp.Value.Span));
        }

        public DhPublicKey? SenderRatchetPublicKey { get; }
        public ChainKey? ChainKey { get; set; }
        public uint NextCounter { get; set; }
        public Dictionary<uint, MessageKey> SkippedKeys { get; }

        public void Zeroize()
        {
            ChainKey?.Dispose();
            foreach (var key in SkippedKeys.Values)
            {
                key.Dispose();
            }

            SkippedKeys.Clear();
        }
    }

    /// <summary>
    /// Deep-clones every chain key, ephemeral private key, and skipped message key so trial
    /// decryption against candidate sessions never mutates a stored session unless AEAD
    /// verification succeeds.
    /// </summary>
    public DirectRatchetSession Clone()
    {
        var clone = new DirectRatchetSession(
            OwnerIdentityId,
            OwnerDeviceId,
            RemotePeerId,
            RemoteDeviceId,
            LocalIdentityKey,
            RemoteIdentityKey,
            InitiatorBaseKey,
            Origin,
            Id)
        {
            _rootKey = _rootKey != null ? ChainKey.FromSpan(_rootKey.Span) : null,
            _sendingChain = _sendingChain?.Clone(),
            PreviousSendingChainLength = PreviousSendingChainLength,
            PendingPreKey = PendingPreKey
        };

        foreach (var chain in _receiverChains)
        {
            clone._receiverChains.Add(new ReceiverChainState(chain));
        }

        return clone;
    }

    /// <summary>
    /// libsignal <c>SignalMessage::compute_mac</c> associated data:
    /// <c>IK_sender (32B) || IK_receiver (32B) || RatchetPublicKey (32B) || Counter (4B BE) || PreviousChainLength (4B BE)</c>
    /// — 104 bytes binding both peers' identities and the full header against tampering.
    /// </summary>
    public static byte[] BuildCanonicalAssociatedData(IdentityKey senderIdentityKey, IdentityKey receiverIdentityKey, RatchetHeader header)
    {
        var associatedData = new byte[104];
        senderIdentityKey.Span.CopyTo(associatedData.AsSpan(0, 32));
        receiverIdentityKey.Span.CopyTo(associatedData.AsSpan(32, 32));
        header.EphemeralPublicKey.Span.CopyTo(associatedData.AsSpan(64, 32));
        BinaryPrimitives.WriteUInt32BigEndian(associatedData.AsSpan(96, 4), header.Counter);
        BinaryPrimitives.WriteUInt32BigEndian(associatedData.AsSpan(100, 4), header.PreviousChainLength);
        return associatedData;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public DirectRatchetSessionSnapshot ExportSnapshot()
    {
        var receiverChains = _receiverChains
            .Select(c => new ReceiverChainSnapshot(
                c.SenderRatchetPublicKey,
                !IsZeroized && c.ChainKey != null ? c.ChainKey.Span.ToArray() : null,
                c.NextCounter,
                c.SkippedKeys
                    .OrderBy(static kvp => kvp.Key)
                    .Select(kvp => new SkippedMessageKeySnapshot(kvp.Key, IsZeroized ? [] : kvp.Value.Span.ToArray()))
                    .ToList()))
            .ToList();

        return new DirectRatchetSessionSnapshot(
            _rootKey != null && !IsZeroized ? _rootKey.Span.ToArray() : [],
            PreviousSendingChainLength,
            _sendingChain != null
                ? new SenderChainSnapshot(
                    _sendingChain.RatchetPublicKey,
                    !IsZeroized ? _sendingChain.PrivateKey?.Span.ToArray() : null,
                    !IsZeroized ? _sendingChain.ChainKey?.Span.ToArray() : null,
                    _sendingChain.NextCounter)
                : null,
            receiverChains,
            LocalIdentityKey,
            RemoteIdentityKey,
            InitiatorBaseKey,
            Origin,
            PendingPreKey);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static DirectRatchetSession Rehydrate(
        PublicIdentityId ownerIdentityId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        DirectRatchetSessionSnapshot snapshot,
        SessionId? sessionId = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var session = new DirectRatchetSession(
            ownerIdentityId,
            ownerDeviceId,
            remotePeerId,
            remoteDeviceId,
            snapshot.LocalIdentityKey,
            snapshot.RemoteIdentityKey,
            snapshot.InitiatorBaseKey,
            snapshot.Origin,
            sessionId)
        {
            _rootKey = snapshot.RootKey.Length > 0 ? ChainKey.FromSpan(snapshot.RootKey) : null,
            _sendingChain = snapshot.SendingChain != null
                ? new SenderChainState(
                    snapshot.SendingChain.RatchetPublicKey,
                    snapshot.SendingChain.EphemeralPrivateKeyBytes != null ? EphemeralPrivateKey.FromSpan(snapshot.SendingChain.EphemeralPrivateKeyBytes) : null,
                    snapshot.SendingChain.ChainKeyBytes != null ? ChainKey.FromSpan(snapshot.SendingChain.ChainKeyBytes) : null,
                    snapshot.SendingChain.NextCounter)
                : null,
            PreviousSendingChainLength = snapshot.PreviousSendingChainLength,
            PendingPreKey = snapshot.PendingPreKey
        };

        foreach (var receiverSnapshot in snapshot.ReceiverChains)
        {
            var chain = new ReceiverChainState(
                receiverSnapshot.SenderRatchetPublicKey,
                receiverSnapshot.ChainKeyBytes != null ? ChainKey.FromSpan(receiverSnapshot.ChainKeyBytes) : null,
                receiverSnapshot.NextCounter);

            foreach (var skipped in receiverSnapshot.SkippedMessageKeys)
            {
                chain.SkippedKeys[skipped.Counter] = MessageKey.FromSpan(skipped.SeedBytes);
            }

            session._receiverChains.Add(chain);
        }

        return session;
    }

    /// <summary>
    /// Creates an outbound Double Ratchet session initialized directly from the results of a mutual X3DH agreement.
    /// Derives the initial sending chain and root key from the X3DH master shared secret.
    /// </summary>
    public static DomainResult<DirectRatchetSession> CreateFromX3dhInitiator(
        PublicIdentityId ownerIdentityId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        X3dhInitiatorResult x3DhResult,
        DhPublicKey remoteSignedPreKey,
        IdentityKey remoteIdentityKey,
        ICryptoEngine engine,
        SessionId? sessionId = null)
    {
        if (ownerIdentityId == remotePeerId)
        {
            return DomainResult<DirectRatchetSession>.Failure(new DomainError(
                "SELF_SESSION_NOT_ALLOWED", "Cannot initiate Double Ratchet session with self."));
        }

        ArgumentNullException.ThrowIfNull(x3DhResult);
        ArgumentNullException.ThrowIfNull(remoteSignedPreKey);
        ArgumentNullException.ThrowIfNull(remoteIdentityKey);
        ArgumentNullException.ThrowIfNull(engine);

        // Documented deviation from libsignal's `create_chain`: it performs a fresh
        // DH(base_priv, SPK_pub) as the KDF_RK input. The X3DH master secret already
        // incorporates that very DH (dh3) alongside dh1/dh2/dh4 and the PQ KEM secret,
        // so re-DHing adds no entropy or binding — we feed the master secret itself as
        // the DH-equivalent input. Both sides derive identically; deviation is in KDF
        // input formatting only, never in wire state.
        using var initialRoot = ChainKey.FromSpan(x3DhResult.MasterSecret.Span);
        var (nextRoot, sendingChain) = engine.KdfRk(initialRoot, x3DhResult.MasterSecret);

        var session = new DirectRatchetSession(
            ownerIdentityId,
            ownerDeviceId,
            remotePeerId,
            remoteDeviceId,
            localIdentityKey: x3DhResult.InitiatorIdentityKey,
            remoteIdentityKey: remoteIdentityKey,
            initiatorBaseKey: x3DhResult.EphemeralPublicKey,
            origin: RatchetSessionOrigin.LocalNew,
            sessionId: sessionId)
        {
            _rootKey = nextRoot,
            _sendingChain = new SenderChainState(x3DhResult.EphemeralPublicKey, x3DhResult.EphemeralPrivateKey, sendingChain, 0)
        };

        // Placeholder receiver chain keyed by the remote's signed pre-key: the peer's
        // stand-in ratchet key until their first real ratchet turn arrives.
        session._receiverChains.Add(new ReceiverChainState(remoteSignedPreKey, chainKey: null, nextCounter: 0));

        return DomainResult<DirectRatchetSession>.Success(session);
    }

    /// <summary>
    /// Creates an inbound Double Ratchet session initialized directly from the results of a mutual X3DH responder agreement.
    /// Derives the matching initial receiving chain and root key from the X3DH master shared secret.
    /// </summary>
    public static DomainResult<DirectRatchetSession> CreateFromX3dhResponder(
        PublicIdentityId ownerIdentityId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        IdentityKey localIdentityKey,
        IdentityKey remoteIdentityKey,
        SharedSecret masterSecret,
        DhPublicKey remoteEphemeralPublicKey,
        ICryptoEngine engine,
        SessionId? sessionId = null)
    {
        if (ownerIdentityId == remotePeerId)
        {
            return DomainResult<DirectRatchetSession>.Failure(new DomainError(
                "SELF_SESSION_NOT_ALLOWED", "Cannot initiate Double Ratchet session with self."));
        }

        ArgumentNullException.ThrowIfNull(localIdentityKey);
        ArgumentNullException.ThrowIfNull(remoteIdentityKey);
        ArgumentNullException.ThrowIfNull(masterSecret);
        ArgumentNullException.ThrowIfNull(remoteEphemeralPublicKey);
        ArgumentNullException.ThrowIfNull(engine);

        // Same documented deviation as CreateFromX3dhInitiator: KDF_RK's DH input is the
        // master secret itself (which already binds DH(eph, SPK) via X3DH dh3) rather
        // than a redundant re-computation of that DH.
        using var initialRoot = ChainKey.FromSpan(masterSecret.Span);
        var (nextRoot, receivingChain) = engine.KdfRk(initialRoot, masterSecret);

        var session = new DirectRatchetSession(
            ownerIdentityId,
            ownerDeviceId,
            remotePeerId,
            remoteDeviceId,
            localIdentityKey,
            remoteIdentityKey,
            initiatorBaseKey: remoteEphemeralPublicKey,
            origin: RatchetSessionOrigin.Remote,
            sessionId: sessionId)
        {
            _rootKey = nextRoot
        };

        session._receiverChains.Add(new ReceiverChainState(remoteEphemeralPublicKey, receivingChain, nextCounter: 0));

        return DomainResult<DirectRatchetSession>.Success(session);
    }

    /// <summary>
    /// Initiates an outbound Double Ratchet session using the remote peer's pre-key bundle.
    /// Verifies the signed pre-key signature against the peer's identity key before deriving the initial sending chain.
    /// </summary>
    public static DomainResult<DirectRatchetSession> InitiateOutbound(
        PublicIdentityId ownerIdentityId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        PreKeyBundle peerBundle,
        IdentityKey localIdentityKey,
        ICryptoEngine engine,
        SessionId? sessionId = null)
    {
        if (peerBundle == null)
        {
            return DomainResult<DirectRatchetSession>.Failure(new DomainError(
                "NULL_PREKEY_BUNDLE", "Remote pre-key bundle cannot be null."));
        }

        ArgumentNullException.ThrowIfNull(localIdentityKey);
        ArgumentNullException.ThrowIfNull(engine);

        if (ownerIdentityId == remotePeerId)
        {
            return DomainResult<DirectRatchetSession>.Failure(new DomainError(
                "SELF_SESSION_NOT_ALLOWED", "Cannot initiate Double Ratchet session with self."));
        }

        if (!engine.VerifyEd25519Signature(
                peerBundle.IdentityKey,
                peerBundle.SignedPreKey.Span,
                peerBundle.SignedPreKeySignature.Span))
        {
            return DomainResult<DirectRatchetSession>.Failure(new DomainError(
                "INVALID_SIGNED_PREKEY_SIGNATURE", "Remote signed prekey signature is invalid or forged."));
        }

        // Generate Alice's initial ephemeral key pair
        var (ephemeralPriv, ephemeralPub) = engine.GenerateEphemeralKeyPair();

        // Perform initial DH between Alice's ephemeral private key and Bob's signed pre-key
        using var dhSecret = engine.ComputeDiffieHellman(ephemeralPriv.Span, peerBundle.SignedPreKey.Span);

        // Derive root key and initial sending chain key
        Span<byte> zeroRoot = stackalloc byte[32];
        using var initialRoot = ChainKey.FromSpan(zeroRoot);
        var (nextRoot, sendingChain) = engine.KdfRk(initialRoot, dhSecret);

        var session = new DirectRatchetSession(
            ownerIdentityId,
            ownerDeviceId,
            remotePeerId,
            peerBundle.DeviceId,
            localIdentityKey,
            peerBundle.IdentityKey,
            initiatorBaseKey: ephemeralPub,
            origin: RatchetSessionOrigin.LocalNew,
            sessionId: sessionId)
        {
            _rootKey = nextRoot,
            _sendingChain = new SenderChainState(ephemeralPub, ephemeralPriv, sendingChain, 0)
        };

        session._receiverChains.Add(new ReceiverChainState(peerBundle.SignedPreKey, chainKey: null, nextCounter: 0));

        return DomainResult<DirectRatchetSession>.Success(session);
    }

    /// <summary>
    /// Initiates an inbound Double Ratchet session upon receiving an initial message with the sender's ephemeral public key.
    /// Computes the matching root key and initial receiving chain key, ready to decrypt incoming messages.
    /// </summary>
    public static DomainResult<DirectRatchetSession> InitiateInbound(
        PublicIdentityId ownerIdentityId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        IdentityKey localIdentityKey,
        IdentityKey remoteIdentityKey,
        EphemeralPrivateKey localSignedPreKeyPriv,
        DhPublicKey remoteEphemeralPublicKey,
        ICryptoEngine engine,
        SessionId? sessionId = null)
    {
        if (ownerIdentityId == remotePeerId)
        {
            return DomainResult<DirectRatchetSession>.Failure(new DomainError(
                "SELF_SESSION_NOT_ALLOWED", "Cannot initiate Double Ratchet session with self."));
        }

        ArgumentNullException.ThrowIfNull(localIdentityKey);
        ArgumentNullException.ThrowIfNull(remoteIdentityKey);

        // Perform initial DH between Bob's signed pre-key private key and Alice's ephemeral public key
        using var dhSecret = engine.ComputeDiffieHellman(localSignedPreKeyPriv.Span, remoteEphemeralPublicKey.Span);

        // Derive matching root key and initial receiving chain key
        Span<byte> zeroRoot = stackalloc byte[32];
        using var initialRoot = ChainKey.FromSpan(zeroRoot);
        var (nextRoot, receivingChain) = engine.KdfRk(initialRoot, dhSecret);

        var session = new DirectRatchetSession(
            ownerIdentityId,
            ownerDeviceId,
            remotePeerId,
            remoteDeviceId,
            localIdentityKey,
            remoteIdentityKey,
            initiatorBaseKey: remoteEphemeralPublicKey,
            origin: RatchetSessionOrigin.Remote,
            sessionId: sessionId)
        {
            _rootKey = nextRoot
        };

        session._receiverChains.Add(new ReceiverChainState(remoteEphemeralPublicKey, receivingChain, nextCounter: 0));

        return DomainResult<DirectRatchetSession>.Success(session);
    }

    /// <summary>Framework-facing mutator — only the owning <see cref="DirectRatchetSessionRecord"/> stamps origins.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void SetOrigin(RatchetSessionOrigin origin) => Origin = origin;

    /// <summary>Framework-facing mutator — only the record serializer restores pending pre-key state.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void SetPendingPreKey(UnacknowledgedPreKeyState pendingPreKey) => PendingPreKey = pendingPreKey;

    /// <summary>
    /// The peer proved receipt of this session: clears any <see cref="PendingPreKey"/> and
    /// transitions <c>LocalNew → LocalAcked</c> (idempotent for <c>Remote</c> sessions).
    /// </summary>
    public void MarkAcknowledgedByPeer()
    {
        PendingPreKey = null;
        if (Origin == RatchetSessionOrigin.LocalNew)
        {
            Origin = RatchetSessionOrigin.LocalAcked;
        }
    }

    /// <summary>Clears unacknowledged pre-key wrapping when the session moves to the archive list.</summary>
    internal void OnArchive() => PendingPreKey = null;

    public DomainResult<(uint MessageCounter, MessageKey Key, DhPublicKey? EphemeralPublicKey)> StepSendingChain(ICryptoEngine engine)
    {
        if (IsZeroized)
        {
            return DomainResult<(uint, MessageKey, DhPublicKey?)>.Failure(new DomainError("INVALID_SESSION_STATE", "Sending chain key is not available or has been zeroized."));
        }

        if (_sendingChain?.ChainKey == null && RemoteEphemeralPublicKey != null)
        {
            var ratchetResult = StepDhRatchet(RemoteEphemeralPublicKey, engine);
            if (ratchetResult.IsFailure)
            {
                return DomainResult<(uint, MessageKey, DhPublicKey?)>.Failure(ratchetResult.Error);
            }
        }

        if (_sendingChain?.ChainKey == null)
        {
            return DomainResult<(uint, MessageKey, DhPublicKey?)>.Failure(new DomainError("INVALID_SESSION_STATE", "Sending chain key is not available or has been zeroized."));
        }

        var previousChainKey = _sendingChain.ChainKey;
        var (nextChainKey, messageKey) = engine.StepRatchet(previousChainKey);

        _sendingChain.ChainKey = nextChainKey;
        previousChainKey.Dispose();

        uint counter = _sendingChain.NextCounter++;
        return DomainResult<(uint, MessageKey, DhPublicKey?)>.Success((counter, messageKey, LocalEphemeralPublicKey));
    }

    /// <summary>
    /// Derives the <see cref="MessageKey"/> for (<paramref name="senderEphemeralKey"/>, <paramref name="counter"/>)
    /// from the matching live receiver chain: pops a staged skipped key for counters behind
    /// <c>NextCounter</c> (<see langword="DUPLICATE_MESSAGE"/> when already consumed), or steps
    /// the chain forward staging intermediate keys when the counter is ahead.
    /// </summary>
    public DomainResult<MessageKey> ConsumeReceivingKey(DhPublicKey? senderEphemeralKey, uint counter, ICryptoEngine engine)
    {
        if (IsZeroized)
        {
            return DomainResult<MessageKey>.Failure(new DomainError("INVALID_SESSION_STATE", "Session has been zeroized."));
        }

        ArgumentNullException.ThrowIfNull(engine);

        var chain = FindReceiverChain(senderEphemeralKey);
        if (chain == null)
        {
            return DomainResult<MessageKey>.Failure(new DomainError(
                "RECEIVER_CHAIN_NOT_FOUND", "No receiver chain exists for the supplied sender ratchet key."));
        }

        if (counter < chain.NextCounter)
        {
            if (chain.SkippedKeys.Remove(counter, out var skippedKey))
            {
                return DomainResult<MessageKey>.Success(skippedKey);
            }

            return DomainResult<MessageKey>.Failure(new DomainError(
                "DUPLICATE_MESSAGE", $"Message counter {counter} was already consumed on this receiver chain."));
        }

        var forwardJump = counter - chain.NextCounter;
        if (forwardJump > MaxForwardJumps)
        {
            return DomainResult<MessageKey>.Failure(new DomainError(
                "FORWARD_JUMPS_EXCEEDED", $"Forward jump of {forwardJump} exceeds max of {MaxForwardJumps}."));
        }

        if (chain.SkippedKeys.Count + forwardJump > MaxSkippedKeysPerChain)
        {
            return DomainResult<MessageKey>.Failure(new DomainError(
                "SKIP_THRESHOLD_EXCEEDED", $"Skipping {forwardJump} messages exceeds max of {MaxSkippedKeysPerChain} per receiver chain."));
        }

        if (chain.ChainKey == null)
        {
            return DomainResult<MessageKey>.Failure(new DomainError(
                "INVALID_SESSION_STATE", "Receiving chain key is not available or has been zeroized."));
        }

        while (chain.NextCounter < counter)
        {
            var stagedChainKey = chain.ChainKey;
            var (stagedNext, stagedMessageKey) = engine.StepRatchet(stagedChainKey);

            chain.ChainKey = stagedNext;
            stagedChainKey.Dispose();
            chain.SkippedKeys[chain.NextCounter] = stagedMessageKey;
            chain.NextCounter++;
        }

        var currentChainKey = chain.ChainKey;
        var (nextChainKey, messageKey) = engine.StepRatchet(currentChainKey);

        chain.ChainKey = nextChainKey;
        currentChainKey.Dispose();
        chain.NextCounter = counter + 1;

        return DomainResult<MessageKey>.Success(messageKey);
    }

    /// <summary>
    /// Finds-or-appends the receiver chain for <paramref name="newRemoteEphemeralKey"/> (rotating
    /// the root key through a DH receive step), then resets the sending chain via a DH send step.
    /// Prior receiver chains stay live for out-of-order delivery; the oldest beyond
    /// <see cref="MaxReceiverChains"/> is zeroized and evicted.
    /// </summary>
    public DomainResult StepDhRatchet(DhPublicKey newRemoteEphemeralKey, ICryptoEngine engine)
    {
        if (IsZeroized || _rootKey == null)
        {
            return DomainResult.Failure(new DomainError("INVALID_SESSION_STATE", "Root key is not available or has been zeroized."));
        }

        if (newRemoteEphemeralKey == null)
        {
            return DomainResult.Failure(new DomainError("NULL_EPHEMERAL_KEY", "Remote ephemeral public key cannot be null."));
        }

        var existingChain = FindReceiverChain(newRemoteEphemeralKey);
        if (existingChain is { ChainKey: not null } && _sendingChain?.ChainKey != null)
        {
            // Already ratcheted to this ephemeral key and sending chain is ready.
            return DomainResult.Success();
        }

        // DH receive step: existing local ratchet private key + new remote ratchet key.
        // Prior receiver chains are NOT killed — out-of-order messages still decrypt.
        if (existingChain?.ChainKey == null && _sendingChain?.PrivateKey != null)
        {
            using var dhRecv = engine.ComputeDiffieHellman(_sendingChain.PrivateKey.Span, newRemoteEphemeralKey.Span);
            var (r1, receivingChain) = engine.KdfRk(_rootKey, dhRecv);

            _rootKey.Dispose();
            _rootKey = r1;

            if (existingChain == null)
            {
                _receiverChains.Add(new ReceiverChainState(newRemoteEphemeralKey, receivingChain, nextCounter: 0));
                while (_receiverChains.Count > MaxReceiverChains)
                {
                    _receiverChains[0].Zeroize();
                    _receiverChains.RemoveAt(0);
                }
            }
            else
            {
                // Placeholder receiver chain (e.g. initiator's signed pre-key stand-in) gains its live chain key.
                existingChain.ChainKey = receivingChain;
            }

            PreviousSendingChainLength = _sendingChain.NextCounter;
        }

        // DH send step: generate new local ratchet pair, DH with the new remote key.
        _sendingChain?.Zeroize();

        var (newLocalPriv, newLocalPub) = engine.GenerateEphemeralKeyPair();

        using var dhSend = engine.ComputeDiffieHellman(newLocalPriv.Span, newRemoteEphemeralKey.Span);
        var (r2, sendingChain) = engine.KdfRk(_rootKey, dhSend);

        _rootKey.Dispose();
        _rootKey = r2;

        _sendingChain = new SenderChainState(newLocalPub, newLocalPriv, sendingChain, nextCounter: 0);

        return DomainResult.Success();
    }

    private ReceiverChainState? FindReceiverChain(DhPublicKey? senderRatchetKey)
        => _receiverChains.FirstOrDefault(c => c.SenderRatchetPublicKey == senderRatchetKey);

    public void Zeroize()
    {
        if (IsZeroized) return;

        _rootKey?.Dispose();
        _rootKey = null;

        _sendingChain?.Zeroize();
        _sendingChain = null;

        foreach (var chain in _receiverChains)
        {
            chain.Zeroize();
        }

        _receiverChains.Clear();
        PendingPreKey = null;

        IsZeroized = true;
    }

    public void Dispose()
    {
        Zeroize();
    }
}
