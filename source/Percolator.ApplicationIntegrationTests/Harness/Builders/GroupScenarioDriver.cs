namespace Percolator.ApplicationIntegrationTests.Harness.Builders;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

public sealed class GroupScenarioDriver
{
    private readonly List<TestPersonaNode> _activeMembers;

    public ChannelId ChannelId { get; }
    public TestRelayServer Relay { get; }
    public IReadOnlyList<TestPersonaNode> ActiveMembers => _activeMembers;

    private GroupScenarioDriver(ChannelId channelId, TestRelayServer relay, IEnumerable<TestPersonaNode> activeMembers)
    {
        ChannelId = channelId;
        Relay = relay;
        _activeMembers = activeMembers.ToList();
    }

    public static async Task<GroupScenarioDriver> CreateAsync(
        TestPersonaNode creator,
        TestRelayServer relay,
        string groupName,
        IReadOnlyList<TestPersonaNode> initialInvitees,
        bool autoAcceptInitialInvitees = true)
    {
        var channelId = await creator.CreateGroupAsync(relay, groupName, initialInvitees).ConfigureAwait(false);
        var active = new List<TestPersonaNode> { creator };

        if (autoAcceptInitialInvitees)
        {
            foreach (var invitee in initialInvitees)
            {
                await invitee.AcceptGroupInvitationAsync(channelId, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                active.Add(invitee);

                var expectedIds = active.Select(m => m.IdentityId).ToArray();
                foreach (var member in active)
                {
                    await member.WaitForGroupMembershipAsync(channelId, expectedIds, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                }
            }
        }

        return new GroupScenarioDriver(channelId, relay, active);
    }

    public async Task<EpochNumber> PromoteToAdminAndConvergeAsync(
        TestPersonaNode actorAdmin,
        TestPersonaNode targetMember,
        TimeSpan? timeout = null)
    {
        var wait = timeout ?? TimeSpan.FromSeconds(15);
        EpochNumber beforeEpoch = await GetCurrentEpochAsync(actorAdmin).ConfigureAwait(false);

        using (var scope = actorAdmin.Services.CreateScope())
        {
            var lifecycle = scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>();
            var res = await lifecycle.ChangeMemberRoleAsync(new ChangeGroupMemberRoleCommand(
                ChannelId,
                actorAdmin.IdentityId,
                targetMember.IdentityId,
                ChannelRole.Admin)).ConfigureAwait(false);
            res.IsSuccess.Should().BeTrue(res.IsFailure ? res.Error!.Description : null);
        }

        var minEpoch = new EpochNumber(beforeEpoch.Value + 1);
        var expectedIds = _activeMembers.Select(m => m.IdentityId).ToArray();
        EpochNumber convergedEpoch = minEpoch;
        foreach (var member in _activeMembers)
        {
            convergedEpoch = await member.WaitForGroupMembershipAsync(ChannelId, expectedIds, wait, minEpoch).ConfigureAwait(false);
            using var scope = member.Services.CreateScope();
            var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
            var group = await channelRepo.GetGroupByIdAsync(ChannelId).ConfigureAwait(false);
            group!.ActiveMembers.Single(m => m.Id == targetMember.IdentityId).Role
                .Should().Be(ChannelRole.Admin, $"{member.DisplayName} should observe {targetMember.DisplayName} as Admin");
        }

        return convergedEpoch;
    }

    public async Task<EpochNumber> InviteAndAcceptAsync(
        TestPersonaNode actorAdmin,
        TestPersonaNode invitee,
        ChannelRole role = ChannelRole.Member,
        TimeSpan? timeout = null)
    {
        var wait = timeout ?? TimeSpan.FromSeconds(15);
        using (var scope = actorAdmin.Services.CreateScope())
        {
            var lifecycle = scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>();
            var res = await lifecycle.InviteGroupMemberAsync(new InviteGroupMemberCommand(
                ChannelId,
                actorAdmin.IdentityId,
                invitee.IdentityId,
                role)).ConfigureAwait(false);
            res.IsSuccess.Should().BeTrue(res.IsFailure ? res.Error!.Description : null);
        }

        await invitee.AcceptGroupInvitationAsync(ChannelId, wait).ConfigureAwait(false);
        if (_activeMembers.All(m => m.IdentityId != invitee.IdentityId))
        {
            _activeMembers.Add(invitee);
        }

        var expectedIds = _activeMembers.Select(m => m.IdentityId).ToArray();
        EpochNumber convergedEpoch = EpochNumber.Genesis;
        foreach (var member in _activeMembers)
        {
            convergedEpoch = await member.WaitForGroupMembershipAsync(ChannelId, expectedIds, wait).ConfigureAwait(false);
        }

        return convergedEpoch;
    }

    public async Task<EpochNumber> EvictAndConvergeAsync(
        TestPersonaNode actorAdmin,
        TestPersonaNode evictedMember,
        TimeSpan? timeout = null)
    {
        var wait = timeout ?? TimeSpan.FromSeconds(15);
        await actorAdmin.EvictGroupMemberAsync(ChannelId, evictedMember).ConfigureAwait(false);
        _activeMembers.RemoveAll(m => m.IdentityId == evictedMember.IdentityId);

        var expectedIds = _activeMembers.Select(m => m.IdentityId).ToArray();
        EpochNumber convergedEpoch = EpochNumber.Genesis;
        foreach (var member in _activeMembers)
        {
            convergedEpoch = await member.WaitForGroupMembershipAsync(ChannelId, expectedIds, wait).ConfigureAwait(false);
        }

        return convergedEpoch;
    }

    public async Task<PayloadId> BroadcastAndVerifyAsync(TestPersonaNode sender, string text, TimeSpan? timeout = null)
    {
        var wait = timeout ?? TimeSpan.FromSeconds(15);
        var payloadId = await sender.SendChatAsync(ChannelId, text).ConfigureAwait(false);
        foreach (var member in _activeMembers)
        {
            if (member.IdentityId == sender.IdentityId) continue;
            var received = await member.WaitForMessageAsync(ChannelId, text, wait).ConfigureAwait(false);
            received.AuthorId.Should().Be(sender.IdentityId);
        }

        return payloadId;
    }

    public async Task SetDisappearingTimerAndConvergeAsync(
        TestPersonaNode actorAdmin,
        uint? timerSeconds,
        TimeSpan? timeout = null)
    {
        var wait = timeout ?? TimeSpan.FromSeconds(15);
        using (var scope = actorAdmin.Services.CreateScope())
        {
            var lifecycle = scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>();
            var res = await lifecycle.SetGroupDisappearingTimerAsync(ChannelId, actorAdmin.IdentityId, timerSeconds).ConfigureAwait(false);
            res.IsSuccess.Should().BeTrue(res.IsFailure ? res.Error!.Description : null);
        }

        foreach (var member in _activeMembers)
        {
            using var cts = new CancellationTokenSource(wait);
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
            bool converged = false;
            while (!cts.IsCancellationRequested)
            {
                using var scope = member.Services.CreateScope();
                var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
                var group = await channelRepo.GetGroupByIdAsync(ChannelId, cts.Token).ConfigureAwait(false);
                if (group != null && group.DisappearingMessageTimerSeconds == timerSeconds)
                {
                    converged = true;
                    break;
                }

                try
                {
                    if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
                }
                catch (OperationCanceledException) { break; }
            }

            converged.Should().BeTrue($"group disappearing timer on {member.DisplayName} should converge to {timerSeconds}");
        }
    }

    public async Task PurgeExpiredAndAssertAsync(
        ulong nowUnixMs,
        IReadOnlyCollection<PayloadId> expectedPurgedIds,
        IReadOnlyCollection<PayloadId> expectedSurvivingIds)
    {
        foreach (var member in _activeMembers)
        {
            using var scope = member.Services.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IChatMessageRepository>();
            await repo.PurgeExpiredMessagesAsync(nowUnixMs).ConfigureAwait(false);

            var remaining = await repo.GetByChannelIdAsync(ChannelId).ConfigureAwait(false);
            var remainingIds = remaining.Select(m => m.Id).ToHashSet();

            foreach (var purged in expectedPurgedIds)
            {
                remainingIds.Should().NotContain(purged, $"{member.DisplayName} should have purged expired group message {purged.Value}");
            }

            foreach (var surviving in expectedSurvivingIds)
            {
                remainingIds.Should().Contain(surviving, $"{member.DisplayName} should retain non-retroactive group message {surviving.Value}");
            }
        }
    }

    public async Task WaitForCoMemberProfilesAndAvatarsAsync(TimeSpan? timeout = null)
    {
        var wait = timeout ?? TimeSpan.FromSeconds(15);
        foreach (var viewer in _activeMembers)
        {
            foreach (var target in _activeMembers)
            {
                if (viewer.IdentityId == target.IdentityId || target.PublishedProfileRevision == 0)
                {
                    continue;
                }

                await DirectChatScenarioDriver.WaitForPeerProfileWithAvatarAsync(viewer, target, wait).ConfigureAwait(false);
            }
        }
    }

    private async Task<EpochNumber> GetCurrentEpochAsync(TestPersonaNode node)
    {
        using var scope = node.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
        var group = await repo.GetGroupByIdAsync(ChannelId).ConfigureAwait(false);
        return group!.CurrentEpoch;
    }
}
