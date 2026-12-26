using System.ComponentModel;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Security.Model;

public enum TahiniLastAct
{
    Send = 0,
    ReceiveActive = 1,
    ReceiveInactive = 2,
    Unset = 3
}

public enum NewSessionPlacement
{
    Active = 0,
    Archived = 1
}

public readonly record struct SessionLookupMatch(DirectRatchetSession Session, bool IsActive, int ArchivedIndex = -1);

/// <summary>
/// Single atomic session record per (Owner, OwnerDevice, Peer, PeerDevice, RelayIdentityId),
/// mirroring libsignal's <c>RecordStructure</c>: one active <see cref="DirectRatchetSession"/>,
/// up to <see cref="DirectRatchetSession.MaxArchivedSessions"/> archived sessions (newest-first),
/// and the <c>Tahini</c> simultaneous-initiation / deadlock state machine.
/// </summary>
public sealed class DirectRatchetSessionRecord : ISensitiveSecret
{
    public DirectRatchetSessionRecord(
        PublicIdentityId ownerIdentityId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId)
    {
        if (!ownerIdentityId.IsValid) throw new ArgumentException("OwnerIdentityId cannot be empty.", nameof(ownerIdentityId));
        if (!remotePeerId.IsValid) throw new ArgumentException("RemotePeerId cannot be empty.", nameof(remotePeerId));
        if (!ownerDeviceId.IsValid) throw new ArgumentException("OwnerDeviceId cannot be empty.", nameof(ownerDeviceId));
        if (!remoteDeviceId.IsValid) throw new ArgumentException("RemoteDeviceId cannot be empty.", nameof(remoteDeviceId));
        if (!relayIdentityId.IsValid) throw new ArgumentException("RelayIdentityId cannot be empty.", nameof(relayIdentityId));

        OwnerIdentityId = ownerIdentityId;
        OwnerDeviceId = ownerDeviceId;
        RemotePeerId = remotePeerId;
        RemoteDeviceId = remoteDeviceId;
        RelayIdentityId = relayIdentityId;
    }

    public PublicIdentityId OwnerIdentityId { get; }
    public DeviceId OwnerDeviceId { get; }
    public PublicIdentityId RemotePeerId { get; }
    public DeviceId RemoteDeviceId { get; }
    public PublicIdentityId RelayIdentityId { get; }

    public DirectRatchetSession? ActiveSession { get; private set; }

    private readonly List<DirectRatchetSession> _archivedSessions = [];
    /// <summary>Archived sessions, newest-first (max <see cref="DirectRatchetSession.MaxArchivedSessions"/>).</summary>
    public IReadOnlyList<DirectRatchetSession> ArchivedSessions => _archivedSessions;

    public TahiniLastAct LastAct { get; private set; } = TahiniLastAct.Unset;
    public uint DirectionChangeCount { get; private set; }
    public bool IsZeroized { get; private set; }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static DirectRatchetSessionRecord Rehydrate(
        PublicIdentityId ownerIdentityId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId,
        DirectRatchetSession? activeSession,
        IReadOnlyList<DirectRatchetSession> archivedSessions,
        TahiniLastAct lastAct,
        uint directionChangeCount)
    {
        var record = new DirectRatchetSessionRecord(ownerIdentityId, ownerDeviceId, remotePeerId, remoteDeviceId, relayIdentityId)
        {
            ActiveSession = activeSession,
            LastAct = lastAct,
            DirectionChangeCount = directionChangeCount
        };
        record._archivedSessions.AddRange(archivedSessions);
        return record;
    }

    /// <summary>Ordered trial-decryption candidates: active session first, then archives newest-first.</summary>
    public IReadOnlyList<SessionLookupMatch> GetSessionCandidates()
    {
        var candidates = new List<SessionLookupMatch>(_archivedSessions.Count + 1);
        if (ActiveSession != null)
        {
            candidates.Add(new SessionLookupMatch(ActiveSession, IsActive: true));
        }

        for (var i = 0; i < _archivedSessions.Count; i++)
        {
            candidates.Add(new SessionLookupMatch(_archivedSessions[i], IsActive: false, i));
        }

        return candidates;
    }

    /// <summary>Locates a session by its unique initiation id (<c>alice_base_key</c>).</summary>
    public SessionLookupMatch? FindSessionByInitiatorBaseKey(DhPublicKey baseKey)
    {
        ArgumentNullException.ThrowIfNull(baseKey);

        if (ActiveSession != null && ActiveSession.InitiatorBaseKey.Equals(baseKey))
        {
            return new SessionLookupMatch(ActiveSession, IsActive: true);
        }

        for (var i = 0; i < _archivedSessions.Count; i++)
        {
            if (_archivedSessions[i].InitiatorBaseKey.Equals(baseKey))
            {
                return new SessionLookupMatch(_archivedSessions[i], IsActive: false, i);
            }
        }

        return null;
    }

    /// <summary><c>tahini::on_initiate</c> — stamps <see cref="RatchetSessionOrigin.LocalNew"/>, archives the current active session.</summary>
    public void InstallLocalInitiation(DirectRatchetSession newSession)
    {
        ArgumentNullException.ThrowIfNull(newSession);
        newSession.SetOrigin(RatchetSessionOrigin.LocalNew);
        ArchiveCurrentActiveSession();
        ActiveSession = newSession;
        DirectionChangeCount = 0;
        LastAct = TahiniLastAct.Unset;
    }

