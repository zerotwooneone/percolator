namespace Percolator.Simulator.Features.Scenarios.Presets;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Simulator.Features.State;

public sealed class SimulatorPresetRunner : ISimulatorPresetRunner
{
    private readonly ISimulatorTopologyStateService _topology;
    private readonly INotificationToastStateService _toast;

    public SimulatorPresetRunner(
        ISimulatorTopologyStateService topology,
        INotificationToastStateService toast)
    {
        _topology = topology ?? throw new ArgumentNullException(nameof(topology));
        _toast = toast ?? throw new ArgumentNullException(nameof(toast));
    }

    public async Task RunSymmetric1To1Async(CancellationToken ct = default)
    {
        _toast.Show("Preset: 1:1 Double Ratchet", "Resetting workbench and creating nodes...", ToastSeverity.Information);
        await _topology.ResetEnvironmentAsync(ct).ConfigureAwait(false);

        var relayId = await _topology.SpawnExchangeAsync(
            "Relay-1",
            preferredPort: null,
            initialPolicy: new RelayHostingPolicy(RelayRegistrationStrategy.Open, autoApproveLocalhost: true),
            ct: ct).ConfigureAwait(false);

        if (!_topology.TryGetExchangeFacade(relayId, out var relay))
        {
            throw new InvalidOperationException("Failed to acquire Relay-1 facade.");
        }

        var relayEndpoint = relay.Endpoint;
        var aliceId = await _topology.SpawnPersonaAsync("Alice", relayEndpoint, ct).ConfigureAwait(false);
        var bobId = await _topology.SpawnPersonaAsync("Bob", relayEndpoint, ct).ConfigureAwait(false);

        if (!_topology.TryGetPersonaFacade(aliceId, out var alice) ||
            !_topology.TryGetPersonaFacade(bobId, out var bob))
        {
            throw new InvalidOperationException("Failed to acquire persona facades.");
        }

        // Alice creates invitation on Relay-1
        var inviteResult = await alice.CreateInvitationAsync(relayEndpoint, ct).ConfigureAwait(false);
        if (!inviteResult.IsSuccess)
        {
            throw new InvalidOperationException($"Alice invitation failed: {inviteResult.Error.Description}");
        }

        // Bob connects via invitation
        var connectResult = await bob.ConnectWithInvitationAsync(inviteResult.Value, ct).ConfigureAwait(false);
        if (!connectResult.IsSuccess)
        {
            throw new InvalidOperationException($"Bob connect failed: {connectResult.Error.Description}");
        }

        // Wait for Bob's inbound handshake to arrive and approve it
        var approveResult = await WaitAndApproveInboundRequestAsync(alice, bob, bob.PublicIdentityId, ct).ConfigureAwait(false);
        if (!approveResult.IsSuccess)
        {
            throw new InvalidOperationException($"Alice approval failed: {approveResult.Error.Description}");
        }

        // Alice sends message to Bob
        var aliceConvs = await alice.GetConversationsAsync(ct).ConfigureAwait(false);
        var aliceChannel = aliceConvs.FirstOrDefault();
        if (aliceChannel != null)
        {
            await alice.SendDirectMessageAsync(aliceChannel.ChannelId, "Hello Bob! E2EE Double Ratchet session initialized.", ct: ct).ConfigureAwait(false);
            await NodeConvergenceWaiter.WaitUntilPersonaAsync(
                bob,
                async c =>
                {
                    var convs = await bob.GetConversationsAsync(c).ConfigureAwait(false);
                    var conv = convs.FirstOrDefault();
                    if (conv == null)
                    {
                        return false;
                    }
                    var transcript = await bob.GetTranscriptAsync(conv.ChannelId, c).ConfigureAwait(false);
                    return transcript.Any(m => m.Text.Contains("Hello Bob!"));
                },
                TimeSpan.FromSeconds(10),
                "Alice's first message to arrive in Bob's transcript",
                ct).ConfigureAwait(false);

            var bobConvs = await bob.GetConversationsAsync(ct).ConfigureAwait(false);
            var bobChannel = bobConvs.FirstOrDefault();
            if (bobChannel != null)
            {
                await bob.SendDirectMessageAsync(bobChannel.ChannelId, "Hi Alice! Received and verified over Sovereign Exchange.", ct: ct).ConfigureAwait(false);
            }
        }

        _toast.Show("Preset Complete", "1:1 Double Ratchet Symmetric Exchange active.", ToastSeverity.Success);
    }

