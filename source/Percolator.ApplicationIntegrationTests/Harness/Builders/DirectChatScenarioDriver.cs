namespace Percolator.ApplicationIntegrationTests.Harness.Builders;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Apps.Chat.Features.Reactions;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Profiles;
using PluginDeliveryRoute = Percolator.PluginSdk.DeliveryRoute;

public sealed class DirectChatScenarioDriver
{
    public TestPersonaNode PeerA { get; }
    public TestPersonaNode PeerB { get; }
    public RelayEndpoint RelayEndpoint { get; }
    public PublicIdentityId RelayIdentityId { get; }

    public DirectChatScenarioDriver(
        TestPersonaNode peerA,
        TestPersonaNode peerB,
        RelayEndpoint relayEndpoint,
        PublicIdentityId relayIdentityId)
    {
        PeerA = peerA ?? throw new ArgumentNullException(nameof(peerA));
        PeerB = peerB ?? throw new ArgumentNullException(nameof(peerB));
        RelayEndpoint = relayEndpoint ?? throw new ArgumentNullException(nameof(relayEndpoint));
        RelayIdentityId = relayIdentityId;
    }

    public TestPersonaNode Other(TestPersonaNode peer) =>
        peer.IdentityId == PeerA.IdentityId ? PeerB : PeerA;

    public ChannelId ChannelFor(TestPersonaNode peer) =>
        ChannelId.DeterministicForDirect(peer.IdentityId, Other(peer).IdentityId, RelayIdentityId);

    /// <summary>Thin <see cref="TestRelayServer"/> overload — forwards its endpoint + identity.</summary>
    public static Task<DirectChatScenarioDriver> ConnectViaInviteUrlAsync(
        TestPersonaNode inviter,
        TestPersonaNode invitee,
        TestRelayServer relay,
        bool syncProfiles = true) =>
        ConnectViaInviteUrlAsync(inviter, invitee, relay.Endpoint, relay.RelayIdentityId, syncProfiles);

