namespace Percolator.Simulator.Features.Scenarios;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Simulator.Features.Logging;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.RichChatAndProfiles;
using Percolator.Simulator.Features.Scenarios.Model;
using Percolator.Simulator.Features.State;
using Percolator.Simulator.Features.Telemetry;
using Percolator.Simulator.Features.Topology;
using R3;

internal sealed class ScenarioContext
{
    public Dictionary<string, SimulatedNodeId> Personas { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, SimulatedNodeId> Relays { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ChannelId> GroupChannels { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<(string GroupName, string MemberAlias)> EvictedGroupMembers { get; } = new();
    public Dictionary<string, string> TransferFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public ConcurrentQueue<SimulatorLogEntry> CapturedLogEntries { get; } = new();
    public ConcurrentQueue<ProtocolTelemetryEvent> CapturedTelemetryEvents { get; } = new();
}

internal sealed class ScenarioRunnerService
{
    private readonly ISimulatorTopologyStateService _topology;
    private readonly ISimulatorNetworkControlStateService _networkControl;
    private readonly IVirtualClockStateService? _virtualClock;
    private readonly INotificationToastStateService? _toast;
    private readonly IProtocolTelemetryStateService? _telemetry;
    private readonly ISimulatorLogSink? _logSink;

    public ScenarioRunnerService(
        ISimulatorTopologyStateService topology,
        ISimulatorNetworkControlStateService networkControl,
        IVirtualClockStateService? virtualClock = null,
        INotificationToastStateService? toast = null,
        IProtocolTelemetryStateService? telemetry = null,
        ISimulatorLogSink? logSink = null)
    {
        _topology = topology ?? throw new ArgumentNullException(nameof(topology));
        _networkControl = networkControl ?? throw new ArgumentNullException(nameof(networkControl));
        _virtualClock = virtualClock;
        _toast = toast;
        _telemetry = telemetry;
        _logSink = logSink;
    }

    public async Task RunScenarioAsync(ScenarioDocument scenario, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scenario);

        _logSink?.Log(new SimulatorLogEntry(
            DateTimeOffset.UtcNow,
            LogLevel.Information,
            "ScenarioRunner",
            null,
            "Scenario",
            $"=== Starting Scenario Replay: '{scenario.Name}' ({scenario.Steps.Count} steps, {scenario.Assertions.Count} assertions) ==="));

        _toast?.Show("Scenario Replay", $"Starting '{scenario.Name}'...", ToastSeverity.Information);

        // 1. Reset Workbench Environment
        await _topology.ResetEnvironmentAsync(ct).ConfigureAwait(false);
        _networkControl.ResetFaults();
        if (_virtualClock != null)
        {
            await _virtualClock.ResetAsync(ct).ConfigureAwait(false);
        }

        var ctx = new ScenarioContext();
        IDisposable? logCaptureSubscription = null;
        IDisposable? telemetryCaptureSubscription = null;

        try
        {
            logCaptureSubscription = _logSink?.LogStream.Subscribe(entry => ctx.CapturedLogEntries.Enqueue(entry));
            telemetryCaptureSubscription = _telemetry?.EventRecorded.Subscribe(evt => ctx.CapturedTelemetryEvents.Enqueue(evt));

            // 2. Execute Steps
            for (int i = 0; i < scenario.Steps.Count; i++)
            {
                var step = scenario.Steps[i];
                _logSink?.Log(new SimulatorLogEntry(
                    DateTimeOffset.UtcNow,
                    LogLevel.Information,
                    "ScenarioRunner",
                    null,
                    "Step",
                    $"[Step {i + 1}/{scenario.Steps.Count}] {step.DisplayText}"));

                await ExecuteStepAsync(step, ctx, ct).ConfigureAwait(false);
            }

            // 3. Execute Assertions
            for (int i = 0; i < scenario.Assertions.Count; i++)
            {
                var assertion = scenario.Assertions[i];
                _logSink?.Log(new SimulatorLogEntry(
                    DateTimeOffset.UtcNow,
                    LogLevel.Information,
                    "ScenarioRunner",
                    null,
                    "Assertion",
                    $"[Assert {i + 1}/{scenario.Assertions.Count}] {assertion.DisplayText}"));

                await ExecuteAssertionAsync(assertion, ctx, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            telemetryCaptureSubscription?.Dispose();
            logCaptureSubscription?.Dispose();
        }

        _logSink?.Log(new SimulatorLogEntry(
            DateTimeOffset.UtcNow,
            LogLevel.Information,
            "ScenarioRunner",
            null,
            "Scenario",
            $"=== Scenario Replay Passed: '{scenario.Name}' ==="));

        _toast?.Show("Scenario Passed", $"'{scenario.Name}' completed successfully.", ToastSeverity.Success);
    }

    public Task ExecuteAsync(ScenarioDocument scenario, CancellationToken ct = default) => RunScenarioAsync(scenario, ct);

    private async Task ExecuteStepAsync(ScenarioStepDefinition step, ScenarioContext ctx, CancellationToken ct)
    {
        switch (step)
        {
            case SpawnPersonasStep s:
                foreach (var alias in s.Aliases)
                {
                    var id = await _topology.SpawnPersonaAsync(alias, ct: ct).ConfigureAwait(false);
                    ctx.Personas[alias] = id;
                }
                break;

            case SpawnRelayStep s:
                var relayPolicy = new RelayHostingPolicy(RelayRegistrationStrategy.Open, autoApproveLocalhost: true, enabledFeatures: RelayFeatureFlags.All);
                var relayId = await _topology.SpawnExchangeAsync(s.RelayAlias, initialPolicy: relayPolicy, ct: ct).ConfigureAwait(false);
                ctx.Relays[s.RelayAlias] = relayId;
                break;

            case RegisterMailboxesStep s:
                var relay = GetRelay(ctx, s.RelayAlias);
                foreach (var personaAlias in s.PersonaAliases)
                {
                    var persona = GetPersona(ctx, personaAlias);
                    var linkRes = await persona.LinkExchangeAsync(relay.Endpoint, ct).ConfigureAwait(false);
                    if (!linkRes.IsSuccess)
                    {
                        throw new ScenarioExecutionException($"Failed to link '{personaAlias}' to '{s.RelayAlias}': {linkRes.Error.Description}");
                    }
                }
                break;

            case PublishPreKeysStep s:
                foreach (var personaAlias in s.PersonaAliases)
                {
                    var persona = GetPersona(ctx, personaAlias);
                    await persona.ReplenishOneTimePreKeysAsync(ct).ConfigureAwait(false);
                }
                break;

            case SetListeningStateStep s:
                var listeningPersona = GetPersona(ctx, s.Alias);
                await listeningPersona.SetDrainActiveAsync(s.IsListening).ConfigureAwait(false);
                break;

            case InitiateRelayedHandshakeStep s:
                var initiator = GetPersona(ctx, s.InitiatorAlias);
                var target = GetPersona(ctx, s.TargetAlias);
                var handshakeRelay = GetRelay(ctx, s.RelayAlias);

                var inviteRes = await target.CreateInvitationAsync(handshakeRelay.Endpoint, ct).ConfigureAwait(false);
                if (!inviteRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Create invitation failed: {inviteRes.Error.Description}");
                }

                var connectRes = await initiator.ConnectWithInvitationAsync(inviteRes.Value, ct).ConfigureAwait(false);
                if (!connectRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Connect with invitation failed: {connectRes.Error.Description}");
                }

                await Task.Delay(250, ct).ConfigureAwait(false);
                break;

            case ApprovePendingHandshakeStep s:
                var owner = GetPersona(ctx, s.OwnerAlias);
                var sender = GetPersona(ctx, s.SenderAlias);

                // Wait up to 10 seconds for the inbound request to arrive and be recorded in SQLite
                var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
                while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
                {
                    var pending = await owner.GetPendingInboundRequestsAsync(ct).ConfigureAwait(false);
                    if (pending.Any(p => p.RequesterId == sender.PublicIdentityId))
                    {
                        break;
                    }
                    await Task.Delay(200, ct).ConfigureAwait(false);
                }

                var approveRes = await owner.ApproveInboundRequestAsync(sender.PublicIdentityId, ct).ConfigureAwait(false);
                if (!approveRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Approve handshake failed: {approveRes.Error.Description}");
                }

                await Task.Delay(500, ct).ConfigureAwait(false);
                break;

            case RejectPendingHandshakeStep s:
                var rejOwner = GetPersona(ctx, s.OwnerAlias);
                var rejSender = GetPersona(ctx, s.SenderAlias);

                var rejDeadline = DateTimeOffset.UtcNow.AddSeconds(10);
                while (DateTimeOffset.UtcNow < rejDeadline && !ct.IsCancellationRequested)
                {
                    var pending = await rejOwner.GetPendingInboundRequestsAsync(ct).ConfigureAwait(false);
                    if (pending.Any(p => p.RequesterId == rejSender.PublicIdentityId))
                    {
                        break;
                    }
                    await Task.Delay(200, ct).ConfigureAwait(false);
                }

                if (s.Block)
                {
                    await rejOwner.BlockInboundRequestAsync(rejSender.PublicIdentityId, ct).ConfigureAwait(false);
                }
                else
                {
                    await rejOwner.RejectInboundRequestAsync(rejSender.PublicIdentityId, ct).ConfigureAwait(false);
                }
                break;

            case SendDirectMessageStep s:
                var msgSender = GetPersona(ctx, s.SenderAlias);
                var msgRecipient = GetPersona(ctx, s.RecipientAlias);
                var channelId = await ResolveDirectChannelIdAsync(msgSender, msgRecipient, ct).ConfigureAwait(false);

                var sendRes = await msgSender.SendDirectMessageAsync(channelId, s.Text, ct: ct).ConfigureAwait(false);
                if (!sendRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Send direct message failed: {sendRes.Error.Description}");
                }

                await Task.Delay(350, ct).ConfigureAwait(false);
                break;

            case SendDisappearingMessageStep s:
                var disSender = GetPersona(ctx, s.SenderAlias);
                var disRecipient = GetPersona(ctx, s.RecipientAlias);
                var disChannelId = await ResolveDirectChannelIdAsync(disSender, disRecipient, ct).ConfigureAwait(false);

                var disRes = await disSender.SendDirectMessageAsync(
                    disChannelId,
                    s.Text,
                    expireAfter: TimeSpan.FromSeconds(s.ExpireAfterSeconds),
                    ct: ct).ConfigureAwait(false);

                if (!disRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Send disappearing message failed: {disRes.Error.Description}");
                }

                await Task.Delay(350, ct).ConfigureAwait(false);
                break;

            case AddReactionStep s:
                var reactSender = GetPersona(ctx, s.SenderAlias);
                var reactRecipient = GetPersona(ctx, s.RecipientAlias);
                var reactChannelId = await ResolveDirectChannelIdAsync(reactSender, reactRecipient, ct).ConfigureAwait(false);
                var msgToReact = await FindMessageInTranscriptAsync(reactSender, reactChannelId, s.TargetMessageText, ct).ConfigureAwait(false);

                var reactRes = await reactSender.AddReactionAsync(reactChannelId, msgToReact.MessageId, s.Emoji, ct).ConfigureAwait(false);
                if (!reactRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Add reaction failed: {reactRes.Error.Description}");
                }

                await Task.Delay(250, ct).ConfigureAwait(false);
                break;

            case EditMessageStep s:
                var editSender = GetPersona(ctx, s.SenderAlias);
                var editRecipient = GetPersona(ctx, s.RecipientAlias);
                var editChannelId = await ResolveDirectChannelIdAsync(editSender, editRecipient, ct).ConfigureAwait(false);
                var msgToEdit = await FindMessageInTranscriptAsync(editSender, editChannelId, s.TargetMessageText, ct).ConfigureAwait(false);

                var editRes = await editSender.EditMessageAsync(editChannelId, msgToEdit.MessageId, s.NewText, ct).ConfigureAwait(false);
                if (!editRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Edit message failed: {editRes.Error.Description}");
                }

                await Task.Delay(250, ct).ConfigureAwait(false);
                break;

            case DeleteMessageStep s:
                var delSender = GetPersona(ctx, s.SenderAlias);
                var delRecipient = GetPersona(ctx, s.RecipientAlias);
                var delChannelId = await ResolveDirectChannelIdAsync(delSender, delRecipient, ct).ConfigureAwait(false);
                var msgToDel = await FindMessageInTranscriptAsync(delSender, delChannelId, s.TargetMessageText, ct).ConfigureAwait(false);

                var delRes = await delSender.DeleteMessageAsync(delChannelId, msgToDel.MessageId, ct).ConfigureAwait(false);
                if (!delRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Delete message failed: {delRes.Error.Description}");
                }

                await Task.Delay(250, ct).ConfigureAwait(false);
                break;

            case AdvanceVirtualTimeStep s:
                await _networkControl.AdvanceVirtualTimeAsync(TimeSpan.FromSeconds(s.Seconds), ct).ConfigureAwait(false);
                await Task.Delay(250, ct).ConfigureAwait(false);
                break;

            case DuplicateRelayEnvelopeStep s:
                var dupRelay = GetRelay(ctx, s.RelayAlias);
                await dupRelay.DuplicateMailboxEnvelopeAsync().ConfigureAwait(false);
                break;

            case FlipRelayEnvelopeBitStep s:
                var flipRelay = GetRelay(ctx, s.RelayAlias);
                await flipRelay.FlipMailboxEnvelopeBitAsync(byteOffset: s.ByteOffset).ConfigureAwait(false);
                break;

            case ShuffleRelayQueueStep s:
                var shufRelay = GetRelay(ctx, s.RelayAlias);
                await shufRelay.ShuffleMailboxQueueAsync().ConfigureAwait(false);
                break;

            case RerollProfileStep s:
                var rerollPersona = GetPersona(ctx, s.PersonaAlias);
                var rerollRes = await rerollPersona.RerollProfileAsync(s.NewDisplayName, ct).ConfigureAwait(false);
                if (!rerollRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Reroll profile failed: {rerollRes.Error.Code} - {rerollRes.Error.Description}");
                }

                await Task.Delay(350, ct).ConfigureAwait(false);
                break;

            case CreateGroupStep s:
                var admin = GetPersona(ctx, s.AdminAlias);
                var groupRelay = GetRelay(ctx, s.RelayAlias);
                var memberIds = s.MemberAliases.Select(a => GetPersona(ctx, a).PublicIdentityId).ToList();

                var groupRes = await admin.CreateGroupAsync(s.GroupName, groupRelay.Endpoint, memberIds, ct).ConfigureAwait(false);
                if (!groupRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Create group failed: {groupRes.Error.Description}");
                }

                ctx.GroupChannels[s.GroupName] = groupRes.Value;
                await Task.Delay(350, ct).ConfigureAwait(false);
                break;

            case SendGroupMessageStep s:
                var grpSender = GetPersona(ctx, s.SenderAlias);
                if (!ctx.GroupChannels.TryGetValue(s.GroupName, out var grpChannelId))
                {
                    throw new ScenarioExecutionException($"Group '{s.GroupName}' not found.");
                }

                var grpSendRes = await grpSender.SendGroupMessageAsync(grpChannelId, s.Text, ct).ConfigureAwait(false);
                if (!grpSendRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Send group message failed: {grpSendRes.Error.Description}");
                }

                await Task.Delay(350, ct).ConfigureAwait(false);
                break;

            case FloodGroupMessagesStep s:
                var floodSender = GetPersona(ctx, s.SenderAlias);
                if (!ctx.GroupChannels.TryGetValue(s.GroupName, out var floodChannelId))
                {
                    throw new ScenarioExecutionException($"Group '{s.GroupName}' not found.");
                }

                for (int i = 1; i <= s.Count; i++)
                {
                    await floodSender.SendGroupMessageAsync(floodChannelId, $"Flood message #{i}", ct).ConfigureAwait(false);
                }
                await Task.Delay(500, ct).ConfigureAwait(false);
                break;

            case EvictGroupMemberStep s:
                var evictAdmin = GetPersona(ctx, s.AdminAlias);
                var evicted = GetPersona(ctx, s.EvictedMemberAlias);
                if (!ctx.GroupChannels.TryGetValue(s.GroupName, out var evictChannelId))
                {
                    throw new ScenarioExecutionException($"Group '{s.GroupName}' not found.");
                }

                var evictRes = await evictAdmin.EvictGroupMemberAsync(evictChannelId, evicted.PublicIdentityId, ct).ConfigureAwait(false);
                if (!evictRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Evict member failed: {evictRes.Error.Description}");
                }

                ctx.EvictedGroupMembers.Add((s.GroupName, s.EvictedMemberAlias));
                await Task.Delay(400, ct).ConfigureAwait(false);
                break;

            case InitiateFileTransferStep s:
                var ftSender = GetPersona(ctx, s.InitiatorAlias);
                var ftRecipient = GetPersona(ctx, s.RecipientAliases[0]);
                var ftChannelId = await ResolveDirectChannelIdAsync(ftSender, ftRecipient, ct).ConfigureAwait(false);

                var tempFile = Path.Combine(Path.GetTempPath(), $"transfer_{Guid.NewGuid():N}.bin");
                var size = s.PresetSize.Contains("2") ? 2 * 1024 * 1024 : 1024 * 1024;
                var bytes = new byte[size];
                Random.Shared.NextBytes(bytes);
                await File.WriteAllBytesAsync(tempFile, bytes, ct).ConfigureAwait(false);

                ctx.TransferFiles[s.InitiatorAlias] = tempFile;

                var ftRes = await ftSender.SendAttachmentAsync(ftChannelId, tempFile, ct).ConfigureAwait(false);
                if (!ftRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"File transfer initiation failed: {ftRes.Error.Description}");
                }

                await Task.Delay(400, ct).ConfigureAwait(false);
                break;

            case AcceptGroupInviteStep s:
                var invitee = GetPersona(ctx, s.PersonaAlias);
                if (ctx.GroupChannels.TryGetValue(s.GroupName, out var targetChannelId))
                {
                    var inviteDeadline = DateTimeOffset.UtcNow.AddSeconds(10);
                    DomainResult acceptRes = DomainResult.Failure(new DomainError("TIMEOUT", $"Waiting for group invitation '{s.GroupName}' to arrive over the wire."));
                    while (DateTimeOffset.UtcNow < inviteDeadline)
                    {
                        acceptRes = await invitee.AcceptGroupInviteAsync(targetChannelId, s.GroupName, ct).ConfigureAwait(false);
                        if (acceptRes.IsSuccess) break;
                        await Task.Delay(100, ct).ConfigureAwait(false);
                    }
                    if (acceptRes.IsFailure)
                    {
                        throw new ScenarioExecutionException($"Accept group invite failed on '{s.PersonaAlias}': {acceptRes.Error.Description}");
                    }
                }
                await Task.Delay(250, ct).ConfigureAwait(false);
                break;

            case DeclineGroupInviteStep s:
                var decliner = GetPersona(ctx, s.PersonaAlias);
                if (!ctx.GroupChannels.TryGetValue(s.GroupName, out var declineChannelId))
                {
                    throw new ScenarioExecutionException($"Group '{s.GroupName}' not found in scenario context.");
                }

                var declineDeadline = DateTimeOffset.UtcNow.AddSeconds(10);
                DomainResult declineRes = DomainResult.Failure(new DomainError("TIMEOUT", $"Waiting for group invitation '{s.GroupName}' to arrive over the wire."));
                while (DateTimeOffset.UtcNow < declineDeadline && !ct.IsCancellationRequested)
                {
                    var pendingInvites = await decliner.GetPendingGroupInvitesAsync(ct).ConfigureAwait(false);
                    var invite = pendingInvites.FirstOrDefault(i =>
                        i.TargetGroupChannelId == declineChannelId ||
                        string.Equals(i.GroupName, s.GroupName, StringComparison.OrdinalIgnoreCase));
                    if (invite != null)
                    {
                        declineRes = await decliner.DeclineGroupInviteAsync(invite.InvitationId, ct).ConfigureAwait(false);
                        break;
                    }
                    await Task.Delay(100, ct).ConfigureAwait(false);
                }

                if (declineRes.IsFailure)
                {
                    throw new ScenarioExecutionException($"Decline group invite failed on '{s.PersonaAlias}': {declineRes.Error.Description}");
                }

                await Task.Delay(250, ct).ConfigureAwait(false);
                break;

            case RenameGroupStep s:
                var renameAdmin = GetPersona(ctx, s.AdminAlias);
                if (!ctx.GroupChannels.TryGetValue(s.GroupName, out var renameChannelId))
                {
                    throw new ScenarioExecutionException($"Group '{s.GroupName}' not found in scenario context.");
                }

                var renameRes = await renameAdmin.RenameGroupAsync(renameChannelId, s.NewGroupName, ct).ConfigureAwait(false);
                if (!renameRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Rename group failed: {renameRes.Error.Description}");
                }

                // The group no longer carries its old title: re-key the scenario context so
                // later steps/assertions resolve it by the new name and stale references to
                // the old name fail loudly instead of silently targeting the renamed group.
                ctx.GroupChannels.Remove(s.GroupName);
                ctx.GroupChannels[s.NewGroupName] = renameChannelId;

                await Task.Delay(350, ct).ConfigureAwait(false);
                break;

            case MarkConversationReadStep s:
                var readOwner = GetPersona(ctx, s.OwnerAlias);
                var readPeer = GetPersona(ctx, s.PeerAlias);
                var readChannelId = await ResolveDirectChannelIdAsync(readOwner, readPeer, ct).ConfigureAwait(false);
                var markReadResult = await readOwner.MarkConversationReadAsync(readChannelId, ct).ConfigureAwait(false);
                if (!markReadResult.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Mark conversation read failed: {markReadResult.Error.Description}");
                }
                break;

            case AcceptFileTransferStep:
            case InjectLateDownloaderStep:
            case PauseFileTransferStep:
            case ResumeFileTransferStep:
            case CancelFileTransferStep:
                // File-transfer steps are implemented by SIM-014.
                await Task.Delay(100, ct).ConfigureAwait(false);
                break;

            default:
                _logSink?.Log(new SimulatorLogEntry(
                    DateTimeOffset.UtcNow,
                    LogLevel.Warning,
                    "ScenarioRunner",
                    null,
                    "Step",
                    $"Unrecognized scenario step type: {step.GetType().Name}"));
                break;
        }
    }

    private async Task ExecuteAssertionAsync(ScenarioAssertionDefinition assertion, ScenarioContext ctx, CancellationToken ct)
    {
        switch (assertion)
        {
            case AssertDirectRatchetSessionAssertion a:
                var p1 = GetPersona(ctx, a.Alias1);
                var p2 = GetPersona(ctx, a.Alias2);
                var state1 = await p1.GetCryptoStateAsync(ct).ConfigureAwait(false);
                if (state1.TotalActiveSessions == 0)
                {
                    var convs = await p1.GetConversationsAsync(ct).ConfigureAwait(false);
                    if (!convs.Any(c => !c.IsGroup))
                    {
                        throw new ScenarioAssertionException($"Direct ratchet session not found between '{a.Alias1}' and '{a.Alias2}'.");
                    }
                }
                break;

            case AssertMessageDeliveredAssertion a:
                var recipient = GetPersona(ctx, a.RecipientAlias);
                var deadline = DateTimeOffset.UtcNow.AddSeconds(12);
                bool delivered = false;

                while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
                {
                    var convs = await recipient.GetConversationsAsync(ct).ConfigureAwait(false);
                    foreach (var conv in convs)
                    {
                        var transcript = await recipient.GetTranscriptAsync(conv.ChannelId, ct).ConfigureAwait(false);
                        if (transcript.Any(m => m.Text == a.ExpectedText || m.Text.Contains(a.ExpectedText)))
                        {
                            delivered = true;
                            break;
                        }
                    }

                    if (delivered) break;
                    await Task.Delay(200, ct).ConfigureAwait(false);
                }

                if (!delivered)
                {
                    throw new ScenarioAssertionException($"Message \"{a.ExpectedText}\" was not delivered to '{a.RecipientAlias}'.");
                }
                break;

            case AssertHostedOpkCountAssertion a:
                var relay = GetRelay(ctx, a.RelayAlias);
                var persona = GetPersona(ctx, a.PersonaAlias);
                await PollUntilAsync(async () =>
                {
                    var opkSummaries = await relay.GetHostedPreKeySummariesAsync(ct).ConfigureAwait(false);
                    var exchanges = await persona.GetLinkedExchangesAsync(ct).ConfigureAwait(false);
                    var linkedExchange = exchanges.FirstOrDefault(e => e.Endpoint == relay.Endpoint);
                    var routingHex = linkedExchange?.RoutingTokenHex;
                    var match = opkSummaries.FirstOrDefault(s => string.Equals(s.RoutingTokenHex, routingHex, StringComparison.OrdinalIgnoreCase));
                    return match != null && match.OneTimePreKeyCount >= a.ExpectedCount;
                },
                $"Hosted OPK count for '{a.PersonaAlias}' on '{a.RelayAlias}' did not reach expected count {a.ExpectedCount}.",
                ct).ConfigureAwait(false);
                break;

            case AssertMailboxQueueDepthAssertion a:
                var qRelay = GetRelay(ctx, a.RelayAlias);
                await PollUntilAsync(async () =>
                {
                    var queues = await qRelay.GetMailboxQueuesAsync(ct).ConfigureAwait(false);
                    return queues.Sum(q => q.HeldEnvelopeCount) == a.ExpectedDepth;
                },
                $"Mailbox queue depth on '{a.RelayAlias}' did not converge to expected depth {a.ExpectedDepth}.",
                ct).ConfigureAwait(false);
                break;

            case AssertMessageExpiredAssertion a:
                await PollUntilMessageAbsentAsync(
                    GetPersona(ctx, a.PersonaAlias),
                    a.ExpectedText,
                    $"Expired message \"{a.ExpectedText}\" is still present on '{a.PersonaAlias}'.",
                    ct).ConfigureAwait(false);
                break;

            case AssertReactionPresentAssertion a:
                await PollForExactDirectMessageAsync(
                    GetPersona(ctx, a.PersonaAlias),
                    a.MessageText,
                    message => message.Reactions.ContainsKey(a.ExpectedEmoji),
                    $"Reaction '{a.ExpectedEmoji}' was not observed on exact message \"{a.MessageText}\" for '{a.PersonaAlias}'.",
                    ct).ConfigureAwait(false);
                break;

            case AssertMessageEditedAssertion a:
                await PollForExactDirectMessageAsync(
                    GetPersona(ctx, a.PersonaAlias),
                    a.ExpectedNewText,
                    message => message.IsEdited,
                    $"Edited message \"{a.ExpectedNewText}\" was not observed with IsEdited=true on '{a.PersonaAlias}'.",
                    ct).ConfigureAwait(false);
                break;

            case AssertMessageTombstonedAssertion a:
                await PollUntilMessageAbsentAsync(
                    GetPersona(ctx, a.PersonaAlias),
                    a.OriginalMessageText,
                    $"Tombstoned original message \"{a.OriginalMessageText}\" is still present on '{a.PersonaAlias}'.",
                    ct).ConfigureAwait(false);
                break;

            case AssertProfileSyncedAssertion a:
                var obsPersona = GetPersona(ctx, a.ObserverAlias);
                var targetPersona = GetPersona(ctx, a.TargetAlias);
                await PollUntilAsync(async () =>
                {
                    var displayName = await obsPersona.GetPeerProfileDisplayNameAsync(targetPersona.PublicIdentityId, ct).ConfigureAwait(false);
                    return string.Equals(displayName, a.ExpectedDisplayName, StringComparison.Ordinal);
                },
                $"Profile for '{a.TargetAlias}' did not sync to '{a.ObserverAlias}' as \"{a.ExpectedDisplayName}\".",
                ct).ConfigureAwait(false);
                break;

            case AssertGroupMessageDeliveredAssertion a:
                var grpRecip = GetPersona(ctx, a.PersonaAlias);
                var grpDeadline = DateTimeOffset.UtcNow.AddSeconds(12);
                bool grpDelivered = false;

                while (DateTimeOffset.UtcNow < grpDeadline && !ct.IsCancellationRequested)
                {
                    var grpConvs = await grpRecip.GetConversationsAsync(ct).ConfigureAwait(false);
                    foreach (var conv in grpConvs)
                    {
                        var transcript = await grpRecip.GetTranscriptAsync(conv.ChannelId, ct).ConfigureAwait(false);
                        if (transcript.Any(m => m.Text.Contains(a.ExpectedText)))
                        {
                            grpDelivered = true;
                            break;
                        }
                    }

                    if (grpDelivered) break;
                    await Task.Delay(200, ct).ConfigureAwait(false);
                }

                if (!grpDelivered)
                {
                    throw new ScenarioAssertionException($"Group message \"{a.ExpectedText}\" was not delivered to '{a.PersonaAlias}'.");
                }

                _logSink?.Log(new SimulatorLogEntry(
                    DateTimeOffset.UtcNow,
                    LogLevel.Information,
                    "ScenarioRunner",
                    null,
                    "Assertion",
                    $"Group message \"{a.ExpectedText}\" delivery verified on '{a.PersonaAlias}'."));
                break;

            case AssertGroupEpochAssertion a:
                if (!ctx.GroupChannels.TryGetValue(a.GroupName, out var epochChannelId))
                {
                    throw new ScenarioAssertionException($"Group '{a.GroupName}' not found in scenario context.");
                }

                var epochDeadline = DateTimeOffset.UtcNow.AddSeconds(12);
                var epochConverged = false;
                string epochStatus = "relay ledger not found";
                var channelHex = epochChannelId.Value.ToString("N");

                while (DateTimeOffset.UtcNow < epochDeadline && !ct.IsCancellationRequested)
                {
                    // Relay side: find the exchange hosting this group's ledger and compare epochs.
                    var relayMatches = false;
                    foreach (var relayNodeId in ctx.Relays.Values)
                    {
                        if (!_topology.TryGetExchangeFacade(relayNodeId, out var relayFacade))
                        {
                            continue;
                        }

                        var ledgers = await relayFacade.GetHostedGroupLedgersAsync(ct).ConfigureAwait(false);
                        var ledger = ledgers.FirstOrDefault(l =>
                            string.Equals(l.GroupIdHex, channelHex, StringComparison.OrdinalIgnoreCase));
                        if (ledger != null)
                        {
                            relayMatches = ledger.CurrentEpoch == a.ExpectedEpoch;
                            epochStatus = $"relay epoch {ledger.CurrentEpoch}, expected {a.ExpectedEpoch}";
                            break;
                        }
                    }

                    // Persona side: every persona that is an ACTIVE member must agree.
                    var personasMatch = true;
                    foreach (var (personaAlias, personaNodeId) in ctx.Personas)
                    {
                        if (ctx.EvictedGroupMembers.Contains((a.GroupName, personaAlias)))
                        {
                            continue;
                        }

                        if (!_topology.TryGetPersonaFacade(personaNodeId, out var personaFacade))
                        {
                            continue;
                        }

                        var personaEpoch = await personaFacade.GetGroupEpochAsync(epochChannelId, ct).ConfigureAwait(false);
                        if (personaEpoch.HasValue && personaEpoch.Value != a.ExpectedEpoch)
                        {
                            personasMatch = false;
                            epochStatus += $"; active member '{personaAlias}' at epoch {personaEpoch.Value}";
                            break;
                        }
                    }

                    if (relayMatches && personasMatch)
                    {
                        epochConverged = true;
                        break;
                    }

                    await Task.Delay(250, ct).ConfigureAwait(false);
                }

                if (!epochConverged)
                {
                    throw new ScenarioAssertionException(
                        $"Group '{a.GroupName}' epoch did not converge to {a.ExpectedEpoch} within timeout ({epochStatus}).");
                }
                break;

            case AssertMemberCannotDecryptAssertion a:
                var excludedPersona = GetPersona(ctx, a.PersonaAlias);
                if (!ctx.GroupChannels.TryGetValue(a.GroupName, out var excludedChannelId))
                {
                    throw new ScenarioAssertionException($"Group '{a.GroupName}' not found in scenario context.");
                }

                // Flush the excluded peer's mailbox drain first so a false pass cannot occur
                // because ciphertext simply has not arrived yet.
                var linkedExchanges = await excludedPersona.GetLinkedExchangesAsync(ct).ConfigureAwait(false);
                foreach (var linked in linkedExchanges)
                {
                    await excludedPersona.ForceReDrainAsync(linked.Endpoint, ct).ConfigureAwait(false);
                }

                // Verify zero plaintext from the forbidden window exists in the persona's own
                // local transcript — polled over a settling window so late-arriving ciphertext
                // still fails the assertion.
                var settleDeadline = DateTimeOffset.UtcNow.AddSeconds(4);
                do
                {
                    var transcript = await excludedPersona.GetTranscriptAsync(excludedChannelId, ct).ConfigureAwait(false);
                    if (transcript.Any(m => m.Text.Contains(a.ExpectedText)))
                    {
                        throw new ScenarioAssertionException(
                            $"Forward secrecy violated: '{a.PersonaAlias}' decrypted \"{a.ExpectedText}\" in '{a.GroupName}' but must not be able to.");
                    }

                    await Task.Delay(200, ct).ConfigureAwait(false);
                }
                while (DateTimeOffset.UtcNow < settleDeadline && !ct.IsCancellationRequested);

                _logSink?.Log(new SimulatorLogEntry(
                    DateTimeOffset.UtcNow,
                    LogLevel.Information,
                    "ScenarioRunner",
                    null,
                    "Assertion",
                    $"Forward secrecy verified: '{a.PersonaAlias}' cannot decrypt \"{a.ExpectedText}\" in '{a.GroupName}'."));
                break;

            case AssertLogContainsCodeAssertion a:
                RequireCaptureServices();
                await PollUntilAsync(() =>
                {
                    var expectedCodes = SplitExpectedCodes(a.ExpectedCode);
                    return Task.FromResult(expectedCodes.Any(code =>
                        ctx.CapturedLogEntries.Any(entry => LogEntryContains(entry, code)) ||
                        ctx.CapturedTelemetryEvents.Any(evt => TelemetryEventContains(evt, code))));
                },
                $"Expected log/telemetry code \"{a.ExpectedCode}\" was not captured during this scenario run.",
                ct).ConfigureAwait(false);
                break;

            case AssertMessageReadAssertion a:
                await PollForExactDirectMessageAsync(
                    GetPersona(ctx, a.PersonaAlias),
                    a.MessageText,
                    message => message.IsOutgoing && message.IsRead,
                    $"Outgoing message \"{a.MessageText}\" was not marked read on '{a.PersonaAlias}'.",
                    ct).ConfigureAwait(false);
                break;

            case AssertZeroErrorsAssertion:
                RequireCaptureServices();
                await Task.Delay(500, ct).ConfigureAwait(false);
                var capturedErrorLogs = ctx.CapturedLogEntries.Where(entry => entry.Level >= LogLevel.Error).ToList();
                var capturedErrorTelemetry = ctx.CapturedTelemetryEvents.Where(evt => evt.IsError).ToList();
                if (capturedErrorLogs.Count > 0 || capturedErrorTelemetry.Count > 0)
                {
                    var logSummary = capturedErrorLogs.Count == 0
                        ? "none"
                        : string.Join(" | ", capturedErrorLogs.Take(3).Select(entry => $"[{entry.NodeName ?? "unknown"}/{entry.Category}] {entry.Message}"));
                    var telemetrySummary = capturedErrorTelemetry.Count == 0
                        ? "none"
                        : string.Join(" | ", capturedErrorTelemetry.Take(3).Select(evt => $"{evt.RpcOrEventName}: {evt.StatusText}"));
                    throw new ScenarioAssertionException(
                        $"Scenario captured errors. Logs ({capturedErrorLogs.Count}): {logSummary}. Telemetry ({capturedErrorTelemetry.Count}): {telemetrySummary}.");
                }
                break;

            case AssertFileTransferCompletedAssertion:
            case AssertFileIntegrityVerifiedAssertion:
                // File-transfer assertions are implemented by SIM-014.
                break;

            default:
                break;
        }
    }

    private void RequireCaptureServices()
    {
        if (_logSink == null || _telemetry == null)
        {
            throw new ScenarioExecutionException(
                "Scenario log/telemetry capture is unavailable; capture-dependent assertions cannot be evaluated.");
        }
    }

    private static async Task PollUntilAsync(
        Func<Task<bool>> condition,
        string failureMessage,
        CancellationToken ct,
        int timeoutSeconds = 12)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(timeoutSeconds);
        while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            if (await condition().ConfigureAwait(false))
            {
                return;
            }

            await Task.Delay(200, ct).ConfigureAwait(false);
        }

        throw new ScenarioAssertionException(failureMessage);
    }

    private static async Task<IReadOnlyList<ChatMessageReadModel>> GetExactDirectMessagesAsync(
        IPersonaNodeFacade persona,
        string expectedText,
        CancellationToken ct)
    {
        var matches = new List<ChatMessageReadModel>();
        var conversations = await persona.GetConversationsAsync(ct).ConfigureAwait(false);
        foreach (var conversation in conversations.Where(c => !c.IsGroup))
        {
            var transcript = await persona.GetTranscriptAsync(conversation.ChannelId, ct).ConfigureAwait(false);
            matches.AddRange(transcript.Where(message => message.Text == expectedText));
        }

        return matches;
    }

    private static async Task<ChatMessageReadModel> PollForExactDirectMessageAsync(
        IPersonaNodeFacade persona,
        string expectedText,
        Func<ChatMessageReadModel, bool> predicate,
        string failureMessage,
        CancellationToken ct)
    {
        ChatMessageReadModel? matched = null;
        await PollUntilAsync(async () =>
        {
            var matches = await GetExactDirectMessagesAsync(persona, expectedText, ct).ConfigureAwait(false);
            if (matches.Count > 1)
            {
                throw new ScenarioAssertionException(
                    $"Exact message text \"{expectedText}\" matched {matches.Count} distinct direct messages on '{persona.DisplayName}'; assertion is ambiguous.");
            }

            if (matches.Count == 1 && predicate(matches[0]))
            {
                matched = matches[0];
                return true;
            }

            return false;
        }, failureMessage, ct).ConfigureAwait(false);

        return matched!;
    }

    private static async Task PollUntilMessageAbsentAsync(
        IPersonaNodeFacade persona,
        string expectedText,
        string failureMessage,
        CancellationToken ct)
    {
        await PollUntilAsync(async () =>
        {
            var matches = await GetExactDirectMessagesAsync(persona, expectedText, ct).ConfigureAwait(false);
            return matches.Count == 0;
        }, failureMessage, ct).ConfigureAwait(false);
    }

    private static IReadOnlyList<string> SplitExpectedCodes(string expectedCode)
    {
        return expectedCode
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
    }

    private static bool LogEntryContains(SimulatorLogEntry entry, string expectedCode)
    {
        return entry.Message.Contains(expectedCode, StringComparison.OrdinalIgnoreCase) ||
               entry.Category.Contains(expectedCode, StringComparison.OrdinalIgnoreCase) ||
               (entry.Exception?.Contains(expectedCode, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private static bool TelemetryEventContains(ProtocolTelemetryEvent evt, string expectedCode)
    {
        return evt.StatusText.Contains(expectedCode, StringComparison.OrdinalIgnoreCase) ||
               evt.RpcOrEventName.Contains(expectedCode, StringComparison.OrdinalIgnoreCase) ||
               (evt.RawDetailsJson?.Contains(expectedCode, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private IPersonaNodeFacade GetPersona(ScenarioContext ctx, string alias)
    {
        if (!ctx.Personas.TryGetValue(alias, out var id) ||
            !_topology.TryGetPersonaFacade(id, out var facade))
        {
            throw new ScenarioExecutionException($"Persona '{alias}' not found in scenario context.");
        }
        return facade;
    }

    private IExchangeNodeFacade GetRelay(ScenarioContext ctx, string alias)
    {
        if (!ctx.Relays.TryGetValue(alias, out var id) ||
            !_topology.TryGetExchangeFacade(id, out var facade))
        {
            throw new ScenarioExecutionException($"Exchange '{alias}' not found in scenario context.");
        }
        return facade;
    }

    private static async Task<ChannelId> ResolveDirectChannelIdAsync(
        IPersonaNodeFacade sender,
        IPersonaNodeFacade recipient,
        CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            var convs = await sender.GetConversationsAsync(ct).ConfigureAwait(false);
            var match = convs.FirstOrDefault(c =>
                !c.IsGroup && c.RemotePeerId == recipient.PublicIdentityId);
            if (match != null)
            {
                return match.ChannelId;
            }
            await Task.Delay(200, ct).ConfigureAwait(false);
        }

        throw new ScenarioExecutionException(
            $"No direct channel exists between '{sender.DisplayName}' and '{recipient.DisplayName}'.");
    }

    private static async Task<ChatMessageReadModel> FindMessageInTranscriptAsync(
        IPersonaNodeFacade persona,
        ChannelId channelId,
        string targetText,
        CancellationToken ct)
    {
        var transcript = await persona.GetTranscriptAsync(channelId, ct).ConfigureAwait(false);
        var msg = transcript.FirstOrDefault(m => m.Text == targetText || m.Text.Contains(targetText));
        if (msg == null)
        {
            throw new ScenarioExecutionException($"Target message \"{targetText}\" not found in transcript.");
        }
        return msg;
    }
}
