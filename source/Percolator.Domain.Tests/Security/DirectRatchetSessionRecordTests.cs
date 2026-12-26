using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Tests.Security;

[TestFixture]
public class DirectRatchetSessionRecordTests
{
    private PublicIdentityId _aliceId;
    private PublicIdentityId _bobId;
    private PublicIdentityId _relayId;
    private DeviceId _device1;
    private IdentityKey _aliceIdentityKey = null!;
    private IdentityKey _bobIdentityKey = null!;

    [SetUp]
    public void SetUp()
    {
        _aliceId = PublicIdentityId.New();
        _bobId = PublicIdentityId.New();
        _relayId = PublicIdentityId.New();
        _device1 = DeviceId.Primary;
        _aliceIdentityKey = IdentityKey.FromSpan(Enumerable.Repeat((byte)0xA1, 32).ToArray());
        _bobIdentityKey = IdentityKey.FromSpan(Enumerable.Repeat((byte)0xB1, 32).ToArray());
    }

    private DirectRatchetSessionRecord CreateRecord()
        => new(_aliceId, _device1, _bobId, _device1, _relayId);

    private DirectRatchetSession CreateSession(byte baseKeyFill, RatchetSessionOrigin origin = RatchetSessionOrigin.Remote)
    {
        var baseKeyBytes = Enumerable.Repeat(baseKeyFill, 32).ToArray();
        var snapshot = new DirectRatchetSessionSnapshot(
            new byte[32],
            0,
            null,
            [],
            _aliceIdentityKey,
            _bobIdentityKey,
            DhPublicKey.FromSpan(baseKeyBytes),
            origin,
            PendingPreKey: null);

        return DirectRatchetSession.Rehydrate(_aliceId, _device1, _bobId, _device1, snapshot);
    }

    private static DhPublicKey Pub(byte fill) => DhPublicKey.FromSpan(Enumerable.Repeat(fill, 32).ToArray());

    [Test]
    public void InstallLocalInitiation_StampsLocalNew_ArchivesActive_AndResetsTahiniState()
    {
        var record = CreateRecord();
        record.CommitPeerInitiation(CreateSession(0x01), NewSessionPlacement.Active);
        var staleActive = record.ActiveSession;

        var local = CreateSession(0x02);
        record.InstallLocalInitiation(local);

        record.ActiveSession.Should().Be(local);
        record.ActiveSession!.Origin.Should().Be(RatchetSessionOrigin.LocalNew);
        record.ArchivedSessions.Should().ContainSingle().Which.Should().Be(staleActive);
        record.LastAct.Should().Be(TahiniLastAct.Unset);
        record.DirectionChangeCount.Should().Be(0);
    }

    [Test]
    public void DecidePeerInitiationPlacement_NoActiveSession_PlacesActive()
    {
        var record = CreateRecord();

        record.DecidePeerInitiationPlacement(Pub(0x10), _bobIdentityKey)
            .Should().Be(NewSessionPlacement.Active);
    }

    [Test]
    public void DecidePeerInitiationPlacement_ActiveKnownByPeer_PlacesActive()
    {
        var record = CreateRecord();
        record.CommitPeerInitiation(CreateSession(0x01, RatchetSessionOrigin.LocalAcked), NewSessionPlacement.Active);

        record.DecidePeerInitiationPlacement(Pub(0x10), _bobIdentityKey)
            .Should().Be(NewSessionPlacement.Active);
    }

    [Test]
    public void DecidePeerInitiationPlacement_DifferentRemoteIdentity_PlacesActive()
    {
        var record = CreateRecord();
        record.CommitPeerInitiation(CreateSession(0x01), NewSessionPlacement.Active);

        var otherIdentity = IdentityKey.FromSpan(Enumerable.Repeat((byte)0xC1, 32).ToArray());
        record.DecidePeerInitiationPlacement(Pub(0x10), otherIdentity)
            .Should().Be(NewSessionPlacement.Active);
    }

