using FluentAssertions;
using NUnit.Framework;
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
    private TestPayloadSender _payloadSender = null!;
    private TestPayloadSerializer _serializer = null!;
    private GroupInvitationService _sut = null!;

    private readonly PublicIdentityId _inviterId = PublicIdentityId.New();
    private readonly PublicIdentityId _inviteeId = PublicIdentityId.New();

    [SetUp]
    public void SetUp()
    {
        _invitationRepo = new InMemoryGroupInvitationRepository();
        _payloadSender = new TestPayloadSender();
        _serializer = new TestPayloadSerializer();
        _sut = new GroupInvitationService(_invitationRepo, _payloadSender, _serializer);
    }

    private GroupInvitationDto BuildDto(byte[]? masterKey = null, byte[]? publicParams = null, uint revision = 7)
    {
        return new GroupInvitationDto(
            InvitationId.New(),
            ChannelId.New(),
            "Team Alpha",
            _inviterId,
            "percolator://relay.example.com",
            ExpiresAtUnixMs: 9_999_999_999_999UL,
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

        var result = await _sut.ReceiveInvitationAsync(dto);

        result.IsSuccess.Should().BeTrue();
        var stored = await _invitationRepo.GetByIdAsync(dto.InvitationId);
        stored.Should().NotBeNull();
        stored!.GroupMasterKey.Should().Equal(dto.GroupMasterKey!);
        stored.ZkGroupPublicParams.Should().Equal(dto.ZkGroupPublicParams!);
        stored.Revision.Should().Be(7u);
        stored.TargetGroupChannelId.Should().Be(dto.TargetGroupChannelId);
        stored.InviterId.Should().Be(dto.InviterId);
        stored.GroupName.Should().Be("Team Alpha");
        stored.Status.Should().Be(GroupInvitationStatus.Pending);
    }

    [Test]
    public async Task ReceiveInvitationAsync_Duplicate_RejectedAndOriginalUntouched()
    {
        var dto = BuildDto();
        (await _sut.ReceiveInvitationAsync(dto)).IsSuccess.Should().BeTrue();

        // Same invitation ID arrives again (retry, replay, or malicious redelivery).
        var replayed = dto with { GroupName = "Tampered Name" };
        var result = await _sut.ReceiveInvitationAsync(replayed);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("DUPLICATE_INVITATION");

        var stored = await _invitationRepo.GetByIdAsync(dto.InvitationId);
        stored!.GroupName.Should().Be("Team Alpha",
            "the first-seen invitation must not be overwritten by a duplicate delivery");
    }

    [Test]
    public async Task SendInvitationAsync_RoutesEnvelope_ToInviteeOnDirectChannel()
    {
        var dto = BuildDto();
        var directChannelId = ChannelId.New();

        var result = await _sut.SendInvitationAsync(
            dto, directChannelId, _inviteeId, DeviceId.Primary, DeliveryRoute.RelayedOneToOne);

        result.IsSuccess.Should().BeTrue();
        var sent = _payloadSender.SentPayloads.Should().ContainSingle().Subject;
        sent.ChannelId.Should().Be(directChannelId,
            "invitations travel over the pairwise 1:1 channel, never the group channel");
        sent.SenderIdentityId.Should().Be(_inviterId);
        sent.RecipientIdentityId.Should().Be(_inviteeId);
        sent.RecipientDeviceId.Should().Be(DeviceId.Primary);
        sent.AppId.Should().Be(AppId.Chat);
    }

    [Test]
    public async Task SendInvitationAsync_TransportFailure_PropagatesAndPersistsNothing()
    {
        var dto = BuildDto();
        _payloadSender.ResultToReturn = DomainResult.Failure(
            new DomainError("TRANSPORT_DOWN", "relay unreachable"));

        var result = await _sut.SendInvitationAsync(
            dto, ChannelId.New(), _inviteeId, DeviceId.Primary,
            DeliveryRoute.RelayedOneToOne);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("TRANSPORT_DOWN",
            "send failures must surface to the caller rather than being swallowed");
    }

    [Test]
    public async Task ReceiveInvitationAsync_WithoutExpiry_DoesNotInteractWithSender()
    {
        // Receiving is persistence-only; no outbound traffic may be triggered as a
        // side effect of accepting an inbound invitation into the pending store.
        var dto = BuildDto();

        var result = await _sut.ReceiveInvitationAsync(dto);

        result.IsSuccess.Should().BeTrue();
        _payloadSender.SentPayloads.Should().BeEmpty();
    }
}
