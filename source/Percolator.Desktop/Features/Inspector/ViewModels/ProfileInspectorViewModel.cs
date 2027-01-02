namespace Percolator.Desktop.Features.Inspector.ViewModels;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Application.Connections.Events;
using Percolator.Application.Ports;
using Percolator.Desktop.Common;
using Percolator.Desktop.Common.Threading;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Inspector.Models;
using Percolator.Desktop.Features.Inspector.Services;
using Percolator.Desktop.Features.Startup.Models;
using Percolator.Desktop.Features.Startup.ViewModels;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.ViewModels;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk.Events;
using R3;

/// <summary>
/// Right-anchored 3-variant inspector (DirectPeer / Group / Relay). Root-resolved
/// Transient — injects no Scoped services and no IServiceScopeFactory ([VM-019]);
/// all scoped work routes through <see cref="IInspectorActionService"/>.
/// </summary>
public sealed partial class ProfileInspectorViewModel : ViewModelBase
{
    private readonly IShellNavigationStateService _navigation;
    private readonly ICurrentPersonaService _currentPersona;
    private readonly IConversationStateService _conversations;
    private readonly IRelayStateService _relayState;
    private readonly IPeerContactQueryService _peerContactQuery;
    private readonly IPersonaAvatarCache _avatarCache;
    private readonly IGroupMemberQueryService _groupMembers;
    private readonly IGroupEpochQueryService _groupEpochs;
    private readonly IGroupProfileQueryService _groupProfile;
    private readonly IConversationMuteStateService _mute;
    private readonly IInspectorActionService _actions;
    private readonly IClipboardService _clipboard;
    private readonly IDialogService _dialogs;
    private readonly IWindowManager _windows;
    private readonly IFilePickerService _filePicker;
    private readonly IImageDownscalerService _imageDownscaler;
    private readonly IToastService _toastService;
    private readonly TimeProvider _time;
    private readonly ILogger<ProfileInspectorViewModel> _logger;