    public async Task RunMultiExchangeOption3AAsync(CancellationToken ct = default)
    {
        _toast.Show("Preset: Multi-Exchange", "Provisioning Relay-Alpha and Relay-Beta (Option 3A)...", ToastSeverity.Information);
        await _topology.ResetEnvironmentAsync(ct).ConfigureAwait(false);

        var relayAlphaId = await _topology.SpawnExchangeAsync("Relay-Alpha", ct: ct).ConfigureAwait(false);
        var relayBetaId = await _topology.SpawnExchangeAsync("Relay-Beta", ct: ct).ConfigureAwait(false);

        if (!_topology.TryGetExchangeFacade(relayAlphaId, out var relayAlpha) ||
            !_topology.TryGetExchangeFacade(relayBetaId, out var relayBeta))
        {
            throw new InvalidOperationException("Failed to acquire Exchange facades.");
        }

        var aliceId = await _topology.SpawnPersonaAsync("Alice", relayAlpha.Endpoint, ct).ConfigureAwait(false);
        var bobId = await _topology.SpawnPersonaAsync("Bob", relayBeta.Endpoint, ct).ConfigureAwait(false);

        if (!_topology.TryGetPersonaFacade(aliceId, out var alice) ||
            !_topology.TryGetPersonaFacade(bobId, out var bob))
        {
            throw new InvalidOperationException("Failed to acquire persona facades.");
        }

        // Link both personas to both exchanges
        var aliceBetaLink = await alice.LinkExchangeAsync(relayBeta.Endpoint, ct).ConfigureAwait(false);
        if (!aliceBetaLink.IsSuccess)
        {
            throw new InvalidOperationException($"Failed to link Alice to Relay-Beta: {aliceBetaLink.Error.Description}");
        }
        var bobAlphaLink = await bob.LinkExchangeAsync(relayAlpha.Endpoint, ct).ConfigureAwait(false);
        if (!bobAlphaLink.IsSuccess)
        {
            throw new InvalidOperationException($"Failed to link Bob to Relay-Alpha: {bobAlphaLink.Error.Description}");
        }

        // Channel 1 over Relay-Alpha
        var invAlpha = await alice.CreateInvitationAsync(relayAlpha.Endpoint, ct).ConfigureAwait(false);
        await bob.ConnectWithInvitationAsync(invAlpha.Value, ct).ConfigureAwait(false);
        await WaitAndApproveInboundRequestAsync(alice, bob, bob.PublicIdentityId, ct).ConfigureAwait(false);

        // Channel 2 over Relay-Beta
        var invBeta = await bob.CreateInvitationAsync(relayBeta.Endpoint, ct).ConfigureAwait(false);
        await alice.ConnectWithInvitationAsync(invBeta.Value, ct).ConfigureAwait(false);
        await WaitAndApproveInboundRequestAsync(bob, alice, alice.PublicIdentityId, ct).ConfigureAwait(false);

        // Both channels fully established on both sides before declaring completion.
        await NodeConvergenceWaiter.WaitUntilPersonaAsync(
            alice,
            async c => (await alice.GetConversationsAsync(c).ConfigureAwait(false)).Count >= 2,
            TimeSpan.FromSeconds(10),
            "both exchange channels to be established",
            ct).ConfigureAwait(false);
        await NodeConvergenceWaiter.WaitUntilPersonaAsync(
            bob,
            async c => (await bob.GetConversationsAsync(c).ConfigureAwait(false)).Count >= 2,
            TimeSpan.FromSeconds(10),
            "both exchange channels to be established",
            ct).ConfigureAwait(false);
        _toast.Show("Preset Complete", "Multi-Exchange Shared Mailboxes (Option 3A) established.", ToastSeverity.Success);
    }