    [Test]
    public void DecidePeerInitiationPlacement_SimultaneousInitiation_LexicographicallyHigherBaseKeyWins()
    {
        // Local initiation in flight (LocalNew, not yet acknowledged). A competing peer
        // initiation deterministically wins Active only when its InitiatorBaseKey sorts higher.
        var record = CreateRecord();
        record.InstallLocalInitiation(CreateSession(0x10, RatchetSessionOrigin.LocalNew));

        record.DecidePeerInitiationPlacement(Pub(0x20), _bobIdentityKey)
            .Should().Be(NewSessionPlacement.Active, "higher lexicographic InitiatorBaseKey wins");

        record.DecidePeerInitiationPlacement(Pub(0x05), _bobIdentityKey)
            .Should().Be(NewSessionPlacement.Archived, "lower InitiatorBaseKey loses the tie-break");
    }

    [Test]
    public void CommitPeerInitiation_Active_ArchivesPriorActive_AndStampsRemote()
    {
        var record = CreateRecord();
        record.InstallLocalInitiation(CreateSession(0x10, RatchetSessionOrigin.LocalNew));
        var priorLocal = record.ActiveSession;

        var peerSession = CreateSession(0x20);
        record.CommitPeerInitiation(peerSession, NewSessionPlacement.Active);

        record.ActiveSession.Should().Be(peerSession);
        record.ActiveSession!.Origin.Should().Be(RatchetSessionOrigin.Remote);
        record.ArchivedSessions.Should().ContainSingle().Which.Should().Be(priorLocal);
        record.LastAct.Should().Be(TahiniLastAct.ReceiveActive);
        record.DirectionChangeCount.Should().Be(0);
    }

    [Test]
    public void CommitPeerInitiation_Archived_InsertsNewestFirst_AndKeepsActive()
    {
        var record = CreateRecord();
        record.InstallLocalInitiation(CreateSession(0x10, RatchetSessionOrigin.LocalNew));
        var active = record.ActiveSession;

        var losingPeer = CreateSession(0x05);
        record.CommitPeerInitiation(losingPeer, NewSessionPlacement.Archived);

        record.ActiveSession.Should().Be(active);
        record.ArchivedSessions.Should().ContainSingle().Which.Should().Be(losingPeer);
        losingPeer.Origin.Should().Be(RatchetSessionOrigin.Remote);
    }

    [Test]
    public void OnReceiveActive_AcknowledgesLocalInitiation()
    {
        var record = CreateRecord();
        record.InstallLocalInitiation(CreateSession(0x10, RatchetSessionOrigin.LocalNew));
        record.ActiveSession!.IsKnownByPeer.Should().BeFalse();

        record.OnReceiveActive();

        record.ActiveSession!.Origin.Should().Be(RatchetSessionOrigin.LocalAcked);
        record.ActiveSession!.IsKnownByPeer.Should().BeTrue();
        record.LastAct.Should().Be(TahiniLastAct.ReceiveActive);
    }

    [Test]
    public void OnSend_OnReceiveInactive_Alternation_IncrementsDirectionChangeCount()
    {
        var record = CreateRecord();
        record.CommitPeerInitiation(CreateSession(0x10), NewSessionPlacement.Active);
        var archived = CreateSession(0x20);
        record.CommitPeerInitiation(archived, NewSessionPlacement.Archived);

        record.OnSend(); // Send -> count 0->0? LastAct was ReceiveActive; no increment, LastAct=Send
        record.DirectionChangeCount.Should().Be(0);

        record.OnReceiveInactive(archived); // Send -> ReceiveInactive: +1
        record.DirectionChangeCount.Should().Be(1);

        record.OnSend(); // ReceiveInactive -> Send: +1
        record.DirectionChangeCount.Should().Be(2);

        record.OnReceiveInactive(archived); // Send -> ReceiveInactive: +1
        record.DirectionChangeCount.Should().Be(3);
    }

