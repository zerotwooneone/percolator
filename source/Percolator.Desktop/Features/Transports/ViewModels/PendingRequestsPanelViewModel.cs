// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using ObservableCollections;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Application.Delivery;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.ViewModels;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using R3;

namespace Percolator.Desktop.Features.Transports.ViewModels;

/// <summary>
/// ViewModel managing quarantined inbound unsolicited contact requests and handshake offers ([CONN-09]).
/// Provides silent staging, fingerprint verification previews, and explicit user consent
/// (Accept, Reject, Block) without emitting OS toasts or pings ([INV-UNSOLICITED-CONNECTION-SILENCE]).
/// </summary>
public sealed partial class PendingRequestsPanelViewModel : ViewModelBase
{
    private readonly IDialogContext<PublicIdentityId> _dialogContext;
    private readonly IInboundRequestStateService _inboundRequestService;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IRelayLinkWorkflow _relayLinkWorkflow;
    private readonly IDialogService _dialogService;
    private readonly IShellNavigationStateService _navigationState;
    private readonly IConversationListQueryService _conversationQuery;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PendingRequestsPanelViewModel> _logger;

    private PublicIdentityId? _activePersonaId;

    public PendingRequestsPanelViewModel(
        IDialogContext<PublicIdentityId> dialogContext,
        IInboundRequestStateService inboundRequestService,
        IRelayDirectory relayDirectory,
        IRelayLinkWorkflow relayLinkWorkflow,
        IDialogService dialogService,
        IShellNavigationStateService navigationState,
        IConversationListQueryService conversationQuery,
        TimeProvider timeProvider,
        ILogger<PendingRequestsPanelViewModel> logger)
    {
        _dialogContext = dialogContext ?? throw new ArgumentNullException(nameof(dialogContext));
        _inboundRequestService = inboundRequestService ?? throw new ArgumentNullException(nameof(inboundRequestService));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _relayLinkWorkflow = relayLinkWorkflow ?? throw new ArgumentNullException(nameof(relayLinkWorkflow));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _navigationState = navigationState ?? throw new ArgumentNullException(nameof(navigationState));
        _conversationQuery = conversationQuery ?? throw new ArgumentNullException(nameof(conversationQuery));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        var view = _inboundRequestService.Requests;
        Requests = SynchronizationContext.Current != null
            ? view.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
            : view.ToNotifyCollectionChanged();
        Requests.AddTo(ref Bag);

        var groupView = _inboundRequestService.GroupInvites;
        GroupInvites = SynchronizationContext.Current != null
            ? groupView.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
            : groupView.ToNotifyCollectionChanged();
        GroupInvites.AddTo(ref Bag);

        _inboundRequestService.Requests
            .ObserveCountChanged(notifyCurrentCount: true)
            .Subscribe(count => DirectRequestCount = count)
            .AddTo(ref Bag);

        _inboundRequestService.GroupInvites
            .ObserveCountChanged(notifyCurrentCount: true)
            .Subscribe(count => GroupInviteCount = count)
            .AddTo(ref Bag);

        _inboundRequestService.PendingCount
            .Subscribe(count => RequestCount = count)
            .AddTo(ref Bag);

        if (dialogContext.Data != default)
        {
            _activePersonaId = dialogContext.Data;
            _ = InitializeAsync(dialogContext.Data);
        }
    }

    /// <summary>
    /// Thread-safe synchronized projection of staged inbound requests for UI data binding ([R3-008]).
    /// </summary>
    public INotifyCollectionChangedSynchronizedViewList<InboundPendingRequestModel> Requests { get; }

    /// <summary>
    /// Thread-safe synchronized projection of pending Group V2 invitations for UI data binding ([R3-008]).
    /// </summary>
    public INotifyCollectionChangedSynchronizedViewList<PendingGroupInviteModel> GroupInvites { get; }