    public static async Task<DirectChatScenarioDriver> ConnectViaInviteUrlAsync(
        TestPersonaNode inviter,
        TestPersonaNode invitee,
        RelayEndpoint relayEndpoint,
        PublicIdentityId relayIdentityId,
        bool syncProfiles = true)
    {
        bool alreadyActiveContact;
        using (var inviterScope = inviter.Services.CreateScope())
        {
            var contactRepo = inviterScope.ServiceProvider.GetRequiredService<Percolator.Domain.Identities.Ports.IPeerContactRepository>();
            var existingContact = await contactRepo.GetByPeerIdAsync(inviter.IdentityId, invitee.IdentityId).ConfigureAwait(false);
            alreadyActiveContact = existingContact?.State == Percolator.Domain.Identities.Model.ContactState.Active;
        }

        var inviteUri = await inviter.CreateInvitationAsync(relayEndpoint).ConfigureAwait(false);
        var inviteeChannelId = await invitee.ConnectWithInvitationAsync(inviteUri).ConfigureAwait(false);

        if (!alreadyActiveContact)
        {
            await inviter.WaitForInboundContactRequestAsync(TimeSpan.FromSeconds(10), invitee.IdentityId).ConfigureAwait(false);
            await inviter.ApproveContactAsync(invitee.IdentityId).ConfigureAwait(false);
            await inviter.SetContactNicknameAsync(invitee.IdentityId, invitee.DisplayName).ConfigureAwait(false);
            await invitee.SetContactNicknameAsync(inviter.IdentityId, inviter.DisplayName).ConfigureAwait(false);
        }

        var inviterChannelId = ChannelId.DeterministicForDirect(inviter.IdentityId, invitee.IdentityId, relayIdentityId);
        if (alreadyActiveContact)
        {
            await inviter.WaitForChannelStatusAsync(inviterChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }

        await ShareProfileOrCapabilityAsync(inviter, invitee, inviterChannelId, relayEndpoint).ConfigureAwait(false);

        await invitee.WaitForChannelStatusAsync(inviteeChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        await inviter.WaitForChannelStatusAsync(inviterChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        if (!alreadyActiveContact)
        {
            await WaitForContactActiveAsync(inviter, invitee.IdentityId, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            await WaitForContactActiveAsync(invitee, inviter.IdentityId, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }

        if (syncProfiles)
        {
            if (inviter.PublishedProfileRevision > 0)
            {
                await WaitForPeerProfileWithAvatarAsync(invitee, inviter, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            }
            await ShareProfileOrCapabilityAsync(invitee, inviter, inviteeChannelId, relayEndpoint).ConfigureAwait(false);
            if (invitee.PublishedProfileRevision > 0)
            {
                await WaitForPeerProfileWithAvatarAsync(inviter, invitee, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            }
        }

        return new DirectChatScenarioDriver(inviter, invitee, relayEndpoint, relayIdentityId);
    }

    public async Task<PayloadId> SendAndAwaitAsync(TestPersonaNode sender, string text, TimeSpan? timeout = null)
    {
        var recipient = Other(sender);
        var senderChannelId = ChannelFor(sender);
        var recipientChannelId = ChannelFor(recipient);

        var payloadId = await sender.SendChatAsync(senderChannelId, text, recipient.IdentityId).ConfigureAwait(false);
        var received = await recipient.WaitForMessageAsync(recipientChannelId, text, timeout ?? TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        received.AuthorId.Should().Be(sender.IdentityId);
        return payloadId;
    }

    public async Task EditAndAwaitAsync(TestPersonaNode author, PayloadId messageId, string newContent, TimeSpan? timeout = null)
    {
        var peer = Other(author);
        using (var scope = author.Services.CreateScope())
        {
            var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
            var res = await chatService.EditMessageAsync(new EditMessageCommand(
                messageId,
                ChannelFor(author),
                author.IdentityId,
                peer.IdentityId,
                DeviceId.Primary,
                PluginDeliveryRoute.RelayedOneToOne,
                newContent)).ConfigureAwait(false);
            res.IsSuccess.Should().BeTrue(res.IsFailure ? res.Error.Description : null);
        }

        var wait = timeout ?? TimeSpan.FromSeconds(10);
        await WaitForMessagePredicateAsync(author, messageId, m => m.Content == newContent && m.EditedAtUnixMs != null, wait, "author edit").ConfigureAwait(false);
        await WaitForMessagePredicateAsync(peer, messageId, m => m.Content == newContent && m.EditedAtUnixMs != null, wait, "peer edit").ConfigureAwait(false);
    }

    public async Task ReactAndAwaitAsync(TestPersonaNode reactor, PayloadId messageId, string emojiText, TimeSpan? timeout = null)
    {
        var peer = Other(reactor);
        var emoji = Emoji.Create(emojiText).Value!;
        using (var scope = reactor.Services.CreateScope())
        {
            var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
            var res = await chatService.AddReactionAsync(new AddReactionCommand(
                messageId,
                ChannelFor(reactor),
                reactor.IdentityId,
                peer.IdentityId,
                DeviceId.Primary,
                PluginDeliveryRoute.RelayedOneToOne,
                emoji)).ConfigureAwait(false);
            res.IsSuccess.Should().BeTrue(res.IsFailure ? res.Error.Description : null);
        }

        var wait = timeout ?? TimeSpan.FromSeconds(10);
        await WaitForMessagePredicateAsync(
            reactor,
            messageId,
            m => m.Reactions.Any(r => r.ReactorId == reactor.IdentityId && r.Emoji == emoji),
            wait,
            "reactor reaction").ConfigureAwait(false);
        await WaitForMessagePredicateAsync(
            peer,
            messageId,
            m => m.Reactions.Any(r => r.ReactorId == reactor.IdentityId && r.Emoji == emoji),
            wait,
            "peer reaction").ConfigureAwait(false);
    }

    public async Task DeleteAndAwaitTombstoneAsync(TestPersonaNode author, PayloadId messageId, TimeSpan? timeout = null)
    {
        var peer = Other(author);
        using (var scope = author.Services.CreateScope())
        {
            var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
            var res = await chatService.DeleteMessageAsync(new DeleteMessageCommand(
                messageId,
                ChannelFor(author),
                author.IdentityId,
                peer.IdentityId,
                DeviceId.Primary,
                PluginDeliveryRoute.RelayedOneToOne)).ConfigureAwait(false);
            res.IsSuccess.Should().BeTrue(res.IsFailure ? res.Error.Description : null);
        }

        var wait = timeout ?? TimeSpan.FromSeconds(10);
        await WaitForMessagePredicateAsync(author, messageId, m => m.IsTombstone && m.DeletedAtUnixMs != null, wait, "author tombstone").ConfigureAwait(false);
        await WaitForMessagePredicateAsync(peer, messageId, m => m.IsTombstone && m.DeletedAtUnixMs != null, wait, "peer tombstone").ConfigureAwait(false);
    }

    public async Task SetDisappearingTimerAndAwaitSyncAsync(TestPersonaNode actor, uint? timerSeconds, TimeSpan? timeout = null)
    {
        var peer = Other(actor);
        using (var scope = actor.Services.CreateScope())
        {
            var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
            var res = await chatService.SetDisappearingTimerAsync(ChannelFor(actor), timerSeconds).ConfigureAwait(false);
            res.IsSuccess.Should().BeTrue(res.IsFailure ? res.Error.Description : null);
        }

        var wait = timeout ?? TimeSpan.FromSeconds(10);
        await WaitForDirectTimerAsync(actor, ChannelFor(actor), timerSeconds, wait).ConfigureAwait(false);
        await WaitForDirectTimerAsync(peer, ChannelFor(peer), timerSeconds, wait).ConfigureAwait(false);
    }

    public async Task PurgeExpiredAndAssertAsync(
        ulong nowUnixMs,
        IReadOnlyCollection<PayloadId> expectedPurgedIds,
        IReadOnlyCollection<PayloadId> expectedSurvivingIds)
    {
        foreach (var node in new[] { PeerA, PeerB })
        {
            using var scope = node.Services.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IChatMessageRepository>();
            await repo.PurgeExpiredMessagesAsync(nowUnixMs).ConfigureAwait(false);

            var remaining = await repo.GetByChannelIdAsync(ChannelFor(node)).ConfigureAwait(false);
            var remainingIds = remaining.Select(m => m.Id).ToHashSet();

            foreach (var purged in expectedPurgedIds)
            {
                remainingIds.Should().NotContain(purged, $"{node.DisplayName} should have purged expired message {purged.Value}");
            }

            foreach (var surviving in expectedSurvivingIds)
            {
                remainingIds.Should().Contain(surviving, $"{node.DisplayName} should retain non-retroactive message {surviving.Value}");
            }
        }
    }

    /// <summary>Thin <see cref="TestRelayServer"/> overload — forwards its endpoint + identity.</summary>
    public static Task<DirectChatScenarioDriver?> IntroduceAsync(
        TestRelayServer relay,
        TestPersonaNode introducer,
        TestPersonaNode targetToIntroduce,
        TestPersonaNode cardRecipient,
        bool targetApproves,
        string? note = null) =>
        IntroduceAsync(relay.Endpoint, relay.RelayIdentityId, introducer, targetToIntroduce, cardRecipient, targetApproves, note);

    public static async Task<DirectChatScenarioDriver?> IntroduceAsync(
        RelayEndpoint relayEndpoint,
        PublicIdentityId relayIdentityId,
        TestPersonaNode introducer,
        TestPersonaNode targetToIntroduce,
        TestPersonaNode cardRecipient,
        bool targetApproves,
        string? note = null)
    {
        var introducerTargetChannelId = ChannelId.DeterministicForDirect(introducer.IdentityId, targetToIntroduce.IdentityId, relayIdentityId);
        var introducerRecipientChannelId = ChannelId.DeterministicForDirect(introducer.IdentityId, cardRecipient.IdentityId, relayIdentityId);

        var requestId = await introducer.RequestIntroductionConsentAsync(
            introducerTargetChannelId,
            candidatePeerId: cardRecipient.IdentityId,
            candidateDisplayName: cardRecipient.DisplayName,
            forwardChannelId: introducerRecipientChannelId,
            note: note ?? $"Meet {cardRecipient.DisplayName}!").ConfigureAwait(false);

        var targetRequest = await targetToIntroduce
            .WaitForInboundIntroductionConsentRequestAsync(TimeSpan.FromSeconds(10), introducer.IdentityId)
            .ConfigureAwait(false);
        targetRequest.RequestId.Should().Be(requestId);

        await targetToIntroduce.RespondToIntroductionConsentAsync(
            targetRequest.RequestId,
            allow: targetApproves,
            declineReason: targetApproves ? null : "Not right now").ConfigureAwait(false);

        var introducerResp = await introducer
            .WaitForIntroductionConsentResponseAsync(TimeSpan.FromSeconds(10), requestId)
            .ConfigureAwait(false);
        introducerResp.Allowed.Should().Be(targetApproves);

        if (!targetApproves)
        {
            introducerResp.Invitation.Should().BeNull();
            await Task.Delay(300).ConfigureAwait(false);
            var recipientConsents = await cardRecipient.GetIntroductionConsentsAsync().ConfigureAwait(false);
            recipientConsents.Where(c => c.Direction == IntroductionDirection.InboundCard && c.RequestId == requestId)
                .Should().BeEmpty("declined introduction must transmit zero contact cards");

            using var scope = cardRecipient.Services.CreateScope();
            var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
            (await channelRepo.GetDirectByPeerAsync(cardRecipient.IdentityId, targetToIntroduce.IdentityId).ConfigureAwait(false))
                .Should().BeNull("declined introduction must not create a direct channel");
            return null;
        }

        var card = await cardRecipient
            .WaitForPeerIntroductionCardAsync(TimeSpan.FromSeconds(10), introducer.IdentityId)
            .ConfigureAwait(false);
        card.RequestId.Should().Be(requestId);
        card.IntroducedPeerId.Should().Be(targetToIntroduce.IdentityId);

        await cardRecipient.AcceptPeerIntroductionCardAsync(card.RequestId).ConfigureAwait(false);
        await targetToIntroduce.WaitForInboundContactRequestAsync(TimeSpan.FromSeconds(10), cardRecipient.IdentityId).ConfigureAwait(false);
        await targetToIntroduce.ApproveContactAsync(cardRecipient.IdentityId).ConfigureAwait(false);

        var targetRecipientChannelId = ChannelId.DeterministicForDirect(targetToIntroduce.IdentityId, cardRecipient.IdentityId, relayIdentityId);
        var recipientTargetChannelId = ChannelId.DeterministicForDirect(cardRecipient.IdentityId, targetToIntroduce.IdentityId, relayIdentityId);

        await ShareProfileOrCapabilityAsync(targetToIntroduce, cardRecipient, targetRecipientChannelId, relayEndpoint).ConfigureAwait(false);
        await cardRecipient.WaitForChannelStatusAsync(recipientTargetChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        await targetToIntroduce.WaitForChannelStatusAsync(targetRecipientChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        await ShareProfileOrCapabilityAsync(cardRecipient, targetToIntroduce, recipientTargetChannelId, relayEndpoint).ConfigureAwait(false);
        return new DirectChatScenarioDriver(targetToIntroduce, cardRecipient, relayEndpoint, relayIdentityId);
    }

    public static async Task WaitForPeerProfileWithAvatarAsync(
        TestPersonaNode viewer,
        TestPersonaNode target,
        TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        string lastState = "no profile record";

        while (!cts.IsCancellationRequested)
        {
            using var scope = viewer.Services.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IPeerProfileRepository>();
            var record = await repo.GetByPeerIdAsync(viewer.IdentityId, target.IdentityId, cts.Token).ConfigureAwait(false);

            if (record != null && record.Revision >= Math.Max(1u, target.PublishedProfileRevision))
            {
                if (target.ExpectedAvatarSha256 == null)
                {
                    record.DisplayName.Should().Be(target.DisplayName);
                    return;
                }

                if (record.AvatarReference != null)
                {
                    var blobStorage = scope.ServiceProvider.GetRequiredService<IBlobStorageService>();
                    if (blobStorage.IsCachedLocally(record.AvatarReference.Id))
                    {
                        var dl = await blobStorage.DownloadBlobAsync(new BlobDownloadRequest(record.AvatarReference), ct: cts.Token).ConfigureAwait(false);
                        dl.IsSuccess.Should().BeTrue(dl.IsFailure ? dl.Error!.Description : null);
                        await using var ms = new MemoryStream();
                        await using (var stream = dl.Value!.ContentStream)
                        {
                            await stream.CopyToAsync(ms, cts.Token).ConfigureAwait(false);
                        }

                        var actualSha256 = SHA256.HashData(ms.ToArray());
                        actualSha256.Should().Equal(target.ExpectedAvatarSha256,
                            $"{viewer.DisplayName} should decrypt {target.DisplayName}'s exact avatar PNG");
                        record.DisplayName.Should().Be(target.DisplayName);
                        return;
                    }

                    lastState = $"profile rev {record.Revision} present, waiting for avatar blob {record.AvatarReference.Id} in isolated local cache";
                }
                else
                {
                    lastState = $"profile rev {record.Revision} present, AvatarReference is null";
                }
            }
            else if (record != null)
            {
                lastState = $"profile rev {record.Revision} < expected {target.PublishedProfileRevision}";
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
            }
            catch (OperationCanceledException) { break; }
        }

        throw new TimeoutException(
            $"Timed out waiting for {viewer.DisplayName} to sync {target.DisplayName}'s profile/avatar. Last state: {lastState}.");
    }

    private static async Task ShareProfileOrCapabilityAsync(
        TestPersonaNode sender,
        TestPersonaNode recipient,
        ChannelId channelId,
        Percolator.Domain.Delivery.ValueObjects.RelayEndpoint relayEndpoint)
    {
        if (sender.PublishedProfileRevision > 0)
        {
            using var scope = sender.Services.CreateScope();
            var workflow = scope.ServiceProvider.GetRequiredService<IProfileSyncWorkflow>();
            var res = await workflow.ShareProfileWithPeerAsync(
                sender.IdentityId,
                recipient.IdentityId,
                sender.PublishedProfileRevision,
                relayEndpoint).ConfigureAwait(false);
            if (res.IsFailure)
            {
                throw new InvalidOperationException($"ShareProfileWithPeerAsync failed: {res.Error!.Code} {res.Error.Description}");
            }
        }
        else
        {
            await sender.SendProfileCapabilityAsync(channelId, recipient.IdentityId).ConfigureAwait(false);
        }
    }

    private static async Task WaitForMessagePredicateAsync(
        TestPersonaNode node,
        PayloadId messageId,
        Func<ChatMessage, bool> predicate,
        TimeSpan timeout,
        string label)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        while (!cts.IsCancellationRequested)
        {
            using var scope = node.Services.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IChatMessageRepository>();
            var msg = await repo.GetByIdAsync(messageId, cts.Token).ConfigureAwait(false);
            if (msg != null && predicate(msg))
            {
                return;
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
            }
            catch (OperationCanceledException) { break; }
        }

        throw new TimeoutException($"Timed out waiting for {label} on {node.DisplayName} for message {messageId.Value}.");
    }

    private static async Task WaitForDirectTimerAsync(TestPersonaNode node, ChannelId channelId, uint? expectedSeconds, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        while (!cts.IsCancellationRequested)
        {
            using var scope = node.Services.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
            var channel = await repo.GetDirectByIdAsync(channelId, cts.Token).ConfigureAwait(false);
            if (channel != null && channel.DisappearingMessageTimerSeconds == expectedSeconds)
            {
                return;
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
            }
            catch (OperationCanceledException) { break; }
        }

        throw new TimeoutException($"Timed out waiting for DirectChannel disappearing timer == {expectedSeconds} on {node.DisplayName}.");
    }

    private static async Task WaitForContactActiveAsync(TestPersonaNode node, PublicIdentityId peerId, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        while (!cts.IsCancellationRequested)
        {
            using var scope = node.Services.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<Percolator.Domain.Identities.Ports.IPeerContactRepository>();
            var contact = await repo.GetByPeerIdAsync(node.IdentityId, peerId, cts.Token).ConfigureAwait(false);
            if (contact != null && contact.State == Percolator.Domain.Identities.Model.ContactState.Active)
            {
                return;
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
            }
            catch (OperationCanceledException) { break; }
        }

        throw new TimeoutException($"Timed out waiting for contact {peerId.Value} to become Active on {node.DisplayName}.");
    }
}
