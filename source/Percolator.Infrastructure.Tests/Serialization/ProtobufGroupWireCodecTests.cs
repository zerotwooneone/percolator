using FluentAssertions;
using NUnit.Framework;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Serialization;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Infrastructure.Tests.Serialization;

[TestFixture]
public sealed class ProtobufGroupWireCodecTests
{
    private readonly ChannelId _channelId = ChannelId.New();
    private readonly PublicIdentityId _adminId = PublicIdentityId.New();
    private readonly PublicIdentityId _memberId = PublicIdentityId.New();
    private ProtobufGroupWireCodec _sut = null!;
    private BlobKey _blobKey = null!;

    [SetUp]
    public void SetUp()
    {
        _sut = new ProtobufGroupWireCodec(new SignalCryptoEngine(new CryptographyOptions()));
        var keyBytes = new byte[32];
        keyBytes[0] = 0x42;
        _blobKey = BlobKey.FromSpan(keyBytes);
    }

    [TearDown]
    public void TearDown()
    {
        _blobKey.Dispose();
    }

    private sealed class FixedTimeProvider : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    private GroupChannel BuildGroup()
    {
        var genesisResult = GroupChannel.CreateGenesis(
            _channelId,
            _adminId,
            "Test Group",
            new FixedTimeProvider(),
            RelayEndpoint.Parse("percolator://relay.example.com"),
            initialInvitees: new[] { _memberId });
        genesisResult.IsSuccess.Should().BeTrue();
        return genesisResult.Value!;
    }

    [Test]
    public void EncryptRoster_SameRosterSameEpochTwice_ProducesDistinctBlobs()
    {
        // Regression for the AES-GCM nonce-reuse vulnerability: two members racing mutations
        // against the same base epoch must never emit ciphertexts encrypted under the same
        // (key, nonce) pair. Random nonces make the blobs distinct even for identical input.
        var group = BuildGroup();

        var blob1 = _sut.EncryptRoster(group, _blobKey, EpochNumber.Genesis);
        var blob2 = _sut.EncryptRoster(group, _blobKey, EpochNumber.Genesis);

        blob1.ToArray().Should().NotEqual(blob2.ToArray(),
            "a reused deterministic nonce would expose plaintext XOR and the GHASH key to the relay");
    }

    [Test]
    public void EncryptThenDecrypt_RoundTrips_TitleAndEntries()
    {
        var group = BuildGroup();
        var targetEpoch = new EpochNumber(3);

        var blob = _sut.EncryptRoster(group, _blobKey, targetEpoch);
        var result = _sut.DecryptRoster(blob, _blobKey, _channelId, targetEpoch);

        result.IsSuccess.Should().BeTrue();
        result.Value.Title.Should().Be("Test Group");
        result.Value.Entries.Should().HaveCount(2);
        result.Value.Entries.Select(e => e.MemberId).Should().BeEquivalentTo(new[] { _adminId, _memberId });
        result.Value.Entries.Single(e => e.MemberId == _memberId).MembershipStatus.Should().Be(RosterMembershipStatus.Invited);
        result.Value.Entries.Single(e => e.MemberId == _memberId).InvitedBy.Should().Be(_adminId);
    }

    [Test]
    public void EncryptThenDecrypt_DistinctBlobsFromSameEpoch_BothDecrypt()
    {
        // Both halves of a concurrent-mutation race must remain individually valid ciphertexts.
        var group = BuildGroup();
        var targetEpoch = new EpochNumber(5);

        var blob1 = _sut.EncryptRoster(group, _blobKey, targetEpoch);
        var blob2 = _sut.EncryptRoster(group, _blobKey, targetEpoch);

        _sut.DecryptRoster(blob1, _blobKey, _channelId, targetEpoch)
            .IsSuccess.Should().BeTrue();
        _sut.DecryptRoster(blob2, _blobKey, _channelId, targetEpoch)
            .IsSuccess.Should().BeTrue();
    }

    [Test]
    public void DecryptRoster_TooShortBlob_ReturnsFailure()
    {
        // Shorter than nonce (12) + tag (16): cannot contain a valid ciphertext at all.
        var truncated = EncryptedEntriesBlob.FromSpan(new byte[20]);

        var result = _sut.DecryptRoster(truncated, _blobKey, _channelId, EpochNumber.Genesis);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ROSTER_DECODE_FAILED");
    }

    [Test]
    public void DecryptRoster_BlobEncryptedForOlderEpoch_FailsAuthentication()
    {
        // Regression for the relay rollback/replay vulnerability: a malicious relay replaying
        // a stale roster blob (e.g. from epoch 2, before a member was evicted) while reporting
        // a newer revision (epoch 5) must fail AES-GCM authentication because the epoch is
        // bound into the associated data.
        var group = BuildGroup();
        var staleEpoch = new EpochNumber(2);
        var reportedEpoch = new EpochNumber(5);

        var staleBlob = _sut.EncryptRoster(group, _blobKey, staleEpoch);

        var result = _sut.DecryptRoster(staleBlob, _blobKey, _channelId, reportedEpoch);

        result.IsFailure.Should().BeTrue(
            "the epoch is bound into the AAD, so a blob encrypted for epoch 2 must not authenticate as epoch 5");
        result.Error.Code.Should().Be("ROSTER_DECODE_FAILED");
    }

    [Test]
    public void DecryptRoster_BlobEncryptedForNewerEpoch_FailsAuthentication()
    {
        // Symmetric case: a blob from a newer epoch must not authenticate under an older revision.
        var group = BuildGroup();
        var newerEpoch = new EpochNumber(5);
        var reportedEpoch = new EpochNumber(2);

        var blob = _sut.EncryptRoster(group, _blobKey, newerEpoch);

        var result = _sut.DecryptRoster(blob, _blobKey, _channelId, reportedEpoch);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ROSTER_DECODE_FAILED");
    }

    [Test]
    public void DecryptRoster_BlobEncryptedForDifferentChannel_FailsAuthentication()
    {
        var group = BuildGroup();
        var epoch = new EpochNumber(1);

        var blob = _sut.EncryptRoster(group, _blobKey, epoch);

        var result = _sut.DecryptRoster(blob, _blobKey, ChannelId.New(), epoch);

        result.IsFailure.Should().BeTrue(
            "the channel id is bound into the AAD, so cross-channel blob replay must not authenticate");
        result.Error.Code.Should().Be("ROSTER_DECODE_FAILED");
    }

    [Test]
    public void ChangeActions_RoundTrips_MutationKindAndBaseRevision()
    {
        var actions = _sut.SerializeChangeActions(GroupLedgerMutationKind.DeleteMember, new EpochNumber(7));

        var result = _sut.DeserializeChangeActions(actions);

        result.IsSuccess.Should().BeTrue();
        result.Value!.MutationKind.Should().Be(GroupLedgerMutationKind.DeleteMember);
        result.Value.BaseRevision.Should().Be(new EpochNumber(7));
    }
}
