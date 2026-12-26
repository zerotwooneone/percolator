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
        var approveResult = await WaitAndApproveInboundRequestAsync(alice, bob.PublicIdentityId, ct).ConfigureAwait(false);
        if (!approveResult.IsSuccess)
        {
            throw new InvalidOperationException($"Alice approval failed: {approveResult.Error.Description}");
        }

        await Task.Delay(500, ct).ConfigureAwait(false);

        // Alice sends message to Bob
        var aliceConvs = await alice.GetConversationsAsync(ct).ConfigureAwait(false);
        var aliceChannel = aliceConvs.FirstOrDefault();
        if (aliceChannel != null)
        {
            await alice.SendDirectMessageAsync(aliceChannel.ChannelId, "Hello Bob! E2EE Double Ratchet session initialized.", ct: ct).ConfigureAwait(false);
            await Task.Delay(400, ct).ConfigureAwait(false);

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
        await WaitAndApproveInboundRequestAsync(alice, bob.PublicIdentityId, ct).ConfigureAwait(false);

        // Channel 2 over Relay-Beta
        var invBeta = await bob.CreateInvitationAsync(relayBeta.Endpoint, ct).ConfigureAwait(false);
        await alice.ConnectWithInvitationAsync(invBeta.Value, ct).ConfigureAwait(false);
        await WaitAndApproveInboundRequestAsync(bob, alice.PublicIdentityId, ct).ConfigureAwait(false);

        await Task.Delay(500, ct).ConfigureAwait(false);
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
        await Task.Delay(250, ct).ConfigureAwait(false);
        await alice.ApproveInboundRequestAsync(bob.PublicIdentityId, ct).ConfigureAwait(false);
        await Task.Delay(400, ct).ConfigureAwait(false);

        var aliceConvs = await alice.GetConversationsAsync(ct).ConfigureAwait(false);
        var channel = aliceConvs.FirstOrDefault() ?? throw new InvalidOperationException("Channel not found.");

        // Bob goes offline (disables drain stream)
        _toast.Show("Offline Test", "Setting Bob to Offline mode...", ToastSeverity.Information);
        await bob.SetDrainActiveAsync(false).ConfigureAwait(false);

        // Alice sends 3 buffered messages
        await alice.SendDirectMessageAsync(channel.ChannelId, "Buffered message #1: Relay holding envelope", ct: ct).ConfigureAwait(false);
        await alice.SendDirectMessageAsync(channel.ChannelId, "Buffered message #2: Awaiting recipient drain", ct: ct).ConfigureAwait(false);
        await alice.SendDirectMessageAsync(channel.ChannelId, "Buffered message #3: Queue order preserved", ct: ct).ConfigureAwait(false);

        await Task.Delay(500, ct).ConfigureAwait(false);

        // Bob comes back online
        _toast.Show("Recovery", "Bob reconnected. Draining buffered envelopes from Relay-Buffer...", ToastSeverity.Information);
        await bob.SetDrainActiveAsync(true).ConfigureAwait(false);

        await Task.Delay(800, ct).ConfigureAwait(false);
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
        await WaitAndApproveInboundRequestAsync(alice, bob.PublicIdentityId, ct).ConfigureAwait(false);

        var invCharlie = await alice.CreateInvitationAsync(endpoint, ct).ConfigureAwait(false);
        await charlie.ConnectWithInvitationAsync(invCharlie.Value, ct).ConfigureAwait(false);
        await WaitAndApproveInboundRequestAsync(alice, charlie.PublicIdentityId, ct).ConfigureAwait(false);

        await Task.Delay(400, ct).ConfigureAwait(false);

        // Alice creates Group V2
        var groupResult = await alice.CreateGroupAsync(
            "Core Squad",
            endpoint,
            new[] { bob.PublicIdentityId, charlie.PublicIdentityId },
            ct).ConfigureAwait(false);

        if (groupResult.IsSuccess)
        {
            var groupId = groupResult.Value;

            // Bob and Charlie accept their invitations BEFORE any group ciphertext is
            // broadcast. Acceptance is real self-promotion: fetch relay state, decrypt
            // the roster, generate credentials, and commit the promotion over gRPC.
            foreach (var (persona, name) in new[] { (bob, "Bob"), (charlie, "Charlie") })
            {
                string? invitationId = null;
                var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
                while (DateTimeOffset.UtcNow < deadline)
                {
                    var pending = await persona.GetPendingGroupInvitesAsync(ct).ConfigureAwait(false);
                    var invite = pending.FirstOrDefault(i => i.TargetGroupChannelId == groupId);
                    if (invite != null)
                    {
                        invitationId = invite.InvitationId;
                        break;
                    }
                    await Task.Delay(150, ct).ConfigureAwait(false);
                }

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

            await Task.Delay(300, ct).ConfigureAwait(false);

            // Send message in Epoch 1
            await alice.SendGroupMessageAsync(groupId, "Welcome everyone to Epoch 1!", ct).ConfigureAwait(false);
            await Task.Delay(400, ct).ConfigureAwait(false);

            // Alice evicts Charlie (advances to Epoch 2)
            _toast.Show("Group V2", "Evicting Charlie to trigger SenderKey Epoch 2 rotation...", ToastSeverity.Information);
            await alice.EvictGroupMemberAsync(groupId, charlie.PublicIdentityId, ct).ConfigureAwait(false);
            await Task.Delay(400, ct).ConfigureAwait(false);

            // Send message in Epoch 2
            await alice.SendGroupMessageAsync(groupId, "Charlie was evicted. SenderKeys rotated to Epoch 2.", ct).ConfigureAwait(false);
        }

        _toast.Show("Preset Complete", "Group V2 established and SenderKeys rotated on member eviction.", ToastSeverity.Success);
    }

    private static async Task<Percolator.Domain.Common.DomainResult> WaitAndApproveInboundRequestAsync(
        Percolator.Simulator.Features.Nodes.IPersonaNodeFacade approver,
        Percolator.Domain.Identities.PublicIdentityId senderId,
        CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        Percolator.Domain.Common.DomainResult lastResult = default;
        while (DateTimeOffset.UtcNow < deadline)
        {
            lastResult = await approver.ApproveInboundRequestAsync(senderId, ct).ConfigureAwait(false);
            if (lastResult.IsSuccess)
            {
                return lastResult;
            }
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
        return lastResult;
    }
}
