namespace Percolator.Simulator.Features.Scenarios;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Percolator.Apps.FileTransfer.Domain.ManifestManagement;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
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
    public string? TransferTempRoot { get; set; }
    public string? TransferSourceRoot { get; set; }
    public string? TransferInitiatorAlias { get; set; }
    public ChannelId? TransferChannelId { get; set; }
    public string? TransferBundleName { get; set; }
    public Dictionary<string, string> TransferFileHashes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> TransferDestinationFolders { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> DownloadRateLimitedAliases { get; } = new(StringComparer.OrdinalIgnoreCase);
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
        foreach (var lateJoinerStep in scenario.Steps.OfType<InjectLateDownloaderStep>())
        {
            ctx.DownloadRateLimitedAliases.Add(lateJoinerStep.ActiveDownloaderAlias);
        }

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
            CleanupTransferTempRoot(ctx);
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

                // While the target's drain is paused (stealth/muted), the handshake stays
                // spooled on the relay — the request can only surface after unmuting, and
                // ApprovePendingHandshakeStep re-awaits it. Only converge-wait when live.
                if (target.IsDrainActive.CurrentValue)
                {
                    await WaitForStepAsync(
                        target,
                        async c => (await target.GetPendingInboundRequestsAsync(c).ConfigureAwait(false))
                            .Any(p => p.RequesterId == initiator.PublicIdentityId),
                        $"inbound handshake request from '{s.InitiatorAlias}' on '{s.TargetAlias}'",
                        ct).ConfigureAwait(false);
                }
                break;

            case ApprovePendingHandshakeStep s:
                var owner = GetPersona(ctx, s.OwnerAlias);
                var sender = GetPersona(ctx, s.SenderAlias);

                await WaitForStepAsync(
                    owner,
                    async c => (await owner.GetPendingInboundRequestsAsync(c).ConfigureAwait(false))
                        .Any(p => p.RequesterId == sender.PublicIdentityId),
                    $"inbound request from '{s.SenderAlias}' to arrive on '{s.OwnerAlias}'",
                    ct).ConfigureAwait(false);

                var approveRes = await owner.ApproveInboundRequestAsync(sender.PublicIdentityId, ct).ConfigureAwait(false);
                if (!approveRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Approve handshake failed: {approveRes.Error.Description}");
                }

                await WaitForStepAsync(
                    sender,
                    async c => (await sender.GetConversationsAsync(c).ConfigureAwait(false)).Any(),
                    $"active conversation on '{s.SenderAlias}' after approval",
                    ct).ConfigureAwait(false);
                break;

            case RejectPendingHandshakeStep s:
                var rejOwner = GetPersona(ctx, s.OwnerAlias);
                var rejSender = GetPersona(ctx, s.SenderAlias);

                await WaitForStepAsync(
                    rejOwner,
                    async c => (await rejOwner.GetPendingInboundRequestsAsync(c).ConfigureAwait(false))
                        .Any(p => p.RequesterId == rejSender.PublicIdentityId),
                    $"inbound request from '{s.SenderAlias}' to arrive on '{s.OwnerAlias}'",
                    ct).ConfigureAwait(false);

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

                await WaitForDirectTranscriptStateAsync(
                    msgRecipient,
                    msgSender.PublicIdentityId,
                    transcript => transcript.Any(m => m.Text == s.Text || m.Text.Contains(s.Text)),
                    $"message delivery to '{s.RecipientAlias}'",
                    ct).ConfigureAwait(false);
                break;

            case SendDisappearingMessageStep s:
                var disSender = GetPersona(ctx, s.SenderAlias);
                var disRecipient = GetPersona(ctx, s.RecipientAlias);
                var disChannelId = await ResolveDirectChannelIdAsync(disSender, disRecipient, ct).ConfigureAwait(false);

                var enableTimerRes = await disSender.SetDisappearingTimerAsync(
                    disChannelId,
                    (uint)s.ExpireAfterSeconds,
                    ct).ConfigureAwait(false);
                if (!enableTimerRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Enable disappearing timer failed: {enableTimerRes.Error.Description}");
                }

                var disRes = await disSender.SendDirectMessageAsync(
                    disChannelId,
                    s.Text,
                    ct: ct).ConfigureAwait(false);

                if (!disRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Send disappearing message failed: {disRes.Error.Description}");
                }

                // Disable channel timer immediately after sending so subsequent messages on this
                // channel (e.g. tombstoned messages in Scenario 04) do not inherit the 60s expiry.
                var disableTimerRes = await disSender.SetDisappearingTimerAsync(
                    disChannelId,
                    null,
                    ct).ConfigureAwait(false);
                if (!disableTimerRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Disable disappearing timer failed: {disableTimerRes.Error.Description}");
                }

                await WaitForDirectTranscriptStateAsync(
                    disRecipient,
                    disSender.PublicIdentityId,
                    transcript => transcript.Any(m => m.Text == s.Text || m.Text.Contains(s.Text)),
                    $"disappearing message delivery to '{s.RecipientAlias}'",
                    ct).ConfigureAwait(false);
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

                await WaitForDirectTranscriptStateAsync(
                    reactRecipient,
                    reactSender.PublicIdentityId,
                    transcript => transcript.Any(m => m.Text == s.TargetMessageText && m.Reactions.ContainsKey(s.Emoji)),
                    $"reaction '{s.Emoji}' propagation to '{s.RecipientAlias}'",
                    ct).ConfigureAwait(false);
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

                await WaitForDirectTranscriptStateAsync(
                    editRecipient,
                    editSender.PublicIdentityId,
                    transcript => transcript.Any(m => m.IsEdited && (m.Text == s.NewText || m.Text.Contains(s.NewText))),
                    $"edit propagation to '{s.RecipientAlias}'",
                    ct).ConfigureAwait(false);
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

                await WaitForDirectTranscriptStateAsync(
                    delRecipient,
                    delSender.PublicIdentityId,
                    transcript => !transcript.Any(m => m.Text == s.TargetMessageText),
                    $"tombstone propagation to '{s.RecipientAlias}'",
                    ct).ConfigureAwait(false);
                break;

            case AdvanceVirtualTimeStep s:
                await _networkControl.AdvanceVirtualTimeAsync(TimeSpan.FromSeconds(s.Seconds), ct).ConfigureAwait(false);
                await DrainAllPersonasAsync(ctx, ct).ConfigureAwait(false);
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

                if (s.NewDisplayName != null)
                {
                    foreach (var (alias, nodeId) in ctx.Personas)
                    {
                        if (string.Equals(alias, s.PersonaAlias, StringComparison.OrdinalIgnoreCase) ||
                            !_topology.TryGetPersonaFacade(nodeId, out var observer))
                        {
                            continue;
                        }

                        await WaitForStepAsync(
                            observer,
                            async c => string.Equals(
                                await observer.GetPeerProfileDisplayNameAsync(rerollPersona.PublicIdentityId, c).ConfigureAwait(false),
                                s.NewDisplayName,
                                StringComparison.Ordinal),
                            $"profile name sync of '{s.PersonaAlias}' to '{alias}'",
                            ct,
                            timeoutSeconds: 15).ConfigureAwait(false);
                    }
                }
                else
                {
                    await DrainAllPersonasAsync(ctx, ct).ConfigureAwait(false);
                }
                break;

            case CreateGroupStep s:
                var admin = GetPersona(ctx, s.AdminAlias);
                var groupRelay = GetRelay(ctx, s.RelayAlias);
                var memberIds = s.MemberAliases.Select(a => GetPersona(ctx, a).PublicIdentityId).ToList();

                var groupRes = await admin.CreateGroupAsync(s.GroupName, groupRelay.Endpoint, memberIds, ct: ct).ConfigureAwait(false);
                if (!groupRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Create group failed: {groupRes.Error.Description}");
                }

                ctx.GroupChannels[s.GroupName] = groupRes.Value;
                foreach (var memberAlias in s.MemberAliases)
                {
                    var member = GetPersona(ctx, memberAlias);
                    await WaitForStepAsync(
                        member,
                        async c =>
                            (await member.GetPendingGroupInvitesAsync(c).ConfigureAwait(false))
                                .Any(i => i.TargetGroupChannelId == groupRes.Value) ||
                            (await member.GetGroupEpochAsync(groupRes.Value, c).ConfigureAwait(false)) is >= 1,
                        $"group invitation '{s.GroupName}' arrival on '{memberAlias}'",
                        ct,
                        timeoutSeconds: 15).ConfigureAwait(false);
                }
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

                await WaitForGroupMessageAsync(
                    ctx, s.GroupName, grpChannelId, s.SenderAlias,
                    m => m.Text == s.Text || m.Text.Contains(s.Text),
                    $"group message delivery for '{s.GroupName}'",
                    ct).ConfigureAwait(false);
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
                await WaitForGroupMessageAsync(
                    ctx, s.GroupName, floodChannelId, s.SenderAlias,
                    m => m.Text == $"Flood message #{s.Count}",
                    $"flood message #{s.Count} delivery for '{s.GroupName}'",
                    ct).ConfigureAwait(false);
                break;

            case EvictGroupMemberStep s:
                var evictAdmin = GetPersona(ctx, s.AdminAlias);
                var evicted = GetPersona(ctx, s.EvictedMemberAlias);
                if (!ctx.GroupChannels.TryGetValue(s.GroupName, out var evictChannelId))
                {
                    throw new ScenarioExecutionException($"Group '{s.GroupName}' not found.");
                }

                var preEvictEpochs = new Dictionary<string, ulong?>(StringComparer.OrdinalIgnoreCase);
                foreach (var (memberAlias, memberNodeId) in ctx.Personas)
                {
                    if (string.Equals(memberAlias, s.EvictedMemberAlias, StringComparison.OrdinalIgnoreCase) ||
                        !_topology.TryGetPersonaFacade(memberNodeId, out var memberFacade))
                    {
                        continue;
                    }

                    var memberConvs = await memberFacade.GetConversationsAsync(ct).ConfigureAwait(false);
                    if (memberConvs.Any(ch => ch.ChannelId == evictChannelId))
                    {
                        preEvictEpochs[memberAlias] = await memberFacade.GetGroupEpochAsync(evictChannelId, ct).ConfigureAwait(false);
                    }
                }

                var evictRes = await evictAdmin.EvictGroupMemberAsync(evictChannelId, evicted.PublicIdentityId, ct).ConfigureAwait(false);
                if (!evictRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Evict member failed: {evictRes.Error.Description}");
                }

                ctx.EvictedGroupMembers.Add((s.GroupName, s.EvictedMemberAlias));
                foreach (var (memberAlias, preEpoch) in preEvictEpochs)
                {
                    var member = GetPersona(ctx, memberAlias);
                    await WaitForStepAsync(
                        member,
                        async c => (await member.GetGroupEpochAsync(evictChannelId, c).ConfigureAwait(false)) is { } epoch
                            && (preEpoch is ulong pre ? epoch > pre : true),
                        $"epoch rotation past {preEpoch?.ToString() ?? "none"} on '{memberAlias}' after evicting '{s.EvictedMemberAlias}'",
                        ct,
                        timeoutSeconds: 15).ConfigureAwait(false);
                }
                break;

            case InitiateFileTransferStep s:
                var ftSender = GetPersona(ctx, s.InitiatorAlias);

                foreach (var personaAlias in ctx.Personas.Keys)
                {
                    await GetPersona(ctx, personaAlias).SetFileTransferIngressEnabledAsync(true, ct).ConfigureAwait(false);
                }

                ChannelId ftChannelId;
                if (!string.IsNullOrWhiteSpace(s.GroupName))
                {
                    if (!ctx.GroupChannels.TryGetValue(s.GroupName, out ftChannelId))
                    {
                        throw new ScenarioExecutionException($"Group '{s.GroupName}' not found in scenario context.");
                    }
                }
                else
                {
                    var ftRecipient = GetPersona(ctx, s.RecipientAliases[0]);
                    ftChannelId = await ResolveDirectChannelIdAsync(ftSender, ftRecipient, ct).ConfigureAwait(false);
                }

                await EnsureTransferFixtureAsync(ctx, ct).ConfigureAwait(false);
                foreach (var recipientAlias in s.RecipientAliases)
                {
                    GetOrCreateTransferDestination(ctx, recipientAlias);
                }

                const string bundleName = "SwarmTransferBundle";
                var relativePaths = ctx.TransferFileHashes.Keys
                    .OrderBy(path => path, StringComparer.Ordinal)
                    .Select(SanitizedRelativePath.Parse)
                    .ToList();

                var ftRes = await ftSender.InitiateFileTransferAsync(
                    ftChannelId,
                    RootDirectoryPath.Parse(ctx.TransferSourceRoot!),
                    relativePaths,
                    RootBundleName.Parse(bundleName),
                    ct).ConfigureAwait(false);
                if (!ftRes.IsSuccess)
                {
                    throw new ScenarioExecutionException($"File transfer initiation failed: {ftRes.Error.Code} - {ftRes.Error.Description}");
                }

                ctx.TransferInitiatorAlias = s.InitiatorAlias;
                ctx.TransferChannelId = ftChannelId;
                ctx.TransferBundleName = bundleName;
                break;

            case AcceptGroupInviteStep s:
                var invitee = GetPersona(ctx, s.PersonaAlias);
                if (ctx.GroupChannels.TryGetValue(s.GroupName, out var targetChannelId))
                {
                    await WaitForStepAsync(
                        invitee,
                        async c => (await invitee.GetPendingGroupInvitesAsync(c).ConfigureAwait(false))
                            .Any(i => i.TargetGroupChannelId == targetChannelId ||
                                      string.Equals(i.GroupName, s.GroupName, StringComparison.OrdinalIgnoreCase)),
                        $"group invitation '{s.GroupName}' arrival on '{s.PersonaAlias}'",
                        ct).ConfigureAwait(false);

                    var acceptRes = await invitee.AcceptGroupInviteAsync(targetChannelId, s.GroupName, ct).ConfigureAwait(false);
                    if (acceptRes.IsFailure)
                    {
                        throw new ScenarioExecutionException($"Accept group invite failed on '{s.PersonaAlias}': {acceptRes.Error.Description}");
                    }

                    await WaitForStepAsync(
                        invitee,
                        async c => (await invitee.GetGroupEpochAsync(targetChannelId, c).ConfigureAwait(false)) is >= 1,
                        $"group membership activation on '{s.PersonaAlias}' for '{s.GroupName}'",
                        ct,
                        timeoutSeconds: 15).ConfigureAwait(false);

                    // The invitee's local activation does not close the roster window: every
                    // already-active member must have applied the roster change promoting the
                    // invitee, or a following send encrypts against a stale membership view.
                    foreach (var (memberAlias, memberNodeId) in ctx.Personas)
                    {
                        if (string.Equals(memberAlias, s.PersonaAlias, StringComparison.OrdinalIgnoreCase) ||
                            ctx.EvictedGroupMembers.Contains((s.GroupName, memberAlias)) ||
                            !_topology.TryGetPersonaFacade(memberNodeId, out var memberFacade) ||
                            !memberFacade.IsDrainActive.CurrentValue)
                        {
                            continue;
                        }

                        var currentMembers = await memberFacade.GetGroupMembersAsync(targetChannelId, ct).ConfigureAwait(false);
                        if (!currentMembers.Any(m => m.MemberId == memberFacade.PublicIdentityId && m.State is MembershipState.Active))
                        {
                            continue;
                        }

                        await WaitForStepAsync(
                            memberFacade,
                            async c => (await memberFacade.GetGroupMembersAsync(targetChannelId, c).ConfigureAwait(false))
                                .Any(m => m.MemberId == invitee.PublicIdentityId && m.State is MembershipState.Active),
                            $"roster convergence on '{memberAlias}' for invitee '{s.PersonaAlias}' in '{s.GroupName}'",
                            ct,
                            timeoutSeconds: 15).ConfigureAwait(false);
                    }
                }
                break;

            case DeclineGroupInviteStep s:
                var decliner = GetPersona(ctx, s.PersonaAlias);
                if (!ctx.GroupChannels.TryGetValue(s.GroupName, out var declineChannelId))
                {
                    throw new ScenarioExecutionException($"Group '{s.GroupName}' not found in scenario context.");
                }

                await WaitForStepAsync(
                    decliner,
                    async c => (await decliner.GetPendingGroupInvitesAsync(c).ConfigureAwait(false))
                        .Any(i => i.TargetGroupChannelId == declineChannelId ||
                                  string.Equals(i.GroupName, s.GroupName, StringComparison.OrdinalIgnoreCase)),
                    $"group invitation '{s.GroupName}' arrival on '{s.PersonaAlias}'",
                    ct).ConfigureAwait(false);

                var pendingInvites = await decliner.GetPendingGroupInvitesAsync(ct).ConfigureAwait(false);
                var invite = pendingInvites.FirstOrDefault(i =>
                    i.TargetGroupChannelId == declineChannelId ||
                    string.Equals(i.GroupName, s.GroupName, StringComparison.OrdinalIgnoreCase));
                if (invite == null)
                {
                    throw new ScenarioExecutionException($"Group invitation '{s.GroupName}' disappeared before '{s.PersonaAlias}' could decline it.");
                }

                var declineRes = await decliner.DeclineGroupInviteAsync(invite.InvitationId, ct).ConfigureAwait(false);
                if (declineRes.IsFailure)
                {
                    throw new ScenarioExecutionException($"Decline group invite failed on '{s.PersonaAlias}': {declineRes.Error.Description}");
                }

                await WaitForStepAsync(
                    decliner,
                    async c => !(await decliner.GetPendingGroupInvitesAsync(c).ConfigureAwait(false))
                        .Any(i => i.InvitationId == invite.InvitationId),
                    $"declined invitation '{s.GroupName}' to clear on '{s.PersonaAlias}'",
                    ct).ConfigureAwait(false);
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

                foreach (var (memberAlias, memberNodeId) in ctx.Personas)
                {
                    if (string.Equals(memberAlias, s.AdminAlias, StringComparison.OrdinalIgnoreCase) ||
                        ctx.EvictedGroupMembers.Contains((s.GroupName, memberAlias)) ||
                        !_topology.TryGetPersonaFacade(memberNodeId, out var memberFacade))
                    {
                        continue;
                    }

                    var memberConvs = await memberFacade.GetConversationsAsync(ct).ConfigureAwait(false);
                    if (!memberConvs.Any(ch => ch.ChannelId == renameChannelId))
                    {
                        continue;
                    }

                    await WaitForStepAsync(
                        memberFacade,
                        async c => (await memberFacade.GetConversationsAsync(c).ConfigureAwait(false))
                            .Any(ch => ch.ChannelId == renameChannelId && ch.Title == s.NewGroupName),
                        $"group rename to '{s.NewGroupName}' observed on '{memberAlias}'",
                        ct).ConfigureAwait(false);
                }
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

            case AcceptFileTransferStep s:
                var acceptingRecipient = GetPersona(ctx, s.RecipientAlias);
                var pendingOffer = await WaitForMatchingPendingOfferAsync(acceptingRecipient, ctx, s.RecipientAlias, ct).ConfigureAwait(false);

                if (ctx.DownloadRateLimitedAliases.Contains(s.RecipientAlias))
                {
                    await acceptingRecipient.SetDownloadRateLimitAsync(196_608, ct).ConfigureAwait(false);
                }

                var acceptDestination = RootDirectoryPath.Parse(GetOrCreateTransferDestination(ctx, s.RecipientAlias));
                var acceptResult = await acceptingRecipient.AcceptFileTransferAsync(pendingOffer.SessionId, acceptDestination, ct).ConfigureAwait(false);
                if (!acceptResult.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Accept file transfer failed on '{s.RecipientAlias}': {acceptResult.Error.Code} - {acceptResult.Error.Description}");
                }
                break;

            case InjectLateDownloaderStep s:
                var activeDownloader = GetPersona(ctx, s.ActiveDownloaderAlias);
                await PollUntilAsync(
                    activeDownloader.Events,
                    async c =>
                {
                    var matches = GetScenarioTransferMatches(await activeDownloader.GetFileTransfersAsync(c).ConfigureAwait(false), ctx);
                    if (matches.Count > 1)
                    {
                        throw new ScenarioExecutionException($"Active downloader '{s.ActiveDownloaderAlias}' has {matches.Count} matching file-transfer sessions; progress threshold is ambiguous.");
                    }

                    if (matches.Count == 0)
                    {
                        return false;
                    }

                    var transfer = matches[0];
                    return transfer.TotalBytes.Bytes > 0 &&
                           (double)transfer.DownloadedBytes.Bytes / transfer.TotalBytes.Bytes >= s.ProgressThreshold;
                },
                $"Active downloader '{s.ActiveDownloaderAlias}' did not reach file-transfer progress threshold {s.ProgressThreshold:P0}.",
                ct,
                timeoutSeconds: 30).ConfigureAwait(false);

                var lateJoiner = GetPersona(ctx, s.LateJoinerAlias);
                var lateOffer = await WaitForMatchingPendingOfferAsync(lateJoiner, ctx, s.LateJoinerAlias, ct).ConfigureAwait(false);
                var lateDestination = RootDirectoryPath.Parse(GetOrCreateTransferDestination(ctx, s.LateJoinerAlias));
                var lateAcceptResult = await lateJoiner.AcceptFileTransferAsync(lateOffer.SessionId, lateDestination, ct).ConfigureAwait(false);
                if (!lateAcceptResult.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Late downloader '{s.LateJoinerAlias}' failed to accept file transfer: {lateAcceptResult.Error.Code} - {lateAcceptResult.Error.Description}");
                }

                if (ctx.DownloadRateLimitedAliases.Remove(s.ActiveDownloaderAlias))
                {
                    await activeDownloader.SetDownloadRateLimitAsync(null, ct).ConfigureAwait(false);
                }
                break;

            case PauseFileTransferStep s:
                var pausePersona = GetPersona(ctx, s.PersonaAlias);
                var pauseTarget = await GetSingleActiveTransferAsync(pausePersona, s.PersonaAlias, ct).ConfigureAwait(false);
                var pauseResult = await pausePersona.PauseFileTransferAsync(pauseTarget.SessionId, ct).ConfigureAwait(false);
                if (!pauseResult.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Pause file transfer failed on '{s.PersonaAlias}': {pauseResult.Error.Code} - {pauseResult.Error.Description}");
                }
                break;

            case ResumeFileTransferStep s:
                var resumePersona = GetPersona(ctx, s.PersonaAlias);
                var resumeTarget = await GetSingleActiveTransferAsync(resumePersona, s.PersonaAlias, ct).ConfigureAwait(false);
                var resumeResult = await resumePersona.ResumeFileTransferAsync(resumeTarget.SessionId, ct).ConfigureAwait(false);
                if (!resumeResult.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Resume file transfer failed on '{s.PersonaAlias}': {resumeResult.Error.Code} - {resumeResult.Error.Description}");
                }
                break;

            case CancelFileTransferStep s:
                var cancelPersona = GetPersona(ctx, s.PersonaAlias);
                var cancelTarget = await GetSingleActiveTransferAsync(cancelPersona, s.PersonaAlias, ct).ConfigureAwait(false);
                var cancelResult = await cancelPersona.CancelFileTransferAsync(
                    cancelTarget.SessionId,
                    TransferTerminationReason.FromText("UserCancelled"),
                    ct).ConfigureAwait(false);
                if (!cancelResult.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Cancel file transfer failed on '{s.PersonaAlias}': {cancelResult.Error.Code} - {cancelResult.Error.Description}");
                }
                break;

            case IntroducePeerStep s:
                var introInitiator = GetPersona(ctx, s.InitiatorAlias);
                var channelPeer = GetPersona(ctx, s.ChannelPeerAlias);
                var introCandidate = GetPersona(ctx, s.CandidateAlias);
                var introChannelId = await ResolveDirectChannelIdAsync(introInitiator, channelPeer, ct).ConfigureAwait(false);
                var introResult = await introInitiator.IntroducePeerAsync(introChannelId, introCandidate.PublicIdentityId, s.Note, ct).ConfigureAwait(false);
                if (!introResult.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Introduce peer failed on '{s.InitiatorAlias}': {introResult.Error.Code} - {introResult.Error.Description}");
                }
                break;

            case RespondToIntroductionStep s:
                var responder = GetPersona(ctx, s.ResponderAlias);
                IntroductionConsentReadModel? pendingConsent = null;
                await WaitForStepAsync(
                    responder,
                    async c =>
                    {
                        var consents = await responder.GetPendingIntroductionConsentsAsync(c).ConfigureAwait(false);
                        pendingConsent = consents.FirstOrDefault();
                        return pendingConsent is not null;
                    },
                    $"pending introduction consent on '{s.ResponderAlias}'",
                    ct).ConfigureAwait(false);

                var respondResult = await responder.RespondToIntroductionConsentAsync(pendingConsent!.RequestId, s.Decision, ct).ConfigureAwait(false);
                if (!respondResult.IsSuccess)
                {
                    throw new ScenarioExecutionException($"Respond to introduction failed on '{s.ResponderAlias}': {respondResult.Error.Code} - {respondResult.Error.Description}");
                }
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
                await PollUntilAsync(
                    recipient.Events,
                    async c =>
                    {
                        var convs = await recipient.GetConversationsAsync(c).ConfigureAwait(false);
                        foreach (var conv in convs)
                        {
                            var transcript = await recipient.GetTranscriptAsync(conv.ChannelId, c).ConfigureAwait(false);
                            if (transcript.Any(m => m.Text == a.ExpectedText || m.Text.Contains(a.ExpectedText)))
                            {
                                return true;
                            }
                        }
                        return false;
                    },
                    $"Message \"{a.ExpectedText}\" was not delivered to '{a.RecipientAlias}'.",
                    ct).ConfigureAwait(false);
                break;

            case AssertHostedOpkCountAssertion a:
                var relay = GetRelay(ctx, a.RelayAlias);
                var persona = GetPersona(ctx, a.PersonaAlias);
                await PollUntilAsync(
                    relay.Events,
                    async c =>
                    {
                        var opkSummaries = await relay.GetHostedPreKeySummariesAsync(c).ConfigureAwait(false);
                        var exchanges = await persona.GetLinkedExchangesAsync(c).ConfigureAwait(false);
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
                await PollUntilAsync(
                    qRelay.Events,
                    async c =>
                    {
                        var queues = await qRelay.GetMailboxQueuesAsync(c).ConfigureAwait(false);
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
                await PollUntilAsync(
                    obsPersona.Events,
                    async c =>
                    {
                        var displayName = await obsPersona.GetPeerProfileDisplayNameAsync(targetPersona.PublicIdentityId, c).ConfigureAwait(false);
                        return string.Equals(displayName, a.ExpectedDisplayName, StringComparison.Ordinal);
                    },
                    $"Profile for '{a.TargetAlias}' did not sync to '{a.ObserverAlias}' as \"{a.ExpectedDisplayName}\".",
                    ct).ConfigureAwait(false);
                break;

            case AssertGroupMessageDeliveredAssertion a:
                var grpRecip = GetPersona(ctx, a.PersonaAlias);
                await PollUntilAsync(
                    grpRecip.Events,
                    async c =>
                    {
                        var grpConvs = await grpRecip.GetConversationsAsync(c).ConfigureAwait(false);
                        foreach (var conv in grpConvs)
                        {
                            var transcript = await grpRecip.GetTranscriptAsync(conv.ChannelId, c).ConfigureAwait(false);
                            if (transcript.Any(m => m.Text.Contains(a.ExpectedText)))
                            {
                                return true;
                            }
                        }
                        return false;
                    },
                    $"Group message \"{a.ExpectedText}\" was not delivered to '{a.PersonaAlias}'.",
                    ct).ConfigureAwait(false);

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

                var epochStatus = "relay ledger not found";
                var channelHex = epochChannelId.Value.ToString("N");

                await WaitForScenarioConvergenceAsync(
                    ctx,
                    async c =>
                    {
                        // Relay side: find the exchange hosting this group's ledger and compare epochs.
                        var relayMatches = false;
                        foreach (var relayNodeId in ctx.Relays.Values)
                        {
                            if (!_topology.TryGetExchangeFacade(relayNodeId, out var relayFacade))
                            {
                                continue;
                            }

                            var ledgers = await relayFacade.GetHostedGroupLedgersAsync(c).ConfigureAwait(false);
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

                            var personaEpoch = await personaFacade.GetGroupEpochAsync(epochChannelId, c).ConfigureAwait(false);
                            if (personaEpoch.HasValue && personaEpoch.Value != a.ExpectedEpoch)
                            {
                                personasMatch = false;
                                epochStatus += $"; active member '{personaAlias}' at epoch {personaEpoch.Value}";
                                break;
                            }
                        }

                        return relayMatches && personasMatch;
                    },
                    () => $"Group '{a.GroupName}' epoch did not converge to {a.ExpectedEpoch} within timeout ({epochStatus}).",
                    ct).ConfigureAwait(false);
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

                // Event-driven settling window: any late-arriving ciphertext wakes the
                // wait and fails the assertion; the timeout is the pass condition.
                try
                {
                    await NodeConvergenceWaiter.WaitUntilPersonaAsync(
                        excludedPersona,
                        async c =>
                        {
                            var transcript = await excludedPersona.GetTranscriptAsync(excludedChannelId, c).ConfigureAwait(false);
                            return transcript.Any(m => m.Text.Contains(a.ExpectedText));
                        },
                        TimeSpan.FromSeconds(4),
                        $"settling window for forbidden ciphertext on '{a.PersonaAlias}'",
                        ct).ConfigureAwait(false);

                    throw new ScenarioAssertionException(
                        $"Forward secrecy violated: '{a.PersonaAlias}' decrypted \"{a.ExpectedText}\" in '{a.GroupName}' but must not be able to.");
                }
                catch (TimeoutException)
                {
                    // Quiescent: no forbidden plaintext arrived during the window.
                }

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
                {
                    var expectedCodes = SplitExpectedCodes(a.ExpectedCode);
                    using var captureWake = new Subject<Unit>();
                    using var captureSubs = new CompositeDisposable();
                    captureSubs.Add(_logSink!.LogStream.Subscribe(_ => captureWake.OnNext(Unit.Default)));
                    captureSubs.Add(_telemetry!.EventRecorded.Subscribe(_ => captureWake.OnNext(Unit.Default)));
                    await PollUntilAsync(
                        captureWake,
                        c => Task.FromResult(expectedCodes.Any(code =>
                            ctx.CapturedLogEntries.Any(entry => LogEntryContains(entry, code)) ||
                            ctx.CapturedTelemetryEvents.Any(evt => TelemetryEventContains(evt, code)))),
                        $"Expected log/telemetry code \"{a.ExpectedCode}\" was not captured during this scenario run.",
                        ct).ConfigureAwait(false);
                }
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
                // Flush every persona's mailbox so deferred error telemetry has landed.
                await DrainAllPersonasAsync(ctx, ct).ConfigureAwait(false);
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

            case AssertFileTransferProgressAssertion a:
                var progressPersona = GetPersona(ctx, a.PersonaAlias);
                await PollUntilAsync(
                    progressPersona.Events,
                    async c =>
                {
                    var matches = GetScenarioTransferMatches(await progressPersona.GetFileTransfersAsync(c).ConfigureAwait(false), ctx);
                    if (matches.Count > 1)
                    {
                        throw new ScenarioAssertionException($"File-transfer progress assertion on '{a.PersonaAlias}' matched {matches.Count} sessions; assertion is ambiguous.");
                    }

                    if (matches.Count == 0)
                    {
                        return false;
                    }

                    var transfer = matches[0];
                    return transfer.TotalBytes.Bytes > 0 &&
                           (double)transfer.DownloadedBytes.Bytes / transfer.TotalBytes.Bytes >= a.MinProgressRatio;
                },
                $"File-transfer progress on '{a.PersonaAlias}' did not reach {a.MinProgressRatio:P0}.",
                ct,
                timeoutSeconds: 30).ConfigureAwait(false);
                break;

            case AssertFileTransferCompletedAssertion a:
                var completedPersona = GetPersona(ctx, a.PersonaAlias);
                var completedDestination = GetTransferDestination(ctx, a.PersonaAlias);
                await PollUntilAsync(
                    completedPersona.Events,
                    async c =>
                {
                    var matches = GetScenarioTransferMatches(await completedPersona.GetFileTransfersAsync(c).ConfigureAwait(false), ctx);
                    if (matches.Count > 1)
                    {
                        throw new ScenarioAssertionException($"File-transfer completion assertion on '{a.PersonaAlias}' matched {matches.Count} sessions; assertion is ambiguous.");
                    }

                    if (matches.Count == 0)
                    {
                        return false;
                    }

                    var transfer = matches[0];
                    return transfer.Status is TransferSessionState.Seeding or TransferSessionState.Completed &&
                           transfer.TotalChunks.Count > 0 &&
                           transfer.CompletedChunks.Count == transfer.TotalChunks.Count &&
                           transfer.DownloadedBytes.Bytes == transfer.TotalBytes.Bytes &&
                           AllExpectedTransferFilesExist(ctx, completedDestination) &&
                           !Directory.EnumerateFiles(completedDestination, "*.percolator-part", SearchOption.AllDirectories).Any();
                },
                $"File transfer on '{a.PersonaAlias}' did not reach Seeding/Completed with all chunks, bytes, finalized files, and zero partial files.",
                ct,
                timeoutSeconds: 45).ConfigureAwait(false);
                break;

            case AssertFileIntegrityVerifiedAssertion a:
                var integrityDestination = GetTransferDestination(ctx, a.PersonaAlias);
                foreach (var (relativePath, expectedHash) in ctx.TransferFileHashes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    var outputPath = ResolveTransferOutputPath(integrityDestination, relativePath);
                    if (!File.Exists(outputPath))
                    {
                        throw new ScenarioAssertionException($"Integrity verification failed on '{a.PersonaAlias}': expected output file '{relativePath}' does not exist.");
                    }

                    var fileBytes = await File.ReadAllBytesAsync(outputPath, ct).ConfigureAwait(false);
                    var actualHash = Convert.ToHexString(SHA256.HashData(fileBytes));
                    if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ScenarioAssertionException($"Integrity verification failed on '{a.PersonaAlias}' for '{relativePath}': expected SHA-256 {expectedHash}, actual {actualHash}.");
                    }
                }
                break;

            default:
                break;
        }
    }

    private async Task<TransferSessionReadModel> WaitForMatchingPendingOfferAsync(
        IPersonaNodeFacade recipient,
        ScenarioContext ctx,
        string recipientAlias,
        CancellationToken ct)
    {
        var lastMatchCount = 0;
        TransferSessionReadModel? matched = null;

        try
        {
            await NodeConvergenceWaiter.WaitUntilPersonaAsync(
                recipient,
                async c =>
                {
                    var transfers = await recipient.GetFileTransfersAsync(c).ConfigureAwait(false);
                    var matches = GetScenarioTransferMatches(transfers, ctx)
                        .Where(transfer => transfer.Status == TransferSessionState.PendingConsent)
                        .ToList();
                    lastMatchCount = matches.Count;

                    if (matches.Count == 1)
                    {
                        matched = matches[0];
                        return true;
                    }

                    return false;
                },
                TimeSpan.FromSeconds(15),
                $"pending file-transfer offer on '{recipientAlias}'",
                ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new ScenarioExecutionException(
                lastMatchCount == 0
                    ? $"No matching pending file-transfer offer arrived on '{recipientAlias}' within 15 seconds."
                    : $"'{recipientAlias}' has {lastMatchCount} matching pending file-transfer offers; offer selection is ambiguous.");
        }

        return matched!;
    }

    private List<TransferSessionReadModel> GetScenarioTransferMatches(
        IReadOnlyList<TransferSessionReadModel> transfers,
        ScenarioContext ctx)
    {
        if (ctx.TransferInitiatorAlias == null || ctx.TransferChannelId == null || ctx.TransferBundleName == null)
        {
            throw new ScenarioExecutionException("No file-transfer session metadata has been recorded in the scenario context.");
        }

        var initiator = GetPersona(ctx, ctx.TransferInitiatorAlias);
        var expectedChannelId = ctx.TransferChannelId.Value;

        return transfers.Where(transfer =>
                transfer.Role == TransferRole.Recipient &&
                transfer.InitiatorId == initiator.PublicIdentityId &&
                transfer.ChannelId.HasValue &&
                transfer.ChannelId.Value == expectedChannelId &&
                string.Equals(transfer.RootName.Value, ctx.TransferBundleName, StringComparison.Ordinal))
            .ToList();
    }

    private static async Task<TransferSessionReadModel> GetSingleActiveTransferAsync(
        IPersonaNodeFacade persona,
        string personaAlias,
        CancellationToken ct)
    {
        var transfers = await persona.GetFileTransfersAsync(ct).ConfigureAwait(false);
        var activeTransfers = transfers.Where(transfer =>
                transfer.Status is not TransferSessionState.Completed and
                not TransferSessionState.Cancelled and
                not TransferSessionState.Failed)
            .ToList();

        return activeTransfers.Count switch
        {
            1 => activeTransfers[0],
            0 => throw new ScenarioExecutionException($"Persona '{personaAlias}' has no active non-terminal file-transfer session."),
            _ => throw new ScenarioExecutionException($"Persona '{personaAlias}' has {activeTransfers.Count} active non-terminal file-transfer sessions; selection is ambiguous.")
        };
    }

    private static async Task EnsureTransferFixtureAsync(ScenarioContext ctx, CancellationToken ct)
    {
        if (ctx.TransferTempRoot != null && ctx.TransferSourceRoot != null)
        {
            return;
        }

        var tempRoot = Path.Combine(
            Path.GetTempPath(),
            "percolator-sim-scenarios",
            Guid.NewGuid().ToString("N"));
        var sourceRoot = Path.Combine(tempRoot, "source");
        Directory.CreateDirectory(sourceRoot);

        ctx.TransferFileHashes.Clear();
        await WriteDeterministicFixtureFileAsync(sourceRoot, "docs/report.bin", 512 * 1024, seed: 101, ct).ConfigureAwait(false);
        await WriteDeterministicFixtureFileAsync(sourceRoot, "media/clip.bin", 1536 * 1024, seed: 202, ct).ConfigureAwait(false);

        ctx.TransferTempRoot = tempRoot;
        ctx.TransferSourceRoot = sourceRoot;

        async Task WriteDeterministicFixtureFileAsync(
            string root,
            string relativePath,
            int sizeBytes,
            int seed,
            CancellationToken cancellationToken)
        {
            var outputPath = ResolveTransferOutputPath(root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

            var bytes = new byte[sizeBytes];
            new Random(seed).NextBytes(bytes);
            await File.WriteAllBytesAsync(outputPath, bytes, cancellationToken).ConfigureAwait(false);

            await using var stream = new FileStream(outputPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            ctx.TransferFileHashes[relativePath] = Convert.ToHexString(hash);
        }
    }

    private static string GetOrCreateTransferDestination(ScenarioContext ctx, string personaAlias)
    {
        if (ctx.TransferTempRoot == null)
        {
            throw new ScenarioExecutionException("The deterministic file-transfer fixture has not been initialized.");
        }

        var destination = Path.Combine(ctx.TransferTempRoot, "dest", personaAlias);
        Directory.CreateDirectory(destination);
        ctx.TransferDestinationFolders[personaAlias] = destination;
        return destination;
    }

    private static string GetTransferDestination(ScenarioContext ctx, string personaAlias)
    {
        if (!ctx.TransferDestinationFolders.TryGetValue(personaAlias, out var destination))
        {
            throw new ScenarioAssertionException($"No file-transfer destination directory was recorded for '{personaAlias}'.");
        }

        return destination;
    }

    private static string ResolveTransferOutputPath(string root, string relativePath)
    {
        return Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    private static bool AllExpectedTransferFilesExist(ScenarioContext ctx, string destinationRoot)
    {
        return ctx.TransferFileHashes.Keys.All(relativePath =>
            File.Exists(ResolveTransferOutputPath(destinationRoot, relativePath)));
    }

    private static void CleanupTransferTempRoot(ScenarioContext ctx)
    {
        if (ctx.TransferTempRoot != null && Directory.Exists(ctx.TransferTempRoot))
        {
            Directory.Delete(ctx.TransferTempRoot, recursive: true);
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

    private static async Task PollUntilAsync<TEvent>(
        Observable<TEvent> events,
        Func<CancellationToken, Task<bool>> condition,
        string failureMessage,
        CancellationToken ct,
        int timeoutSeconds = 12)
    {
        try
        {
            await NodeConvergenceWaiter.WaitUntilAsync(
                events, condition, TimeSpan.FromSeconds(timeoutSeconds), failureMessage, ct).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            throw new ScenarioAssertionException(ex.Message);
        }
    }

    private static async Task WaitForStepAsync(
        IPersonaNodeFacade persona,
        Func<CancellationToken, Task<bool>> condition,
        string description,
        CancellationToken ct,
        int timeoutSeconds = 10)
    {
        try
        {
            await NodeConvergenceWaiter.WaitUntilPersonaAsync(
                persona, condition, TimeSpan.FromSeconds(timeoutSeconds), description, ct).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            throw new ScenarioExecutionException(ex.Message);
        }
    }

    private static async Task WaitForDirectTranscriptStateAsync(
        IPersonaNodeFacade persona,
        PublicIdentityId peerId,
        Func<IReadOnlyList<ChatMessageReadModel>, bool> transcriptCheck,
        string description,
        CancellationToken ct,
        int timeoutSeconds = 10)
    {
        await WaitForStepAsync(
            persona,
            async c =>
            {
                var convs = await persona.GetConversationsAsync(c).ConfigureAwait(false);
                var conv = convs.FirstOrDefault(ch => !ch.IsGroup && ch.RemotePeerId == peerId);
                if (conv == null)
                {
                    return false;
                }

                var transcript = await persona.GetTranscriptAsync(conv.ChannelId, c).ConfigureAwait(false);
                return transcriptCheck(transcript);
            },
            description,
            ct,
            timeoutSeconds).ConfigureAwait(false);
    }

    private async Task WaitForGroupMessageAsync(
        ScenarioContext ctx,
        string groupName,
        ChannelId groupChannelId,
        string senderAlias,
        Func<ChatMessageReadModel, bool> match,
        string description,
        CancellationToken ct)
    {
        foreach (var (memberAlias, memberNodeId) in ctx.Personas)
        {
            if (string.Equals(memberAlias, senderAlias, StringComparison.OrdinalIgnoreCase) ||
                ctx.EvictedGroupMembers.Contains((groupName, memberAlias)) ||
                !_topology.TryGetPersonaFacade(memberNodeId, out var member) ||
                !member.IsDrainActive.CurrentValue)
            {
                continue;
            }

            var convs = await member.GetConversationsAsync(ct).ConfigureAwait(false);
            if (!convs.Any(ch => ch.ChannelId == groupChannelId))
            {
                continue;
            }

            await WaitForStepAsync(
                member,
                async c => (await member.GetTranscriptAsync(groupChannelId, c).ConfigureAwait(false)).Any(match),
                $"{description} (member '{memberAlias}')",
                ct,
                timeoutSeconds: 15).ConfigureAwait(false);
        }
    }

    private async Task DrainAllPersonasAsync(ScenarioContext ctx, CancellationToken ct)
    {
        foreach (var (_, nodeId) in ctx.Personas)
        {
            if (!_topology.TryGetPersonaFacade(nodeId, out var persona))
            {
                continue;
            }

            var linked = await persona.GetLinkedExchangesAsync(ct).ConfigureAwait(false);
            foreach (var exchange in linked)
            {
                await persona.ForceReDrainAsync(exchange.Endpoint, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task WaitForScenarioConvergenceAsync(
        ScenarioContext ctx,
        Func<CancellationToken, Task<bool>> condition,
        Func<string> timeoutMessage,
        CancellationToken ct,
        int timeoutSeconds = 12)
    {
        using var wake = new Subject<Unit>();
        using var subs = new CompositeDisposable();
        foreach (var (_, nodeId) in ctx.Personas)
        {
            if (_topology.TryGetPersonaFacade(nodeId, out var facade))
            {
                subs.Add(facade.Events.Subscribe(_ => wake.OnNext(Unit.Default)));
            }
        }
        foreach (var (_, nodeId) in ctx.Relays)
        {
            if (_topology.TryGetExchangeFacade(nodeId, out var facade))
            {
                subs.Add(facade.Events.Subscribe(_ => wake.OnNext(Unit.Default)));
            }
        }

        try
        {
            await NodeConvergenceWaiter.WaitUntilAsync(
                wake, condition, TimeSpan.FromSeconds(timeoutSeconds), timeoutMessage, ct).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            throw new ScenarioAssertionException(ex.Message);
        }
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
        await PollUntilAsync(
            persona.Events,
            async c =>
            {
                var matches = await GetExactDirectMessagesAsync(persona, expectedText, c).ConfigureAwait(false);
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
        await PollUntilAsync(
            persona.Events,
            async c =>
            {
                var matches = await GetExactDirectMessagesAsync(persona, expectedText, c).ConfigureAwait(false);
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
        try
        {
            await NodeConvergenceWaiter.WaitUntilPersonaAsync(
                sender,
                async c => (await sender.GetConversationsAsync(c).ConfigureAwait(false))
                    .Any(ch => !ch.IsGroup && ch.RemotePeerId == recipient.PublicIdentityId),
                TimeSpan.FromSeconds(10),
                $"direct channel between '{sender.DisplayName}' and '{recipient.DisplayName}'",
                ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new ScenarioExecutionException(
                $"No direct channel exists between '{sender.DisplayName}' and '{recipient.DisplayName}'.");
        }

        var convs = await sender.GetConversationsAsync(ct).ConfigureAwait(false);
        return convs.First(c => !c.IsGroup && c.RemotePeerId == recipient.PublicIdentityId).ChannelId;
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