    private int _loadVersion;
    private bool _suppressOptionEvents;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDirectPeer), nameof(HasGroup), nameof(HasRelay), nameof(HasAnyTarget), nameof(InspectorTitle))]
    private DirectPeerInspectorModel? _directPeer;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDirectPeer), nameof(HasGroup), nameof(HasRelay), nameof(HasAnyTarget), nameof(InspectorTitle))]
    private GroupInspectorModel? _group;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDirectPeer), nameof(HasGroup), nameof(HasRelay), nameof(HasAnyTarget), nameof(InspectorTitle))]
    private RelayInspectorModel? _relay;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private DisappearingTimerOption? _selectedTimerOption;

    [ObservableProperty]
    private MuteDurationPreset? _selectedMutePreset;

    [ObservableProperty]
    private bool _isSafetyNumberExpanded;

    [ObservableProperty]
    private bool _isMarkedVerified;

    [ObservableProperty]
    private string _titleDraft = string.Empty;

    [ObservableProperty]
    private string _descriptionDraft = string.Empty;

    [ObservableProperty]
    private ObservableCollection<PeerInviteCandidateModel> _inviteCandidates = new();

    [ObservableProperty]
    private bool _showInviteEmptyState;

    /// <summary>Reentry guard — both invite commands funnel through <see cref="InviteAsync"/>.</summary>
    [ObservableProperty]
    private bool _isInviteBusy;

    public ProfileInspectorViewModel(
        IShellNavigationStateService navigation,
        ICurrentPersonaService currentPersona,
        IConversationStateService conversations,
        IRelayStateService relayState,
        IPeerContactQueryService peerContactQuery,
        IPersonaAvatarCache avatarCache,
        IGroupMemberQueryService groupMembers,
        IGroupEpochQueryService groupEpochs,
        IGroupProfileQueryService groupProfile,
        IConversationMuteStateService mute,
        IInspectorActionService actions,
        IClipboardService clipboard,
        IDialogService dialogs,
        IWindowManager windows,
        IFilePickerService filePicker,
        IImageDownscalerService imageDownscaler,
        IToastService toastService,
        IEventSubscriber eventSubscriber,
        TimeProvider time,
        ILogger<ProfileInspectorViewModel> logger)
    {
        _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
        _currentPersona = currentPersona ?? throw new ArgumentNullException(nameof(currentPersona));
        _conversations = conversations ?? throw new ArgumentNullException(nameof(conversations));
        _relayState = relayState ?? throw new ArgumentNullException(nameof(relayState));
        _peerContactQuery = peerContactQuery ?? throw new ArgumentNullException(nameof(peerContactQuery));
        _avatarCache = avatarCache ?? throw new ArgumentNullException(nameof(avatarCache));
        _groupMembers = groupMembers ?? throw new ArgumentNullException(nameof(groupMembers));
        _groupEpochs = groupEpochs ?? throw new ArgumentNullException(nameof(groupEpochs));
        _groupProfile = groupProfile ?? throw new ArgumentNullException(nameof(groupProfile));
        _mute = mute ?? throw new ArgumentNullException(nameof(mute));
        _actions = actions ?? throw new ArgumentNullException(nameof(actions));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _windows = windows ?? throw new ArgumentNullException(nameof(windows));
        _filePicker = filePicker ?? throw new ArgumentNullException(nameof(filePicker));
        _imageDownscaler = imageDownscaler ?? throw new ArgumentNullException(nameof(imageDownscaler));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        ArgumentNullException.ThrowIfNull(eventSubscriber);
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _navigation.ActiveInspectorTarget
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(target => _ = target is null ? ClearAll() : LoadTargetAsync(target))
            .AddTo(ref Bag);

        // The inspector is a per-conversation surface: picking another conversation
        // closes the drawer rather than retargeting it mid-flight.
        _navigation.SelectedConversationId
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(_ =>
            {
                if (_navigation.IsInspectorOpen.CurrentValue)
                {
                    _navigation.CloseInspector();
                }
            })
            .AddTo(ref Bag);

        // Key rotations and verification toggles refresh the safety-number surface live.
        eventSubscriber.ObserveEvent<PeerIdentityKeyChangedEvent>()
            .ObserveOnCurrentSynchronizationContext()
            .SubscribeAwait(async (evt, ct) =>
            {
                if (DirectPeer?.PeerId == evt.PeerId)
                {
                    await RefreshVerificationAsync(evt.PeerId, ct).ConfigureAwait(true);
                }
            }, AwaitOperation.Sequential)
            .AddTo(ref Bag);
        eventSubscriber.ObserveEvent<PeerVerificationChangedEvent>()
            .ObserveOnCurrentSynchronizationContext()
            .SubscribeAwait(async (evt, ct) =>
            {
                if (DirectPeer?.PeerId == evt.PeerId)
                {
                    await RefreshVerificationAsync(evt.PeerId, ct).ConfigureAwait(true);
                }
            }, AwaitOperation.Sequential)
            .AddTo(ref Bag);

        // Local and inbound (ExpirationTimerUpdate) timer changes refresh the combo live.
        eventSubscriber.ObserveEvent<ChannelDisappearingTimerChangedEvent>()
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(evt =>
            {
                var open = DirectPeer?.ChannelId ?? Group?.ChannelId;
                if (open is not { } channelId || !channelId.IsValid || channelId != evt.ChannelId)
                {
                    return;
                }

                _suppressOptionEvents = true;
                try
                {
                    SelectedTimerOption = DisappearingTimerOption.ForSeconds(evt.TimerSeconds);
                }
                finally
                {
                    _suppressOptionEvents = false;
                }
            })
            .AddTo(ref Bag);

        // Remote admin edits (role/avatar/description) surface through the roster-sync
        // event; locally committed mutations surface through GroupStateChanged.
        eventSubscriber.ObserveEvent<GroupRosterSynchronizedApplicationEvent>()
            .ObserveOnCurrentSynchronizationContext()
            .SubscribeAwait(async (evt, ct) =>
            {
                if (Group?.ChannelId == evt.ChannelId)
                {
                    await LoadGroupAsync(evt.ChannelId, ++_loadVersion).ConfigureAwait(true);
                }
            }, AwaitOperation.Sequential)
            .AddTo(ref Bag);

        eventSubscriber.ObserveEvent<GroupStateChangedApplicationEvent>()
            .ObserveOnCurrentSynchronizationContext()
            .SubscribeAwait(async (evt, ct) =>
            {
                if (Group?.ChannelId == evt.ChannelId)
                {
                    await LoadGroupAsync(evt.ChannelId, ++_loadVersion).ConfigureAwait(true);
                }
            }, AwaitOperation.Sequential)
            .AddTo(ref Bag);
    }

    public bool HasDirectPeer => DirectPeer != null;
    public bool HasGroup => Group != null;
    public bool HasRelay => Relay != null;
    public bool HasAnyTarget => DirectPeer != null || Group != null || Relay != null;

    /// <summary>Variant-aware header: Contact Info / Group Info / Relay Info.</summary>
    public string InspectorTitle =>
        Group is not null ? "Group Info"
        : DirectPeer is not null ? "Contact Info"
        : Relay is not null ? "Relay Info"
        : "Inspector";

    public IReadOnlyList<DisappearingTimerOption> TimerOptions => DisappearingTimerOption.All;

    public static IReadOnlyList<MuteDurationPreset> MutePresets { get; } = Enum.GetValues<MuteDurationPreset>();

    private Task ClearAll()
    {
        _loadVersion++;
        DirectPeer = null;
        Group = null;
        Relay = null;
        ErrorMessage = null;
        return Task.CompletedTask;
    }

    private async Task LoadTargetAsync(InspectorTarget target)
    {
        var version = ++_loadVersion;
        ErrorMessage = null;
        try
        {
            switch (target.Kind)
            {
                case InspectorTargetKind.DirectPeer:
                    await LoadDirectPeerAsync(target.TargetId, version).ConfigureAwait(true);
                    break;
                case InspectorTargetKind.Group:
                    await LoadGroupAsync(new ChannelId(target.TargetId.Value), version).ConfigureAwait(true);
                    break;
                case InspectorTargetKind.Relay:
                    await LoadRelayAsync(target.TargetId, version).ConfigureAwait(true);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load inspector target {Kind}:{TargetId}", target.Kind, target.TargetId);
            if (version == _loadVersion)
            {
                ErrorMessage = "Failed to load details.";
            }
        }
    }

    private async Task LoadDirectPeerAsync(PublicIdentityId peerId, int version)
    {
        var persona = _currentPersona.CurrentPersona;
        if (persona == null) return;

        var conversation = _conversations.Conversations
            .FirstOrDefault(c => c.Kind == ConversationChannelKind.Direct && c.PeerOrGroupId == peerId);
        var profile = await _actions.GetPeerProfileAsync(persona.IdentityId, peerId).ConfigureAwait(true);
        var avatar = await _avatarCache.GetPeerAvatarAsync(persona.IdentityId, peerId).ConfigureAwait(true);
        var verification = await OffUiThread.RunAsync(
            t => _peerContactQuery.GetPeerVerificationAsync(persona.IdentityId, peerId, t), CancellationToken.None)
            .ConfigureAwait(true);
        var relay = conversation?.RelayId is { } relayId
            ? _relayState.Relays.FirstOrDefault(r => r.RelayIdentityId == relayId)
            : null;

        if (version != _loadVersion) return;

        Group = null;
        Relay = null;
        var needsAttention = verification.NeedsApproval
            || verification.VerificationStatus == IdentityVerificationStatus.Unverified;
        _suppressOptionEvents = true;
        try
        {
            IsSafetyNumberExpanded = needsAttention;
            IsMarkedVerified = verification.VerificationStatus == IdentityVerificationStatus.Verified;
            if (conversation?.ConversationId is { } channelId)
            {
                var timerSeconds = await _actions.GetDirectChannelTimerAsync(channelId).ConfigureAwait(true);
                SelectedTimerOption = DisappearingTimerOption.ForSeconds(timerSeconds);
                var muteState = await _mute.GetMuteStateAsync(persona.IdentityId, channelId).ConfigureAwait(true);
                SelectedMutePreset = PresetFromState(muteState, _time.GetUtcNow());
            }
            else
            {
                SelectedTimerOption = null;
            }
        }
        finally
        {
            _suppressOptionEvents = false;
        }

        DirectPeer = new DirectPeerInspectorModel
        {
            PeerId = peerId,
            ChannelId = conversation?.ConversationId ?? default,
            DisplayName = profile?.DisplayName ?? conversation?.DisplayName ?? peerId.Value.ToString("N")[..8],
            Bio = profile?.StatusBio,
            AvatarBytes = avatar ?? conversation?.AvatarBytes,
            RelayDisplayName = relay?.DisplayName,
            RelayIdentityId = conversation?.RelayId,
            RelayStatusText = relay is null ? null : $"{relay.Status} · {relay.LatencyMs} ms",
            FormattedSafetyNumber = verification.SafetyNumber is { } sn ? Percolator.Domain.Security.SafetyNumberGenerator.FormatSafetyNumberBlocks(sn) : null,
            VerificationStatus = verification.VerificationStatus,
            NeedsApproval = verification.NeedsApproval,
            VerifiedAtUtc = verification.VerifiedAtUtc,
            PinnedPublicKeyBytes = verification.PinnedPublicKey?.Span.ToArray()
        };
    }

    private async Task RefreshVerificationAsync(PublicIdentityId peerId, CancellationToken ct)
    {
        var persona = _currentPersona.CurrentPersona;
        if (persona == null || DirectPeer is not { } current || current.PeerId != peerId) return;

        var verification = await OffUiThread.RunAsync(
            t => _peerContactQuery.GetPeerVerificationAsync(persona.IdentityId, peerId, t), ct)
            .ConfigureAwait(true);
        var needsAttention = verification.NeedsApproval
            || verification.VerificationStatus == IdentityVerificationStatus.Unverified;
        _suppressOptionEvents = true;
        try
        {
            IsSafetyNumberExpanded = needsAttention;
            IsMarkedVerified = verification.VerificationStatus == IdentityVerificationStatus.Verified;
        }
        finally
        {
            _suppressOptionEvents = false;
        }

        DirectPeer = current with
        {
            FormattedSafetyNumber = verification.SafetyNumber is { } sn ? Percolator.Domain.Security.SafetyNumberGenerator.FormatSafetyNumberBlocks(sn) : null,
            VerificationStatus = verification.VerificationStatus,
            NeedsApproval = verification.NeedsApproval,
            VerifiedAtUtc = verification.VerifiedAtUtc,
            PinnedPublicKeyBytes = verification.PinnedPublicKey?.Span.ToArray()
        };
    }

    private async Task LoadGroupAsync(ChannelId channelId, int version)
    {
        var persona = _currentPersona.CurrentPersona;
        if (persona == null) return;

        var conversation = _conversations.Conversations
            .FirstOrDefault(c => c.ConversationId == channelId);
        var profile = await _groupProfile.GetGroupProfileAsync(channelId).ConfigureAwait(true);
        var members = await _groupMembers.GetGroupMembersAsync(channelId).ConfigureAwait(true);
        var epoch = await _groupEpochs.GetCurrentEpochAsync(channelId).ConfigureAwait(true);
        var memberProfiles = await _actions.GetPeerProfilesAsync(
            persona.IdentityId, members.Select(m => m.MemberId).ToList()).ConfigureAwait(true);
        var groupAvatar = profile?.Avatar is GroupAvatarState.Custom
            ? await _actions.GetGroupAvatarBytesAsync(channelId).ConfigureAwait(true)
            : null;

        var isAdmin = members.Any(m =>
            m.MemberId == persona.IdentityId
            && m.Role == ChannelRole.Admin
            && m.State is MembershipState.Active);
        var activeAdminCount = members.Count(m =>
            m.Role == ChannelRole.Admin && m.State is MembershipState.Active);
        var items = new List<GroupMemberItemModel>(members.Count);
        foreach (var member in members)
        {
            memberProfiles.TryGetValue(member.MemberId, out var memberProfile);
            var avatar = member.MemberId == persona.IdentityId
                ? null
                : await _avatarCache.GetPeerAvatarAsync(persona.IdentityId, member.MemberId).ConfigureAwait(true);
            var isActive = member.State is MembershipState.Active;
            var canPromote = isAdmin && isActive && member.Role != ChannelRole.Admin;
            var canDemote = isAdmin && isActive && member.Role == ChannelRole.Admin;
            var isLastAdmin = canDemote && activeAdminCount <= 1;
            items.Add(new GroupMemberItemModel(
                member.MemberId,
                memberProfile?.DisplayName ?? member.MemberId.Value.ToString("N")[..8],
                avatar,
                member.Role,
                member.State,
                CanEvict: isAdmin && member.MemberId != persona.IdentityId,
                CanPromote: canPromote,
                CanDemote: canDemote,
                IsDemoteEnabled: !isLastAdmin,
                DemoteDisabledReason: isLastAdmin
                    ? "Last remaining admin — promote another member before demoting."
                    : null));
        }

        if (version != _loadVersion) return;

        var relay = conversation?.RelayId is { } relayId
            ? _relayState.Relays.FirstOrDefault(r => r.RelayIdentityId == relayId)
            : null;

        _suppressOptionEvents = true;
        try
        {
            SelectedTimerOption = DisappearingTimerOption.ForSeconds(profile?.DisappearingMessageTimerSeconds);
            var muteState = await _mute.GetMuteStateAsync(persona.IdentityId, channelId).ConfigureAwait(true);
            SelectedMutePreset = PresetFromState(muteState, _time.GetUtcNow());
        }
        finally
        {
            _suppressOptionEvents = false;
        }

        DirectPeer = null;
        Relay = null;
        Group = new GroupInspectorModel
        {
            ChannelId = channelId,
            Title = profile?.Title ?? conversation?.DisplayName ?? "Group",
            Description = profile?.Description?.Value,
            AvatarBytes = groupAvatar,
            RelayDisplayName = relay?.DisplayName,
            RelayIdentityId = conversation?.RelayId,
            CurrentEpoch = epoch,
            IsLocalPersonaAdmin = isAdmin,
            Members = items
        };
        TitleDraft = Group.Title;
        DescriptionDraft = Group.Description ?? string.Empty;
    }

    private async Task LoadRelayAsync(PublicIdentityId relayId, int version)
    {
        var entry = await _actions.GetRelayEntryAsync(relayId).ConfigureAwait(true);
        var channel = _relayState.Relays.FirstOrDefault(r => r.RelayIdentityId == relayId);

        if (version != _loadVersion) return;

        DirectPeer = null;
        Group = null;
        var endpoint = entry?.Endpoint ?? channel?.Endpoint;
        Relay = new RelayInspectorModel
        {
            RelayIdentityId = relayId,
            DisplayName = entry?.DisplayName ?? channel?.DisplayName ?? "Exchange",
            EndpointUri = endpoint?.Value ?? string.Empty,
            EndpointHostPort = FormatHostPort(endpoint),
            IsSelfHosted = entry?.IsLocalRelayHost ?? false,
            StatusText = channel?.Status.ToString() ?? string.Empty,
            LatencyMs = channel?.LatencyMs ?? 0,
            SigningPublicKeyHex = entry?.RelaySigningPublicKey is { } key
                ? Convert.ToHexString(key.Span)
                : null
        };
    }

    private static MuteDurationPreset? PresetFromState(ConversationMuteState state, DateTimeOffset nowUtc) => state switch
    {
        ConversationMuteState.Always => MuteDurationPreset.Always,
        // A finite in-flight duration can't be re-expressed as a preset — leave unselected.
        ConversationMuteState.MutedUntil m when m.UntilUtc > nowUtc => null,
        _ => MuteDurationPreset.Off
    };

    partial void OnSelectedMutePresetChanged(MuteDurationPreset? value)
    {
        if (_suppressOptionEvents || value is null) return;
        _ = ApplyMuteAsync(value.Value);
    }

    private async Task ApplyMuteAsync(MuteDurationPreset preset)
    {
        var persona = _currentPersona.CurrentPersona;
        var channelId = DirectPeer?.ChannelId ?? Group?.ChannelId ?? default;
        if (persona == null || !channelId.IsValid) return;

        await _mute.SetMuteAsync(persona.IdentityId, channelId, preset, _time.GetUtcNow()).ConfigureAwait(true);
    }

    // Apply-on-select: picking a preset persists immediately — no separate Apply button.
    partial void OnSelectedTimerOptionChanged(DisappearingTimerOption? value)
    {
        if (_suppressOptionEvents || value is null) return;
        _ = ApplyTimerAsync(value);
    }

    private async Task ApplyTimerAsync(DisappearingTimerOption option)
    {
        var persona = _currentPersona.CurrentPersona;
        var channelId = DirectPeer?.ChannelId ?? Group?.ChannelId ?? default;
        if (persona == null || !channelId.IsValid) return;
        if (Group is not null && !Group.IsLocalPersonaAdmin) return;

        var result = Group is not null
            ? await _actions.SetGroupDisappearingTimerAsync(
                channelId, persona.IdentityId, option.Seconds, CancellationToken.None).ConfigureAwait(true)
            : await _actions.SetDisappearingTimerAsync(
                channelId, option.Seconds, CancellationToken.None).ConfigureAwait(true);
        ErrorMessage = result.IsFailure ? result.Error.Description : null;
    }

    [RelayCommand]
    private async Task CopyIdentityIdAsync(CancellationToken ct)
    {
        var id = DirectPeer?.PeerId ?? Group?.RelayIdentityId ?? Relay?.RelayIdentityId;
        if (id is { } pid)
        {
            await _clipboard.SetTextAsync(pid.Value.ToString("N")).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task CopyEndpointAsync(CancellationToken ct)
    {
        if (Relay?.EndpointHostPort is { Length: > 0 } hostPort)
        {
            await _clipboard.SetTextAsync(hostPort).ConfigureAwait(true);
        }
    }

    private static string FormatHostPort(Domain.Delivery.ValueObjects.RelayEndpoint? endpoint) =>
        endpoint?.HostPort ?? string.Empty;

    [RelayCommand]
    private async Task AcknowledgeKeyChangeAsync(CancellationToken ct)
    {
        var persona = _currentPersona.CurrentPersona;
        if (persona == null || DirectPeer?.PinnedPublicKeyBytes is not { } keyBytes) return;

        var result = await _actions.AcknowledgeKeyChangeAsync(
            persona.IdentityId, DirectPeer.PeerId, IdentityKey.FromSpan(keyBytes), ct).ConfigureAwait(true);
        if (result.IsFailure)
        {
            ErrorMessage = result.Error.Description;
            return;
        }

        ErrorMessage = null;
        await RefreshVerificationAsync(DirectPeer.PeerId, ct).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task ToggleVerifiedAsync(CancellationToken ct)
    {
        var persona = _currentPersona.CurrentPersona;
        if (persona == null || DirectPeer?.PinnedPublicKeyBytes is not { } keyBytes) return;

        var status = IsMarkedVerified ? IdentityVerificationStatus.Verified : IdentityVerificationStatus.Default;
        var result = await _actions.SetVerificationStatusAsync(
            persona.IdentityId, DirectPeer.PeerId, IdentityKey.FromSpan(keyBytes), status, ct).ConfigureAwait(true);
        if (result.IsFailure)
        {
            ErrorMessage = result.Error.Description;
            return;
        }

        ErrorMessage = null;
        await RefreshVerificationAsync(DirectPeer.PeerId, ct).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task ClearHistoryAsync(CancellationToken ct)
    {
        var persona = _currentPersona.CurrentPersona;
        var (channelId, prompt) = DirectPeer is { } direct
            ? ((ChannelId?)direct.ChannelId, $"Erase all messages with {direct.DisplayName} on this device? The contact stays.")
            : Group is { } group
                ? (group.ChannelId, $"Erase all messages in {group.Title} on this device? You stay a member.")
                : (null, string.Empty);
        if (persona == null || channelId is not { } target) return;

        var confirm = await _dialogs.ShowAsync(new DialogRequest(
            "Clear History",
            prompt,
            "Clear History",
            "Cancel"), ct).ConfigureAwait(true);
        if (confirm != DialogResult.Primary) return;

        var result = await _actions.ClearChannelHistoryAsync(persona.IdentityId, target, ct).ConfigureAwait(true);
        if (result.IsFailure)
        {
            ErrorMessage = result.Error.Description;
        }
    }

    [RelayCommand]
    private async Task BlockContactAsync(CancellationToken ct)
    {
        var persona = _currentPersona.CurrentPersona;
        if (persona == null || DirectPeer is null) return;

        var confirm = await _dialogs.ShowAsync(new DialogRequest(
            "Block Contact",
            $"Block {DirectPeer.DisplayName}? This erases the conversation and wire state; the identity key stays pinned.",
            "Block",
            "Cancel"), ct).ConfigureAwait(true);
        if (confirm != DialogResult.Primary) return;

        var result = await _actions.BlockContactAsync(persona.IdentityId, DirectPeer.PeerId, ct).ConfigureAwait(true);
        if (result.IsFailure)
        {
            ErrorMessage = result.Error.Description;
            return;
        }

        _navigation.CloseInspector();
    }

    [RelayCommand]
    private async Task DeleteContactAsync(CancellationToken ct)
    {
        var persona = _currentPersona.CurrentPersona;
        if (persona == null || DirectPeer is null) return;

        var confirm = await _dialogs.ShowAsync(new DialogRequest(
            "Delete Contact",
            $"Remove {DirectPeer.DisplayName} and erase the conversation and all wire state on this device? The contact's identity key stays pinned so a re-added contact can't silently swap keys.",
            "Delete Contact",
            "Cancel"), ct).ConfigureAwait(true);
        if (confirm != DialogResult.Primary) return;

        var result = await _actions.DeleteContactAsync(persona.IdentityId, DirectPeer.PeerId, ct).ConfigureAwait(true);
        if (result.IsFailure)
        {
            ErrorMessage = result.Error.Description;
            return;
        }

        _navigation.CloseInspector();
    }

    [RelayCommand]
    private async Task RenameGroupAsync(CancellationToken ct)
    {
        var persona = _currentPersona.CurrentPersona;
        if (persona == null || Group is null || string.IsNullOrWhiteSpace(TitleDraft)) return;

        var result = await _actions.RenameGroupAsync(Group.ChannelId, persona.IdentityId, TitleDraft.Trim(), ct).ConfigureAwait(true);
        if (result.IsFailure)
        {
            ErrorMessage = result.Error.Description;
            return;
        }

        ErrorMessage = null;
        Group = Group with { Title = TitleDraft.Trim() };
    }

    [RelayCommand]
    private void OpenMemberInspector(GroupMemberItemModel? member)
    {
        if (member is null || member.MemberId == _currentPersona.CurrentPersona?.IdentityId) return;
        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, member.MemberId));
    }

    [RelayCommand]
    private async Task SaveGroupDescriptionAsync(CancellationToken ct)
    {
        var persona = _currentPersona.CurrentPersona;
        if (persona == null || Group is null || !Group.IsLocalPersonaAdmin) return;

        var description = string.IsNullOrWhiteSpace(DescriptionDraft) ? null : DescriptionDraft.Trim();
        var result = await _actions.SetGroupDescriptionAsync(
            Group.ChannelId, persona.IdentityId, description, ct).ConfigureAwait(true);
        if (result.IsFailure)
        {
            ErrorMessage = result.Error.Description;
            return;
        }

        ErrorMessage = null;
        Group = Group with { Description = description };
    }

    [RelayCommand]
    private async Task PickGroupAvatarAsync(CancellationToken ct)
    {
        var persona = _currentPersona.CurrentPersona;
        if (persona == null || Group is null || !Group.IsLocalPersonaAdmin) return;

        var paths = await _filePicker.PickFilesAsync("Select Group Avatar", allowMultiple: false, ct).ConfigureAwait(true);
        if (paths.Count == 0) return;

        var png = await _imageDownscaler.LoadDownscaledPngAsync(paths[0], ct).ConfigureAwait(true);
        if (png is null)
        {
            ErrorMessage = "The selected file could not be loaded as an image, or exceeds 512 KiB after downscaling.";
            return;
        }

        using var stream = new MemoryStream(png);
        var result = await _actions.SetGroupAvatarAsync(
            Group.ChannelId, persona.IdentityId, new GroupAvatarUpload(stream, "image/png"), ct)
            .ConfigureAwait(true);
        if (result.IsFailure)
        {
            ErrorMessage = result.Error.Description;
            return;
        }

        ErrorMessage = null;
        // Domain events for avatar changes don't reach the desktop bus — refresh locally.
        // Fall back to the uploaded bytes when the fresh blob isn't downloadable yet.
        var bytes = await _actions.GetGroupAvatarBytesAsync(Group.ChannelId, ct).ConfigureAwait(true);
        Group = Group with { AvatarBytes = bytes ?? png };
    }

    [RelayCommand]
    private async Task ClearGroupAvatarAsync(CancellationToken ct)
    {
        var persona = _currentPersona.CurrentPersona;
        if (persona == null || Group is null || !Group.IsLocalPersonaAdmin) return;

        var result = await _actions.SetGroupAvatarAsync(
            Group.ChannelId, persona.IdentityId, null, ct).ConfigureAwait(true);
        if (result.IsFailure)
        {
            ErrorMessage = result.Error.Description;
            return;
        }

        ErrorMessage = null;
        Group = Group with { AvatarBytes = null };
    }

    [RelayCommand]
    private async Task PromoteMemberAsync(GroupMemberItemModel? member, CancellationToken ct) =>
        await ChangeMemberRoleAsync(member, ChannelRole.Admin, ct).ConfigureAwait(true);

    [RelayCommand]
    private async Task DemoteMemberAsync(GroupMemberItemModel? member, CancellationToken ct) =>
        await ChangeMemberRoleAsync(member, ChannelRole.Member, ct).ConfigureAwait(true);

    private async Task ChangeMemberRoleAsync(GroupMemberItemModel? member, ChannelRole newRole, CancellationToken ct)
    {
        var persona = _currentPersona.CurrentPersona;
        if (persona == null || Group is null || member is null || !Group.IsLocalPersonaAdmin) return;

        var result = await _actions.ChangeGroupMemberRoleAsync(
            Group.ChannelId, persona.IdentityId, member.MemberId, newRole, ct).ConfigureAwait(true);
        if (result.IsFailure)
        {
            ErrorMessage = result.Error.Description;
            return;
        }

        ErrorMessage = null;
        await LoadGroupAsync(Group.ChannelId, ++_loadVersion).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task EvictMemberAsync(GroupMemberItemModel? member, CancellationToken ct)
    {
        var persona = _currentPersona.CurrentPersona;
        if (persona == null || Group is null || member is null) return;

        var confirm = await _dialogs.ShowAsync(new DialogRequest(
            "Remove Member",
            $"Remove {member.DisplayName} from {Group.Title}?",
            "Remove",
            "Cancel"), ct).ConfigureAwait(true);
        if (confirm != DialogResult.Primary) return;

        var result = await _actions.EvictGroupMemberAsync(
            Group.ChannelId, persona.IdentityId, member.MemberId, ct).ConfigureAwait(true);
        if (result.IsFailure)
        {
            ErrorMessage = result.Error.Description;
            return;
        }

        ErrorMessage = null;
        await LoadGroupAsync(Group.ChannelId, ++_loadVersion).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task LoadInviteCandidatesAsync(CancellationToken ct)
    {
        var persona = _currentPersona.CurrentPersona;
        if (persona == null || Group is null) return;

        var contacts = await _peerContactQuery.GetContactSummariesAsync(persona.IdentityId, ct).ConfigureAwait(true);
        var memberIds = Group.Members.Select(m => m.MemberId).ToHashSet();
        var candidates = contacts
            .Where(c => c.State == ContactState.Active && !memberIds.Contains(c.IdentityId))
            .ToList();

        // Contact Nickname is only the peer-id fallback — resolve the canonical
        // profile display name and avatar PNG (same sources the member list and
        // the group-creation picker use).
        var profiles = await _actions.GetPeerProfilesAsync(
            persona.IdentityId, candidates.Select(c => c.IdentityId).ToList(), ct).ConfigureAwait(true);
        var items = new List<PeerInviteCandidateModel>(candidates.Count);
        foreach (var c in candidates)
        {
            profiles.TryGetValue(c.IdentityId, out var profile);
            var avatar = await _avatarCache.GetPeerAvatarAsync(persona.IdentityId, c.IdentityId, ct).ConfigureAwait(true);
            items.Add(new PeerInviteCandidateModel(
                c.IdentityId,
                !string.IsNullOrWhiteSpace(profile?.DisplayName) ? profile.DisplayName : c.DisplayName,
                avatar));
        }

        InviteCandidates = new ObservableCollection<PeerInviteCandidateModel>(items);
        ShowInviteEmptyState = InviteCandidates.Count == 0;
    }

    [RelayCommand]
    private async Task InviteMemberAsync(PeerInviteCandidateModel? candidate, CancellationToken ct) =>
        await InviteAsync(candidate, ChannelRole.Member, ct).ConfigureAwait(true);

    [RelayCommand]
    private async Task InviteMemberAsAdminAsync(PeerInviteCandidateModel? candidate, CancellationToken ct) =>
        await InviteAsync(candidate, ChannelRole.Admin, ct).ConfigureAwait(true);

    /// <summary>
    /// Shared invite path for member/admin grants. <c>IsInviteBusy</c> disables the flyout list —
    /// the toast echoes the granted role so a misclick is immediately visible. Role authorization
    /// stays domain-side in <c>InviteGroupMemberCommand</c>'s handler; <c>Group.IsLocalPersonaAdmin</c>
    /// gates visibility only.
    /// </summary>
    private async Task InviteAsync(PeerInviteCandidateModel? candidate, ChannelRole role, CancellationToken ct)
    {
        var persona = _currentPersona.CurrentPersona;
        if (persona == null || Group is null || candidate is null || IsInviteBusy) return;

        try
        {
            IsInviteBusy = true;
            var result = await _actions.InviteGroupMemberAsync(
                Group.ChannelId, persona.IdentityId, candidate.PeerId, role, ct).ConfigureAwait(true);
            if (result.IsFailure)
            {
                ErrorMessage = result.Error.Description;
                return;
            }

            ErrorMessage = null;
            InviteCandidates.Remove(candidate);
            _toastService.Show(
                $"Invited {candidate.DisplayName}{(role == ChannelRole.Admin ? " as admin" : "")}",
                ToastKind.Success);
        }
        finally
        {
            IsInviteBusy = false;
        }
    }

    [RelayCommand]
    private async Task LeaveGroupAsync(CancellationToken ct)
    {
        var persona = _currentPersona.CurrentPersona;
        if (persona == null || Group is null) return;

        var confirm = await _dialogs.ShowAsync(new DialogRequest(
            "Leave Group",
            $"Leave {Group.Title}? You will no longer receive its messages.",
            "Leave",
            "Cancel"), ct).ConfigureAwait(true);
        if (confirm != DialogResult.Primary) return;

        var result = await _actions.EvictGroupMemberAsync(
            Group.ChannelId, persona.IdentityId, persona.IdentityId, ct).ConfigureAwait(true);
        if (result.IsFailure)
        {
            ErrorMessage = result.Error.Description;
            return;
        }

        _navigation.CloseInspector();
    }

    [RelayCommand]
    private async Task RemoveRelayAsync(CancellationToken ct)
    {
        var persona = _currentPersona.CurrentPersona;
        if (persona == null || Relay is null) return;

        var result = await _windows
            .ShowDialogAsync<StopUsingExchangeDialogViewModel, StopUsingExchangeInput, StopUsingExchangeResult>(
                new StopUsingExchangeInput(persona.DisplayName, Relay.DisplayName, Relay.IsSelfHosted))
            .ConfigureAwait(true);
        if (result?.Confirmed != true) return;

        var unlink = await _actions.UnlinkRelayAsync(
            persona.IdentityId, Relay.RelayIdentityId,
            Relay.IsSelfHosted && result.PurgeQueuedEnvelopes, ct).ConfigureAwait(true);
        if (unlink.IsFailure)
        {
            ErrorMessage = unlink.Error.Description;
            return;
        }

        await _relayState.LoadRelaysForPersonaAsync(persona.IdentityId, ct).ConfigureAwait(true);
        _navigation.CloseInspector();
    }

    [RelayCommand]
    private void ToggleSafetyNumber() => IsSafetyNumberExpanded = !IsSafetyNumberExpanded;

    [RelayCommand]
    private void Close() => _navigation.CloseInspector();

}