    public async Task RunOfflineBufferingAndRecoveryAsync(CancellationToken ct = default)
    {
        _toast.Show("Preset: Offline Buffering", "Establishing 1:1 session before testing offline buffering...", ToastSeverity.Information);
        await _topology.ResetEnvironmentAsync(ct).ConfigureAwait(false);

        var relayId = await _topology.SpawnExchangeAsync("Relay-Buffer", ct: ct).ConfigureAwait(false);
        if (!_topology.TryGetExchangeFacade(relayId, out var relay))
        {
            throw new InvalidOperationException("Failed to acquire Exchange facade.");
        }

        var endpoint = relay.Endpoint;
        var aliceId = await _topology.SpawnPersonaAsync("Alice", endpoint, ct).ConfigureAwait(false);
        var bobId = await _topology.SpawnPersonaAsync("Bob", endpoint, ct).ConfigureAwait(false);

        if (!_topology.TryGetPersonaFacade(aliceId, out var alice) ||
            !_topology.TryGetPersonaFacade(bobId, out var bob))
        {
            throw new InvalidOperationException("Failed to acquire persona facades.");
        }

        var inv = await alice.CreateInvitationAsync(endpoint, ct).ConfigureAwait(false);
        await bob.ConnectWithInvitationAsync(inv.Value, ct).ConfigureAwait(false);
        var approval = await WaitAndApproveInboundRequestAsync(alice, bob, bob.PublicIdentityId, ct).ConfigureAwait(false);
        if (!approval.IsSuccess)
        {
            throw new InvalidOperationException($"Alice approval failed: {approval.Error.Description}");
        }

        var aliceConvs = await alice.GetConversationsAsync(ct).ConfigureAwait(false);
        var channel = aliceConvs.FirstOrDefault() ?? throw new InvalidOperationException("Channel not found.");

        // Bob goes offline (disables drain stream)
        _toast.Show("Offline Test", "Setting Bob to Offline mode...", ToastSeverity.Information);
        await bob.SetDrainActiveAsync(false).ConfigureAwait(false);

        // Alice sends 3 buffered messages
        await alice.SendDirectMessageAsync(channel.ChannelId, "Buffered message #1: Relay holding envelope", ct: ct).ConfigureAwait(false);
        await alice.SendDirectMessageAsync(channel.ChannelId, "Buffered message #2: Awaiting recipient drain", ct: ct).ConfigureAwait(false);
        await alice.SendDirectMessageAsync(channel.ChannelId, "Buffered message #3: Queue order preserved", ct: ct).ConfigureAwait(false);

        await NodeConvergenceWaiter.WaitUntilExchangeAsync(
            relay,
            async c => (await relay.GetMailboxQueuesAsync(c).ConfigureAwait(false)).Sum(q => q.HeldEnvelopeCount) >= 3,
            TimeSpan.FromSeconds(10),
            "3 envelopes to be held in Bob's mailbox while offline",
            ct).ConfigureAwait(false);

        // Bob comes back online
        _toast.Show("Recovery", "Bob reconnected. Draining buffered envelopes from Relay-Buffer...", ToastSeverity.Information);
        await bob.SetDrainActiveAsync(true).ConfigureAwait(false);

        await NodeConvergenceWaiter.WaitUntilPersonaAsync(
            bob,
            async c =>
            {
                var convs = await bob.GetConversationsAsync(c).ConfigureAwait(false);
                var conv = convs.FirstOrDefault();
                if (conv == null)
                {
                    return false;
                }
                var transcript = await bob.GetTranscriptAsync(conv.ChannelId, c).ConfigureAwait(false);
                return transcript.Count >= 3;
            },
            TimeSpan.FromSeconds(15),
            "all 3 buffered messages to drain into Bob's transcript",
            ct).ConfigureAwait(false);
        await NodeConvergenceWaiter.WaitUntilExchangeAsync(
            relay,
            async c => (await relay.GetMailboxQueuesAsync(c).ConfigureAwait(false)).Sum(q => q.HeldEnvelopeCount) == 0,
            TimeSpan.FromSeconds(10),
            "mailbox to be fully drained",
            ct).ConfigureAwait(false);
        _toast.Show("Preset Complete", "Offline messages buffered and successfully drained on reconnection.", ToastSeverity.Success);
    }

