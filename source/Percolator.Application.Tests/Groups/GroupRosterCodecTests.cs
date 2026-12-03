using FluentAssertions;
using NUnit.Framework;
using Percolator.Application.Groups;
using Percolator.Application.Tests.TestDoubles;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.Groups;

[TestFixture]
public sealed class GroupRosterCodecTests
{
    private readonly ChannelId _channelId = ChannelId.New();
    private readonly PublicIdentityId _adminId = PublicIdentityId.New();
    private readonly PublicIdentityId _memberId = PublicIdentityId.New();
    private ApplicationTestCryptoEngine _cryptoEngine = null!;
    private TestDateTimeProvider _timeProvider = null!;
    private BlobKey _blobKey = null!;

    [SetUp]
    public void SetUp()
    {
        _cryptoEngine = new ApplicationTestCryptoEngine();
        _timeProvider = new TestDateTimeProvider();
        var keyBytes = new byte[32];
        keyBytes[0] = 0x42;
        _blobKey = BlobKey.FromSpan(keyBytes);
    }

    [TearDown]
    public void TearDown()
    {
        _blobKey.Dispose();
    }

    private GroupChannel BuildGroup()
    {
        var genesisResult = GroupChannel.CreateGenesis(
            _channelId,
            _adminId,
            "Test Group",
            _timeProvider,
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

        var blob1 = GroupRosterCodec.EncryptRoster(group, _blobKey, EpochNumber.Genesis, _cryptoEngine);
        var blob2 = GroupRosterCodec.EncryptRoster(group, _blobKey, EpochNumber.Genesis, _cryptoEngine);

        blob1.ToArray().Should().NotEqual(blob2.ToArray(),
            "a reused deterministic nonce would expose plaintext XOR and the GHASH key to the relay");
    }

    [Test]
    public void EncryptThenDecrypt_RoundTrips_TitleAndEntries()
    {
        var group = BuildGroup();
        var targetEpoch = new EpochNumber(3);

        var blob = GroupRosterCodec.EncryptRoster(group, _blobKey, targetEpoch, _cryptoEngine);
        var result = GroupRosterCodec.DecryptRoster(blob, _blobKey, _channelId, targetEpoch, _cryptoEngine);

        result.IsSuccess.Should().BeTrue();
        result.Value.Title.Should().Be("Test Group");
        result.Value.Entries.Should().HaveCount(2);
        result.Value.Entries.Select(e => e.MemberId).Should().BeEquivalentTo(new[] { _adminId, _memberId });
        result.Value.Entries.Single(e => e.MemberId == _memberId).MembershipStatus.Should().Be("Invited");
    }

    [Test]
    public void EncryptThenDecrypt_DistinctBlobsFromSameEpoch_BothDecrypt()
    {
        // Both halves of a concurrent-mutation race must remain individually valid ciphertexts.
        var group = BuildGroup();
        var targetEpoch = new EpochNumber(5);

        var blob1 = GroupRosterCodec.EncryptRoster(group, _blobKey, targetEpoch, _cryptoEngine);
        var blob2 = GroupRosterCodec.EncryptRoster(group, _blobKey, targetEpoch, _cryptoEngine);

        GroupRosterCodec.DecryptRoster(blob1, _blobKey, _channelId, targetEpoch, _cryptoEngine)
            .IsSuccess.Should().BeTrue();
        GroupRosterCodec.DecryptRoster(blob2, _blobKey, _channelId, targetEpoch, _cryptoEngine)
            .IsSuccess.Should().BeTrue();
    }

    [Test]
    public void DecryptRoster_TooShortBlob_ReturnsFailure()
    {
        // Shorter than nonce (12) + tag (16): cannot contain a valid ciphertext at all.
        var truncated = EncryptedEntriesBlob.FromSpan(new byte[20]);

        var result = GroupRosterCodec.DecryptRoster(
            truncated, _blobKey, _channelId, EpochNumber.Genesis, _cryptoEngine);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ROSTER_DECODE_FAILED");
    }
}