    [ObservableProperty]
    private InboundPendingRequestModel? _selectedRequest;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private bool _isLoading;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRequests))]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private int _requestCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDirectRequests))]
    private int _directRequestCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGroupInvites))]
    private int _groupInviteCount;

    /// <summary>True when one or more pending 1:1 contact requests are queued.</summary>
    public bool HasDirectRequests => DirectRequestCount > 0;

    /// <summary>True when one or more pending Group V2 invitations are queued.</summary>
    public bool HasGroupInvites => GroupInviteCount > 0;

    /// <summary>True when one or more pending requests are queued.</summary>
    public bool HasRequests => RequestCount > 0;

    /// <summary>True when no pending requests exist and background loading is not active.</summary>
    public bool IsEmpty => RequestCount == 0 && !IsLoading;

    /// <summary>The active persona identity whose incoming contact queue is managed.</summary>
    public PublicIdentityId? ActivePersonaId => _activePersonaId;

    /// <summary>
    /// Initializes the panel with the active persona identity and triggers initial request load.
    /// </summary>
    public async Task InitializeAsync(PublicIdentityId activePersonaId, CancellationToken ct = default)
    {
        _activePersonaId = activePersonaId;
        OnPropertyChanged(nameof(ActivePersonaId));
        await LoadRequestsAsync(ct).ConfigureAwait(true);
    }

    /// <summary>
    /// Refreshes the pending requests list using CQRS read projections ([VM-006]).
    /// </summary>
    [RelayCommand]
    public async Task LoadRequestsAsync(CancellationToken ct = default)
    {
        if (_activePersonaId == null)
        {
            return;
        }

        IsLoading = true;
        ErrorMessage = null;
        try
        {
            await _inboundRequestService.LoadRequestsForPersonaAsync(_activePersonaId.Value, ct).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load inbound pending requests for persona {PersonaId}", _activePersonaId);
            ErrorMessage = "Failed to load pending requests.";
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// Accepts an inbound request: approves contact, completes cryptographic handshake,
    /// and establishes an active 1-to-1 session.
    /// </summary>
    [RelayCommand]
    public async Task AcceptRequestAsync(InboundPendingRequestModel? request, CancellationToken ct = default)
    {
        if (request == null || _activePersonaId == null) return;

        _logger.LogInformation("Accepting inbound request from peer {PeerId}", request.RequesterId);
        try
        {
            await _inboundRequestService.AcceptRequestAsync(_activePersonaId.Value, request.RequesterId, ct).ConfigureAwait(true);
            StatusMessage = $"Accepted connection with {request.DisplayName}.";
            await NavigateToPeerChannelAsync(request.RequesterId, ct).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception while accepting inbound request from {PeerId}", request.RequesterId);
            ErrorMessage = "An unexpected error occurred while accepting request.";
        }
    }

    /// <summary>
    /// Rejects an inbound request: silently purges handshake envelope and marks contact rejected
    /// without sending wire feedback to the initiator.
    /// </summary>
    [RelayCommand]
    public async Task RejectRequestAsync(InboundPendingRequestModel? request, CancellationToken ct = default)
    {
        if (request == null || _activePersonaId == null) return;

        _logger.LogInformation("Rejecting inbound request from peer {PeerId}", request.RequesterId);
        try
        {
            await _inboundRequestService.RejectRequestAsync(_activePersonaId.Value, request.RequesterId, ct).ConfigureAwait(true);
            StatusMessage = $"Dismissed request from {request.DisplayName}.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception while rejecting inbound request from {PeerId}", request.RequesterId);
            ErrorMessage = "An unexpected error occurred while dismissing request.";
        }
    }

    /// <summary>
    /// Blocks an inbound requester: purges handshake and permanently blacklists the peer ID
    /// per SYS-BLOCK-WIRE-INDISTINGUISHABILITY (subsequent packets silently drop).
    /// </summary>
    [RelayCommand]
    public async Task BlockRequestAsync(InboundPendingRequestModel? request, CancellationToken ct = default)
    {
        if (request == null || _activePersonaId == null) return;

        _logger.LogInformation("Blocking peer {PeerId} per SYS-BLOCK-WIRE-INDISTINGUISHABILITY", request.RequesterId);
        try
        {
            await _inboundRequestService.BlockRequestAsync(_activePersonaId.Value, request.RequesterId, ct).ConfigureAwait(true);
            StatusMessage = $"Blocked {request.DisplayName}. Future packets will be silently dropped.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception while blocking peer {PeerId}", request.RequesterId);
            ErrorMessage = "An unexpected error occurred while blocking peer.";
        }
    }

    /// <summary>
    /// Accepts a pending Group V2 invitation. If the hosting relay is not yet linked by the
    /// active persona, obtains explicit user consent and links/bootstraps it first.
    /// </summary>
    [RelayCommand]
    public async Task AcceptGroupInviteAsync(PendingGroupInviteModel? invite, CancellationToken ct = default)
    {
        if (invite == null || _activePersonaId == null) return;

        _logger.LogInformation("Accepting group invitation {InvitationId} for '{GroupName}'", invite.InvitationId, invite.GroupName);
        ErrorMessage = null;

        try
        {
            PublicIdentityId? relayIdentityId = invite.RelayIdentityId;

            if (!string.IsNullOrWhiteSpace(invite.RelayEndpoint))
            {
                var entries = await _relayDirectory.ListAsync(ct).ConfigureAwait(true);
                var entry = entries.FirstOrDefault(r => string.Equals(
                    r.Endpoint.Value, invite.RelayEndpoint, StringComparison.OrdinalIgnoreCase));

                var isLinked = entry != null && entry.LinkedOwnerIdentityIds.Contains(_activePersonaId.Value);
                if (!isLinked)
                {
                    var dialogResult = await _dialogService.ShowAsync(new DialogRequest(
                        "Link Group Relay",
                        $"This group is hosted on Relay '{invite.RelayEndpoint}', which this persona has not linked yet. Link to this Relay and join '{invite.GroupName}'?",
                        "Link & Join",
                        "Cancel"), ct).ConfigureAwait(true);

                    if (dialogResult != DialogResult.Primary)
                    {
                        return;
                    }

                    RelayEndpoint endpoint;
                    try
                    {
                        endpoint = RelayEndpoint.Parse(invite.RelayEndpoint);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Could not parse group relay endpoint '{Endpoint}'", invite.RelayEndpoint);
                        ErrorMessage = "The group relay endpoint is not valid.";
                        return;
                    }

                    var linkResult = await _relayLinkWorkflow.LinkAndBootstrapRemoteRelayAsync(
                        _activePersonaId.Value,
                        Percolator.Domain.Identities.ValueObjects.DeviceId.Primary,
                        endpoint,
                        ct: ct).ConfigureAwait(true);

                    if (!linkResult.IsSuccess)
                    {
                        _logger.LogWarning("Relay link failed for '{Endpoint}': {Error}", invite.RelayEndpoint, linkResult.Error.Description);
                        ErrorMessage = $"Failed to link group relay: {linkResult.Error.Description}";
                        return;
                    }

                    relayIdentityId = linkResult.Value.RelayIdentityId;
                }
            }

            var acceptResult = await _inboundRequestService.AcceptGroupInviteAsync(
                _activePersonaId.Value, invite.InvitationId, ct).ConfigureAwait(true);

            if (!acceptResult.IsSuccess)
            {
                _logger.LogWarning("Group invite accept failed: {Error}", acceptResult.Error.Description);
                ErrorMessage = $"Failed to accept group invitation: {acceptResult.Error.Description}";
                return;
            }

            StatusMessage = $"Joined '{invite.GroupName}'.";
            if (relayIdentityId.HasValue)
            {
                _navigationState.NavigateToRelay(relayIdentityId.Value);
            }
            _navigationState.SelectConversation(acceptResult.Value);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception while accepting group invitation {InvitationId}", invite.InvitationId);
            ErrorMessage = "An unexpected error occurred while joining the group.";
        }
    }

    /// <summary>
    /// Declines a pending Group V2 invitation.
    /// </summary>
    [RelayCommand]
    public async Task DeclineGroupInviteAsync(PendingGroupInviteModel? invite, CancellationToken ct = default)
    {
        if (invite == null || _activePersonaId == null) return;

        _logger.LogInformation("Declining group invitation {InvitationId} for '{GroupName}'", invite.InvitationId, invite.GroupName);
        try
        {
            var result = await _inboundRequestService.DeclineGroupInviteAsync(
                _activePersonaId.Value, invite.InvitationId, ct).ConfigureAwait(true);

            if (!result.IsSuccess)
            {
                _logger.LogWarning("Group invite decline failed: {Error}", result.Error.Description);
                ErrorMessage = $"Failed to decline group invitation: {result.Error.Description}";
                return;
            }

            StatusMessage = $"Declined invitation to '{invite.GroupName}'.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception while declining group invitation {InvitationId}", invite.InvitationId);
            ErrorMessage = "An unexpected error occurred while declining the invitation.";
        }
    }

    private async Task NavigateToPeerChannelAsync(PublicIdentityId peerId, CancellationToken ct)
    {
        var timestampMs = (ulong)_timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var conversations = await _conversationQuery
            .GetConversationsAsync(_activePersonaId!.Value, timestampMs, ct)
            .ConfigureAwait(true);
        var channel = conversations.FirstOrDefault(c => c.RemotePeerId == peerId);
        if (channel == null)
        {
            return;
        }

        if (channel.RelayIdentityId.HasValue)
        {
            _navigationState.NavigateToRelay(channel.RelayIdentityId.Value);
        }
        _navigationState.SelectConversation(channel.ChannelId);
    }
}