    public async Task RunGroupV2EpochRotationAsync(CancellationToken ct = default)
    {
        _toast.Show("Preset: Group V2", "Provisioning 3 personas on Relay-Group...", ToastSeverity.Information);
        await _topology.ResetEnvironmentAsync(ct).ConfigureAwait(false);

        var relayId = await _topology.SpawnExchangeAsync("Relay-Group", ct: ct).ConfigureAwait(false);
        if (!_topology.TryGetExchangeFacade(relayId, out var relay))
        {
            throw new InvalidOperationException("Failed to acquire Exchange facade.");
        }

        var endpoint = relay.Endpoint;
        var aliceId = await _topology.SpawnPersonaAsync("Alice", endpoint, ct).ConfigureAwait(false);
        var bobId = await _topology.SpawnPersonaAsync("Bob", endpoint, ct).ConfigureAwait(false);
        var charlieId = await _topology.SpawnPersonaAsync("Charlie", endpoint, ct).ConfigureAwait(false);

        if (!_topology.TryGetPersonaFacade(aliceId, out var alice) ||
            !_topology.TryGetPersonaFacade(bobId, out var bob) ||
            !_topology.TryGetPersonaFacade(charlieId, out var charlie))
        {
            throw new InvalidOperationException("Failed to acquire persona facades.");
        }

        // Establish pairwise 1:1 channels for group key distribution
        var invBob = await alice.CreateInvitationAsync(endpoint, ct).ConfigureAwait(false);
        await bob.ConnectWithInvitationAsync(invBob.Value, ct).ConfigureAwait(false);
        await WaitAndApproveInboundRequestAsync(alice, bob, bob.PublicIdentityId, ct).ConfigureAwait(false);

        var invCharlie = await alice.CreateInvitationAsync(endpoint, ct).ConfigureAwait(false);
        await charlie.ConnectWithInvitationAsync(invCharlie.Value, ct).ConfigureAwait(false);
        await WaitAndApproveInboundRequestAsync(alice, charlie, charlie.PublicIdentityId, ct).ConfigureAwait(false);

        // Alice creates Group V2
        var groupResult = await alice.CreateGroupAsync(
            "Core Squad",
            endpoint,
            new[] { bob.PublicIdentityId, charlie.PublicIdentityId },
            ct: ct).ConfigureAwait(false);

        if (groupResult.IsSuccess)
        {
            var groupId = groupResult.Value;

            // Bob and Charlie accept their invitations BEFORE any group ciphertext is
            // broadcast. Acceptance is real self-promotion: fetch relay state, decrypt
            // the roster, generate credentials, and commit the promotion over gRPC.
            foreach (var (persona, name) in new[] { (bob, "Bob"), (charlie, "Charlie") })
            {
                await NodeConvergenceWaiter.WaitUntilPersonaAsync(
                    persona,
                    async c => (await persona.GetPendingGroupInvitesAsync(c).ConfigureAwait(false))
                        .Any(i => i.TargetGroupChannelId == groupId),
                    TimeSpan.FromSeconds(15),
                    "group invitation arrival",
                    ct).ConfigureAwait(false);

                var pending = await persona.GetPendingGroupInvitesAsync(ct).ConfigureAwait(false);
                var invitationId = pending.FirstOrDefault(i => i.TargetGroupChannelId == groupId)?.InvitationId;
                if (invitationId == null)
                {
                    throw new InvalidOperationException($"{name} never received the group invitation within the timeout.");
                }

                var acceptResult = await persona.AcceptGroupInviteAsync(invitationId, ct).ConfigureAwait(false);
                if (!acceptResult.IsSuccess)
                {
                    throw new InvalidOperationException($"{name} failed to accept the group invitation: {acceptResult.Error.Description}");
                }
            }

            // Both invitees self-promoted into the group; wait for their epoch state to exist.
            foreach (var persona in new[] { bob, charlie })
            {
                await NodeConvergenceWaiter.WaitUntilPersonaAsync(
                    persona,
                    async c => (await persona.GetGroupEpochAsync(groupId, c).ConfigureAwait(false)) is >= 1,
                    TimeSpan.FromSeconds(15),
                    "group epoch 1 membership state",
                    ct).ConfigureAwait(false);
            }

            // Send message in Epoch 1
            await alice.SendGroupMessageAsync(groupId, "Welcome everyone to Epoch 1!", ct).ConfigureAwait(false);
            await NodeConvergenceWaiter.WaitUntilPersonaAsync(
                bob,
                async c => (await bob.GetTranscriptAsync(groupId, c).ConfigureAwait(false))
                    .Any(m => m.Text.Contains("Epoch 1")),
                TimeSpan.FromSeconds(10),
                "Epoch 1 group message to arrive on Bob",
                ct).ConfigureAwait(false);

            // Alice evicts Charlie (advances to Epoch 2)
            _toast.Show("Group V2", "Evicting Charlie to trigger SenderKey Epoch 2 rotation...", ToastSeverity.Information);
            await alice.EvictGroupMemberAsync(groupId, charlie.PublicIdentityId, ct).ConfigureAwait(false);
            await NodeConvergenceWaiter.WaitUntilPersonaAsync(
                bob,
                async c => (await bob.GetGroupEpochAsync(groupId, c).ConfigureAwait(false)) == 2,
                TimeSpan.FromSeconds(15),
                "Bob's group epoch to rotate to 2 after Charlie's eviction",
                ct).ConfigureAwait(false);

            // Send message in Epoch 2
            await alice.SendGroupMessageAsync(groupId, "Charlie was evicted. SenderKeys rotated to Epoch 2.", ct).ConfigureAwait(false);
        }

        _toast.Show("Preset Complete", "Group V2 established and SenderKeys rotated on member eviction.", ToastSeverity.Success);
    }

    private static async Task<Percolator.Domain.Common.DomainResult> WaitAndApproveInboundRequestAsync(
        Percolator.Simulator.Features.Nodes.IPersonaNodeFacade approver,
        Percolator.Simulator.Features.Nodes.IPersonaNodeFacade requester,
        Percolator.Domain.Identities.PublicIdentityId senderId,
        CancellationToken ct)
    {
        await NodeConvergenceWaiter.WaitUntilPersonaAsync(
            approver,
            async c => (await approver.GetPendingInboundRequestsAsync(c).ConfigureAwait(false))
                .Any(r => r.RequesterId == senderId),
            TimeSpan.FromSeconds(10),
            "inbound request arrival",
            ct).ConfigureAwait(false);

        var result = await approver.ApproveInboundRequestAsync(senderId, ct).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result;
        }

        // Approval share-back: wait until the requester has an established conversation.
        await NodeConvergenceWaiter.WaitUntilPersonaAsync(
            requester,
            async c => (await requester.GetConversationsAsync(c).ConfigureAwait(false)).Any(),
            TimeSpan.FromSeconds(10),
            "active conversation establishment after approval",
            ct).ConfigureAwait(false);

        return result;
    }
}
