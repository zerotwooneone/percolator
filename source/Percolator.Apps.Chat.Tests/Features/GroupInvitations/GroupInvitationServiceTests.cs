using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Apps.Chat.Tests.TestDoubles;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Tests.Features.GroupInvitations;

[TestFixture]
public sealed class GroupInvitationServiceTests
{
    private InMemoryGroupInvitationRepository _invitationRepo = null!;
    private GroupInvitationService _sut = null!;

    private readonly PublicIdentityId _inviterId = PublicIdentityId.New();
    private readonly PublicIdentityId _inviteeId = PublicIdentityId.New();
    private readonly PublicIdentityId _recipientId = PublicIdentityId.New();
    private static readonly IdentityKey TestRelaySigningKey =
        IdentityKey.FromBytes(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    [SetUp]
    public void SetUp()
    {
        _invitationRepo = new InMemoryGroupInvitationRepository();
        _sut = new GroupInvitationService(_invitationRepo);
    }

    private GroupInvitationDto BuildDto(byte[]? masterKey = null, byte[]? publicParams = null, uint revision = 7)
    {
        return new GroupInvitationDto(
            InvitationId.New(),
            ChannelId.New(),
            "Team Alpha",
            "percolator://relay.example.com",
            ExpiresAtUnixMs: 9_999_999_999_999UL,
            RelaySigningPublicKey: TestRelaySigningKey,
            Members: new[] { _inviterId, _inviteeId },
            GroupMasterKey: masterKey ?? Enumerable.Range(1, 32).Select(i => (byte)i).ToArray(),
            ZkGroupPublicParams: publicParams ?? Enumerable.Range(41, 64).Select(i => (byte)i).ToArray(),
            Revision: revision);
    }

    [Test]
    public async Task ReceiveInvitationAsync_FirstTime_PersistsInvitationWithKeyMaterial()
    {
        // The invitation key material is what lets the invitee decrypt relay group state and
        // self-promote without contacting the inviter (session-flow §7.2). Losing any of
        // master key / public params / revision in the DTO -> domain mapping silently
        // breaks acceptance downstream, so the round-trip is pinned here.
        var dto = BuildDto(revision: 7);

        var result = await _sut.ReceiveInvitationAsync(_recipientId, dto, _inviterId);

        result.IsSuccess.Should().BeTrue();
        var stored = await _invitationRepo.GetByIdAsync(_recipientId, dto.InvitationId);
        stored.Should().NotBeNull();
        stored!.GroupMasterKey.Should().Equal(dto.GroupMasterKey!);
        stored.ZkGroupPublicParams.Should().Equal(dto.ZkGroupPublicParams!);
        stored.Revision.Should().Be(7u);
        stored.TargetGroupChannelId.Should().Be(dto.TargetGroupChannelId);
        stored.InviterId.Should().Be(_inviterId);
        stored.GroupName.Should().Be("Team Alpha");
        stored.Status.Should().Be(GroupInvitationStatus.Pending);
    }

    [Test]
    public async Task ReceiveInvitationAsync_Duplicate_RejectedAndOriginalUntouched()
    {
        var dto = BuildDto();
        (await _sut.ReceiveInvitationAsync(_recipientId, dto, _inviterId)).IsSuccess.Should().BeTrue();

        // Same invitation ID arrives again (retry, replay, or malicious redelivery).
        var replayed = dto with { GroupName = "Tampered Name" };
        var result = await _sut.ReceiveInvitationAsync(_recipientId, replayed, _inviterId);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("DUPLICATE_INVITATION");

        var stored = await _invitationRepo.GetByIdAsync(_recipientId, dto.InvitationId);
        stored!.GroupName.Should().Be("Team Alpha",
            "the first-seen invitation must not be overwritten by a duplicate delivery");
    }

}