    [Test]
    public void OnReceiveInactive_DeadlockBreak_ArchivesActiveAfterMaxDirectionChanges()
    {
        var record = CreateRecord();
        record.CommitPeerInitiation(CreateSession(0x10), NewSessionPlacement.Active);
        var archived = CreateSession(0x20);
        record.CommitPeerInitiation(archived, NewSessionPlacement.Archived);

        // Alternate Send -> ReceiveInactive; each pair adds two direction changes and the
        // archive check runs inside OnReceiveInactive, so four pairs push the count past 5.
        for (var i = 0; i < 4; i++)
        {
            record.OnSend();
            record.OnReceiveInactive(archived);
        }

        // 7 > MaxDirectionChanges (5) -> deadlocked active session is archived, counter resets.
        record.ActiveSession.Should().BeNull();
        record.DirectionChangeCount.Should().Be(0);
        record.ArchivedSessions.Count.Should().Be(2);
    }

    [Test]
    public void ArchiveCurrentActiveSession_TrimsToMaxAndZeroizesOldest()
    {
        var record = CreateRecord();
        var sessions = new List<DirectRatchetSession>();
        for (var i = 0; i < DirectRatchetSession.MaxArchivedSessions + 2; i++)
        {
            var session = CreateSession((byte)(0x10 + i));
            sessions.Add(session);
            record.InstallLocalInitiation(session);
        }

        // The oldest session (index 0) was archived out beyond MaxArchivedSessions and zeroized.
        record.ArchivedSessions.Count.Should().Be(DirectRatchetSession.MaxArchivedSessions);
        record.ArchivedSessions.Should().NotContain(sessions[0]);
        sessions[0].IsZeroized.Should().BeTrue();
    }

    [Test]
    public void GetSessionCandidates_OrdersActiveFirst_ThenArchivesNewestFirst()
    {
        var record = CreateRecord();
        var s1 = CreateSession(0x10);
        var s2 = CreateSession(0x20);
        var s3 = CreateSession(0x30);
        record.InstallLocalInitiation(s1);
        record.InstallLocalInitiation(s2);
        record.InstallLocalInitiation(s3);

        var candidates = record.GetSessionCandidates();

        candidates.Should().HaveCount(3);
        candidates[0].Session.Should().Be(s3);
        candidates[0].IsActive.Should().BeTrue();
        candidates[1].Session.Should().Be(s2);
        candidates[1].IsActive.Should().BeFalse();
        candidates[1].ArchivedIndex.Should().Be(0);
        candidates[2].Session.Should().Be(s1);
        candidates[2].ArchivedIndex.Should().Be(1);
    }

    [Test]
    public void FindSessionByInitiatorBaseKey_LocatesActiveAndArchived()
    {
        var record = CreateRecord();
        var active = CreateSession(0x10);
        var archived = CreateSession(0x20);
        record.InstallLocalInitiation(archived);
        record.InstallLocalInitiation(active);

        record.FindSessionByInitiatorBaseKey(Pub(0x10))!.Value.IsActive.Should().BeTrue();
        var archivedMatch = record.FindSessionByInitiatorBaseKey(Pub(0x20))!.Value;
        archivedMatch.IsActive.Should().BeFalse();
        archivedMatch.ArchivedIndex.Should().Be(0);
        record.FindSessionByInitiatorBaseKey(Pub(0x99)).Should().BeNull();
    }

    [Test]
    public void ReplaceArchivedSession_ZeroizesReplacedSession()
    {
        var record = CreateRecord();
        var archived = CreateSession(0x20);
        record.InstallLocalInitiation(archived);
        record.InstallLocalInitiation(CreateSession(0x10));

        var clone = archived.Clone();
        record.ReplaceArchivedSession(0, clone);

        archived.IsZeroized.Should().BeTrue();
        record.ArchivedSessions[0].Should().Be(clone);
    }

    [Test]
    public void Zeroize_ZeroizesAllSessionsAndClears()
    {
        var record = CreateRecord();
        record.InstallLocalInitiation(CreateSession(0x20));
        var active = CreateSession(0x10);
        record.InstallLocalInitiation(active);
        var archived = record.ArchivedSessions[0];

        record.Zeroize();

        record.IsZeroized.Should().BeTrue();
        active.IsZeroized.Should().BeTrue();
        archived.IsZeroized.Should().BeTrue();
        record.ActiveSession.Should().BeNull();
        record.ArchivedSessions.Should().BeEmpty();
    }
}