    /// <summary>
    /// <c>tahini::decide_initiation_placement</c> — a peer initiation wins Active when the
    /// current active session is missing, already acknowledged by the peer, belongs to a
    /// different remote identity, or loses the lexicographical InitiatorBaseKey tie-break
    /// (both peers deterministically pick the same winner).
    /// </summary>
    public NewSessionPlacement DecidePeerInitiationPlacement(DhPublicKey incomingBaseKey, IdentityKey incomingRemoteIdentity)
    {
        ArgumentNullException.ThrowIfNull(incomingBaseKey);
        ArgumentNullException.ThrowIfNull(incomingRemoteIdentity);

        if (ActiveSession == null ||
            ActiveSession.IsKnownByPeer ||
            !ActiveSession.RemoteIdentityKey.Equals(incomingRemoteIdentity) ||
            incomingBaseKey.Span.SequenceCompareTo(ActiveSession.InitiatorBaseKey.Span) > 0)
        {
            return NewSessionPlacement.Active;
        }

        return NewSessionPlacement.Archived;
    }

    /// <summary><c>tahini::commit_received_initiation</c> — stamps <see cref="RatchetSessionOrigin.Remote"/> and installs per placement.</summary>
    public void CommitPeerInitiation(DirectRatchetSession newSession, NewSessionPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(newSession);
        newSession.SetOrigin(RatchetSessionOrigin.Remote);

        if (placement == NewSessionPlacement.Active)
        {
            ArchiveCurrentActiveSession();
            ActiveSession = newSession;
            DirectionChangeCount = 0;
            LastAct = TahiniLastAct.ReceiveActive;
        }
        else
        {
            _archivedSessions.Insert(0, newSession);
            TrimArchived();
        }
    }

    /// <summary><c>tahini::on_send</c>.</summary>
    public void OnSend()
    {
        if (LastAct == TahiniLastAct.ReceiveInactive)
        {
            DirectionChangeCount++;
        }

        LastAct = TahiniLastAct.Send;
    }

    /// <summary><c>tahini::on_receive_active</c> — an authenticated message on the active session acknowledges it.</summary>
    public void OnReceiveActive()
    {
        ActiveSession?.MarkAcknowledgedByPeer();
        LastAct = TahiniLastAct.ReceiveActive;
    }

    /// <summary>
    /// <c>tahini::on_receive_inactive</c> — alternating <c>Send ↔ ReceiveInactive</c> drives
    /// <see cref="DirectionChangeCount"/>; past <see cref="DirectRatchetSession.MaxDirectionChanges"/>
    /// the deadlocked active session is archived so the next send re-initiates cleanly.
    /// </summary>
    public void OnReceiveInactive(DirectRatchetSession archivedSession)
    {
        ArgumentNullException.ThrowIfNull(archivedSession);
        archivedSession.MarkAcknowledgedByPeer();
        if (LastAct == TahiniLastAct.Send)
        {
            DirectionChangeCount++;
        }

        LastAct = TahiniLastAct.ReceiveInactive;
        if (DirectionChangeCount > DirectRatchetSession.MaxDirectionChanges)
        {
            ArchiveCurrentActiveSession();
            DirectionChangeCount = 0;
        }
    }

    /// <summary>
    /// Moves the active session onto the archive list (instead of hard-deleting) so in-flight
    /// packets still decrypt — used by the deadlock break and decryption-error recovery.
    /// </summary>
    public void ArchiveCurrentActiveSession()
    {
        if (ActiveSession == null)
        {
            return;
        }

        ActiveSession.OnArchive();
        _archivedSessions.Insert(0, ActiveSession);
        ActiveSession = null;
        TrimArchived();
    }

    /// <summary>Commits a trial-decrypted clone into the active slot, zeroizing the replaced session.</summary>
    public void ReplaceActiveSession(DirectRatchetSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!ReferenceEquals(ActiveSession, session))
        {
            ActiveSession?.Zeroize();
        }

        ActiveSession = session;
    }

    /// <summary>Commits a trial-decrypted clone into an archive slot, zeroizing the replaced session.</summary>
    public void ReplaceArchivedSession(int index, DirectRatchetSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (index < 0 || index >= _archivedSessions.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        if (!ReferenceEquals(_archivedSessions[index], session))
        {
            _archivedSessions[index].Zeroize();
        }

        _archivedSessions[index] = session;
    }

    private void TrimArchived()
    {
        while (_archivedSessions.Count > DirectRatchetSession.MaxArchivedSessions)
        {
            _archivedSessions[^1].Zeroize();
            _archivedSessions.RemoveAt(_archivedSessions.Count - 1);
        }
    }

    public void Zeroize()
    {
        if (IsZeroized) return;

        ActiveSession?.Zeroize();
        ActiveSession = null;

        foreach (var session in _archivedSessions)
        {
            session.Zeroize();
        }

        _archivedSessions.Clear();
        IsZeroized = true;
    }

    public void Dispose()
    {
        Zeroize();
    }
}
