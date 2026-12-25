namespace Percolator.Infrastructure.Tests.Persistence.Vault;

using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

[TestFixture]
public sealed class RatchetRecordFlowReproTests
{
    private SqliteTestDb _testDb = null!;
    private SqliteRatchetSessionRepository _repo = null!;
    private SignalCryptoEngine _engine = null!;

    private static readonly PublicIdentityId Alice = PublicIdentityId.New();
    private static readonly PublicIdentityId Bob = PublicIdentityId.New();
    private static readonly DeviceId Dev1 = DeviceId.Primary;
    private static readonly PublicIdentityId Relay = PublicIdentityId.New();
    private static readonly IdentityKey AliceIk = IdentityKey.FromSpan(Enumerable.Repeat((byte)0xAA, 32).ToArray());
    private static readonly IdentityKey BobIk = IdentityKey.FromSpan(Enumerable.Repeat((byte)0xBB, 32).ToArray());

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _repo = new SqliteRatchetSessionRepository(_testDb.ContextFactory);
        _engine = new SignalCryptoEngine(new CryptographyOptions());
    }

    [TearDown]
    public void TearDown() => _testDb.Dispose();

    private static SharedSecret Ms(byte fill) => SharedSecret.FromSpan(Enumerable.Repeat(fill, 32).ToArray());
    private static DhPublicKey Pub(byte fill) => DhPublicKey.FromSpan(Enumerable.Repeat(fill, 32).ToArray());

    private static X3dhInitiatorResult FakeX3dhResult(
        SharedSecret ms, EphemeralPrivateKey ephPriv, DhPublicKey ephPub, IdentityKey initiatorIk)
        => new(ms, ephPub, initiatorIk, null, new PqPreKeyId(1u),
            PqKemCiphertextBytes.FromSpan(new byte[1569]), ephPriv);

    // Mimics InboundIngressPipeline trial-decrypt on a freshly loaded record.
    private async Task<byte[]> TrialDecryptAsync(
        PublicIdentityId recipient, PublicIdentityId sender,
        RatchetHeader header, byte[] ciphertext)
    {
        var record = await _repo.GetRecordAsync(recipient, Dev1, sender, Dev1, Relay);
        record.Should().NotBeNull();
        foreach (var candidate in record!.GetSessionCandidates())
        {
            var clone = candidate.Session.Clone();
            var mkResult = clone.ConsumeReceivingKey(header.EphemeralPublicKey, header.Counter, _engine);
            if (mkResult.IsFailure && mkResult.Error.Code == "RECEIVER_CHAIN_NOT_FOUND")
            {
                var dh = clone.StepDhRatchet(header.EphemeralPublicKey, _engine);
                if (dh.IsSuccess)
                {
                    mkResult = clone.ConsumeReceivingKey(header.EphemeralPublicKey, header.Counter, _engine);
                }
            }
            if (mkResult.IsFailure)
            {
                clone.Dispose();
                if (mkResult.Error.Code == "DUPLICATE_MESSAGE") return [];
                continue;
            }

            byte[] plaintext;
            try
            {
                using var expanded = mkResult.Value.Expand(header.Counter);
                plaintext = _engine.DecryptAesGcm(
                    expanded.CipherKey, expanded.Nonce, ciphertext,
                    DirectRatchetSession.BuildCanonicalAssociatedData(
                        clone.RemoteIdentityKey, clone.LocalIdentityKey, header));
                mkResult.Value.Dispose();
            }
            catch (Exception)
            {
                mkResult.Value.Dispose();
                clone.Dispose();
                continue;
            }

            if (candidate.IsActive)
            {
                record.ReplaceActiveSession(clone);
                record.OnReceiveActive();
            }
            else
            {
                record.ReplaceArchivedSession(candidate.ArchivedIndex, clone);
                record.OnReceiveInactive(clone);
            }

            await _repo.SaveRecordAsync(record, Relay);
            return plaintext;
        }

        throw new InvalidOperationException(
            $"DECRYPTION_FAILED on all candidates: recipient={recipient} sender={sender} pub={Convert.ToHexString(header.EphemeralPublicKey.Span)[..8]} ctr={header.Counter} candidates={record.GetSessionCandidates().Count}");
    }

    // Mimics PairwiseDeviceEncryptor send on a freshly loaded record.
    private async Task<(RatchetHeader Header, byte[] Ciphertext)> SendAsync(
        PublicIdentityId sender, PublicIdentityId recipient, byte[] payload)
    {
        var record = await _repo.GetRecordAsync(sender, Dev1, recipient, Dev1, Relay);
        record.Should().NotBeNull();
        var session = record!.ActiveSession!;
        var step = session.StepSendingChain(_engine);
        step.IsSuccess.Should().BeTrue(step.IsFailure ? step.Error.Description : null);
        var (counter, mk, eph) = step.Value;
        var header = new RatchetHeader(eph ?? session.LocalEphemeralPublicKey!, counter, session.PreviousSendingChainLength);
        byte[] ct;
        using (mk)
        using (var expanded = mk.Expand(counter))
        {
            ct = _engine.EncryptAesGcm(
                expanded.CipherKey, expanded.Nonce, payload,
                DirectRatchetSession.BuildCanonicalAssociatedData(
                    session.LocalIdentityKey, session.RemoteIdentityKey, header));
        }
        record.OnSend();
        await _repo.SaveRecordAsync(record, Relay);
        return (header, ct);
    }

    [Test]
    public async Task ResponderFlow_BobInitiates_AliceReplies_BobAccepts()
    {
        // Pairing: Bob initiates X3DH to Alice.
        var (bobEph0Priv, bobEph0Pub) = _engine.GenerateEphemeralKeyPair();
        var bobInitiator = DirectRatchetSession.CreateFromX3dhInitiator(
            Bob, Dev1, Alice, Dev1,
            FakeX3dhResult(Ms(0x42), bobEph0Priv, bobEph0Pub, BobIk),
            Pub(0x51), AliceIk, _engine).Value!;
        // 0-RTT payload consumes counter 0 on the initiator send chain (HandshakeInitiator).
        bobInitiator.StepSendingChain(_engine).Value.Key.Dispose();
        var bobRecord = new DirectRatchetSessionRecord(Bob, Dev1, Alice, Dev1, Relay);
        bobRecord.InstallLocalInitiation(bobInitiator);
        await _repo.SaveRecordAsync(bobRecord, Relay);

        // Alice: responder session; decrypt 0-RTT payload (counter 0 on bob_eph0 chain).
        var aliceResponder = DirectRatchetSession.CreateFromX3dhResponder(
            Alice, Dev1, Bob, Dev1, AliceIk, BobIk, Ms(0x42), bobEph0Pub, _engine).Value!;
        var consume0 = aliceResponder.ConsumeReceivingKey(bobEph0Pub, 0, _engine);
        consume0.IsSuccess.Should().BeTrue();

        var aliceRecord = new DirectRatchetSessionRecord(Alice, Dev1, Bob, Dev1, Relay);
        var placement = aliceRecord.DecidePeerInitiationPlacement(bobEph0Pub, BobIk);
        aliceRecord.CommitPeerInitiation(aliceResponder, placement);
        await _repo.SaveRecordAsync(aliceRecord, Relay);

        // Alice sends first reply (DH-send -> new pub a1).
        var aliceMsg = await SendAsync(Alice, Bob, [0x01]);
        // Bob decrypts it (trial-decrypt + ratchet on fresh load).
        var pt1 = await TrialDecryptAsync(Bob, Alice, aliceMsg.Header, aliceMsg.Ciphertext);
        pt1.Should().Equal([0x01]);

        // Bob sends acceptance.
        var bobMsg = await SendAsync(Bob, Alice, [0x02]);
        var pt2 = await TrialDecryptAsync(Alice, Bob, bobMsg.Header, bobMsg.Ciphertext);
        pt2.Should().Equal([0x02]);
    }

    [Test]
    public async Task SimultaneousInitiation_GroupHandshakeAfterPairing()
    {
        // Pairing: Bob initiates to Alice.
        var (bobEph0Priv, bobEph0Pub) = _engine.GenerateEphemeralKeyPair();
        var bobInitiator = DirectRatchetSession.CreateFromX3dhInitiator(
            Bob, Dev1, Alice, Dev1,
            FakeX3dhResult(Ms(0x42), bobEph0Priv, bobEph0Pub, BobIk),
            Pub(0x51), AliceIk, _engine).Value!;
        // 0-RTT payload consumes counter 0 on the initiator send chain (HandshakeInitiator).
        bobInitiator.StepSendingChain(_engine).Value.Key.Dispose();
        var bobRecord = new DirectRatchetSessionRecord(Bob, Dev1, Alice, Dev1, Relay);
        bobRecord.InstallLocalInitiation(bobInitiator);
        await _repo.SaveRecordAsync(bobRecord, Relay);

        var aliceResponder = DirectRatchetSession.CreateFromX3dhResponder(
            Alice, Dev1, Bob, Dev1, AliceIk, BobIk, Ms(0x42), bobEph0Pub, _engine).Value!;
        aliceResponder.ConsumeReceivingKey(bobEph0Pub, 0, _engine).IsSuccess.Should().BeTrue();
        var aliceRecord = new DirectRatchetSessionRecord(Alice, Dev1, Bob, Dev1, Relay);
        aliceRecord.CommitPeerInitiation(
            aliceResponder, aliceRecord.DecidePeerInitiationPlacement(bobEph0Pub, BobIk));
        await _repo.SaveRecordAsync(aliceRecord, Relay);

        // Group handshake: Alice RE-INITIATES to Bob (group-channel scoped).
        var (aliceEphGPriv, aliceEphGPub) = _engine.GenerateEphemeralKeyPair();
        var aliceGroupInitiator = DirectRatchetSession.CreateFromX3dhInitiator(
            Alice, Dev1, Bob, Dev1,
            FakeX3dhResult(Ms(0x77), aliceEphGPriv, aliceEphGPub, AliceIk),
            Pub(0x52), BobIk, _engine).Value!;
        aliceGroupInitiator.StepSendingChain(_engine).Value.Key.Dispose();
        var reloadedAlice = await _repo.GetRecordAsync(Alice, Dev1, Bob, Dev1, Relay);
        reloadedAlice!.InstallLocalInitiation(aliceGroupInitiator);
        await _repo.SaveRecordAsync(reloadedAlice, Relay);

        // Bob responds to the group handshake -> new responder session -> placement.
        var bobResponder2 = DirectRatchetSession.CreateFromX3dhResponder(
            Bob, Dev1, Alice, Dev1, BobIk, AliceIk, Ms(0x77), aliceEphGPub, _engine).Value!;
        bobResponder2.ConsumeReceivingKey(aliceEphGPub, 0, _engine).IsSuccess.Should().BeTrue();
        var reloadedBob = await _repo.GetRecordAsync(Bob, Dev1, Alice, Dev1, Relay);
        reloadedBob!.CommitPeerInitiation(
            bobResponder2, reloadedBob.DecidePeerInitiationPlacement(aliceEphGPub, AliceIk));
        await _repo.SaveRecordAsync(reloadedBob, Relay);

        // Bob's acceptance on the (now active) group responder session -> Alice must decrypt.
        var bobMsg = await SendAsync(Bob, Alice, [0x09]);
        var pt = await TrialDecryptAsync(Alice, Bob, bobMsg.Header, bobMsg.Ciphertext);
        pt.Should().Equal([0x09]);
    }
}
