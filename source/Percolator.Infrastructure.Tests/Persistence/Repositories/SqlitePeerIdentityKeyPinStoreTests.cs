namespace Percolator.Infrastructure.Tests.Persistence.Repositories;

using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Application.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;

[TestFixture]
public sealed class SqlitePeerIdentityKeyPinStoreTests
{
    private SqliteTestDb _testDb = null!;
    private SqlitePeerIdentityKeyPinStore _store = null!;
    private PublicIdentityId _ownerId;
    private PublicIdentityId _peerId;

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _store = new SqlitePeerIdentityKeyPinStore(_testDb.ContextFactory);
        _ownerId = PublicIdentityId.New();
        _peerId = PublicIdentityId.New();
    }

    [TearDown]
    public void TearDown() => _testDb.Dispose();

    private static IdentityKey Key(byte seed) =>
        IdentityKey.FromSpan(Enumerable.Range(0, 32).Select(i => (byte)(seed + i)).ToArray());

    [Test]
    public async Task VerifyOrPin_FirstUse_PinsDefaultNoApproval()
    {
        var outcome = await _store.VerifyOrPinAsync(
            _ownerId, _peerId, Key(1), DateTimeOffset.UtcNow, IdentityTrustDirection.Receiving);

        outcome.Should().Be(IdentityPinOutcome.PinnedFirstUse);
        var record = await _store.GetPinRecordAsync(_ownerId, _peerId);
        record.Should().NotBeNull();
        record!.VerificationStatus.Should().Be(IdentityVerificationStatus.Default);
        record.NeedsApproval.Should().BeFalse();
        record.VerifiedAtUtc.Should().BeNull();
    }

    [Test]
    public async Task VerifyOrPin_Receiving_MatchingKey_ReturnsMatched()
    {
        var key = Key(2);
        await _store.VerifyOrPinAsync(_ownerId, _peerId, key, DateTimeOffset.UtcNow, IdentityTrustDirection.Receiving);

        var outcome = await _store.VerifyOrPinAsync(
            _ownerId, _peerId, key, DateTimeOffset.UtcNow, IdentityTrustDirection.Receiving);

        outcome.Should().Be(IdentityPinOutcome.MatchedExisting);
    }

    [Test]
    public async Task VerifyOrPin_Receiving_DifferentKey_RotatesAndNeedsApproval()
    {
        var pinned = Key(3);
        var rotated = Key(4);
        await _store.VerifyOrPinAsync(_ownerId, _peerId, pinned, DateTimeOffset.UtcNow, IdentityTrustDirection.Receiving);

        var outcome = await _store.VerifyOrPinAsync(
            _ownerId, _peerId, rotated, DateTimeOffset.UtcNow, IdentityTrustDirection.Receiving);

        outcome.Should().Be(IdentityPinOutcome.KeyRotatedNeedsApproval);
        var record = await _store.GetPinRecordAsync(_ownerId, _peerId);
        record!.IdentityPublicKey.Span.ToArray().Should().Equal(rotated.Span.ToArray());
        record.VerificationStatus.Should().Be(IdentityVerificationStatus.Unverified);
        record.NeedsApproval.Should().BeTrue();
        record.VerifiedAtUtc.Should().BeNull();
    }

    [Test]
    public async Task VerifyOrPin_Sending_MatchingCleanKey_ReturnsMatched()
    {
        var key = Key(5);
        await _store.VerifyOrPinAsync(_ownerId, _peerId, key, DateTimeOffset.UtcNow, IdentityTrustDirection.Sending);

        var outcome = await _store.VerifyOrPinAsync(
            _ownerId, _peerId, key, DateTimeOffset.UtcNow, IdentityTrustDirection.Sending);

        outcome.Should().Be(IdentityPinOutcome.MatchedExisting);
    }

    [Test]
    public async Task VerifyOrPin_Sending_DifferentKey_ReturnsMismatch()
    {
        await _store.VerifyOrPinAsync(_ownerId, _peerId, Key(6), DateTimeOffset.UtcNow, IdentityTrustDirection.Sending);

        var outcome = await _store.VerifyOrPinAsync(
            _ownerId, _peerId, Key(7), DateTimeOffset.UtcNow, IdentityTrustDirection.Sending);

        outcome.Should().Be(IdentityPinOutcome.KeyMismatch);
        // The stored pin must not rotate on a sending-direction observation.
        var stored = await _store.GetPinnedKeyAsync(_ownerId, _peerId);
        stored!.Span.ToArray().Should().Equal(Key(6).Span.ToArray());
    }

    [Test]
    public async Task VerifyOrPin_Sending_MatchingKey_ButNeedsApproval_HaltsOutbound()
    {
        var key = Key(8);
        await _store.VerifyOrPinAsync(_ownerId, _peerId, key, DateTimeOffset.UtcNow, IdentityTrustDirection.Receiving);
        // Rotate then rotate back so the stored key matches but approval is pending.
        await _store.VerifyOrPinAsync(_ownerId, _peerId, Key(9), DateTimeOffset.UtcNow, IdentityTrustDirection.Receiving);
        await _store.VerifyOrPinAsync(_ownerId, _peerId, key, DateTimeOffset.UtcNow, IdentityTrustDirection.Receiving);

        var outcome = await _store.VerifyOrPinAsync(
            _ownerId, _peerId, key, DateTimeOffset.UtcNow, IdentityTrustDirection.Sending);

        outcome.Should().Be(IdentityPinOutcome.KeyMismatch,
            "SYS-KEY-CHANGE-TRUST-HALT: matching bytes do not clear a pending approval");
    }

    [Test]
    public async Task AcknowledgeKeyChange_MatchingKey_ClearsApprovalAndRestoresDefault()
    {
        await _store.VerifyOrPinAsync(_ownerId, _peerId, Key(10), DateTimeOffset.UtcNow, IdentityTrustDirection.Receiving);
        await _store.VerifyOrPinAsync(_ownerId, _peerId, Key(11), DateTimeOffset.UtcNow, IdentityTrustDirection.Receiving);

        var result = await _store.AcknowledgeKeyChangeAsync(
            _ownerId, _peerId, Key(11), DateTimeOffset.UtcNow);

        result.IsSuccess.Should().BeTrue();
        var record = await _store.GetPinRecordAsync(_ownerId, _peerId);
        record!.VerificationStatus.Should().Be(IdentityVerificationStatus.Default);
        record.NeedsApproval.Should().BeFalse();

        var sending = await _store.VerifyOrPinAsync(
            _ownerId, _peerId, Key(11), DateTimeOffset.UtcNow, IdentityTrustDirection.Sending);
        sending.Should().Be(IdentityPinOutcome.MatchedExisting, "acknowledgement must unblock outbound sends");
    }

    [Test]
    public async Task AcknowledgeKeyChange_WrongKey_FailsKeyMismatch()
    {
        await _store.VerifyOrPinAsync(_ownerId, _peerId, Key(12), DateTimeOffset.UtcNow, IdentityTrustDirection.Receiving);
        await _store.VerifyOrPinAsync(_ownerId, _peerId, Key(13), DateTimeOffset.UtcNow, IdentityTrustDirection.Receiving);

        var result = await _store.AcknowledgeKeyChangeAsync(
            _ownerId, _peerId, Key(12), DateTimeOffset.UtcNow);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("KEY_MISMATCH");
        var record = await _store.GetPinRecordAsync(_ownerId, _peerId);
        record!.NeedsApproval.Should().BeTrue("a failed acknowledgement must not clear the pending state");
    }

    [Test]
    public async Task SetVerificationStatus_Verified_ClearsApprovalAndStampsVerifiedAt()
    {
        var key = Key(14);
        await _store.VerifyOrPinAsync(_ownerId, _peerId, key, DateTimeOffset.UtcNow, IdentityTrustDirection.Receiving);
        await _store.VerifyOrPinAsync(_ownerId, _peerId, Key(15), DateTimeOffset.UtcNow, IdentityTrustDirection.Receiving);
        var verifiedAt = DateTimeOffset.UtcNow;

        var result = await _store.SetVerificationStatusAsync(
            _ownerId, _peerId, Key(15), IdentityVerificationStatus.Verified, verifiedAt);

        result.IsSuccess.Should().BeTrue();
        var record = await _store.GetPinRecordAsync(_ownerId, _peerId);
        record!.VerificationStatus.Should().Be(IdentityVerificationStatus.Verified);
        record.NeedsApproval.Should().BeFalse();
        record.VerifiedAtUtc.Should().Be(verifiedAt);
    }

    [Test]
    public async Task SetVerificationStatus_NoPinOrWrongKey_FailsKeyMismatch()
    {
        var missingPin = await _store.SetVerificationStatusAsync(
            _ownerId, _peerId, Key(16), IdentityVerificationStatus.Verified, DateTimeOffset.UtcNow);
        missingPin.IsFailure.Should().BeTrue();
        missingPin.Error.Code.Should().Be("KEY_MISMATCH");

        await _store.VerifyOrPinAsync(_ownerId, _peerId, Key(17), DateTimeOffset.UtcNow, IdentityTrustDirection.Receiving);
        var wrongKey = await _store.SetVerificationStatusAsync(
            _ownerId, _peerId, Key(18), IdentityVerificationStatus.Verified, DateTimeOffset.UtcNow);
        wrongKey.IsFailure.Should().BeTrue();
        wrongKey.Error.Code.Should().Be("KEY_MISMATCH");
    }

    [Test]
    public async Task GetPinRecord_NoPin_ReturnsNull()
    {
        var record = await _store.GetPinRecordAsync(_ownerId, _peerId);

        record.Should().BeNull();
    }
}
