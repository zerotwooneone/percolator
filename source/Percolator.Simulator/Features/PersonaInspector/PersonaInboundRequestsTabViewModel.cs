// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.PersonaInspector;

using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.Shell;
using R3;

public sealed partial class PersonaInboundRequestsTabViewModel : ViewModelBase
{
    private readonly IPersonaNodeFacade _facade;

    public ObservableCollection<PendingInboundRequestReadModel> Requests { get; } = new();
    public ObservableCollection<PendingGroupInviteReadModel> GroupInvites { get; } = new();
    public ObservableCollection<IntroductionConsentReadModel> Introductions { get; } = new();

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _hasAnyPendingRequests;

    public PersonaInboundRequestsTabViewModel(IPersonaNodeFacade facade)
    {
        _facade = facade ?? throw new ArgumentNullException(nameof(facade));

        _facade.Events
            .Where(evt => evt is PersonaInboundRequestReceivedEvent
                       or PersonaInboundRequestResolvedEvent
                       or PersonaGroupInvitationReceivedEvent
                       or PersonaIntroductionConsentRequestedEvent
                       or PersonaIntroductionConsentResolvedEvent
                       or PersonaChannelUpdatedEvent)
            .ObserveOnCurrentSynchronizationContext()
            .SubscribeAwait(async (_,ct) =>
            {
                await RefreshRequestsAsync();
            })
            .AddTo(ref Bag);

        _ = RefreshRequestsAsync();
    }

    [RelayCommand]
    public async Task RefreshRequestsAsync()
    {
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var reqList = await _facade.GetPendingInboundRequestsAsync();
            Requests.Clear();
            foreach (var r in reqList)
            {
                Requests.Add(r);
            }

            var inviteList = await _facade.GetPendingGroupInvitesAsync();
            GroupInvites.Clear();
            foreach (var inv in inviteList)
            {
                GroupInvites.Add(inv);
            }

            var introList = await _facade.GetPendingIntroductionConsentsAsync();
            Introductions.Clear();
            foreach (var intro in introList)
            {
                Introductions.Add(intro);
            }

            HasAnyPendingRequests = Requests.Count > 0 || GroupInvites.Count > 0 || Introductions.Count > 0;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to load inbound requests: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task ApproveAsync(PendingInboundRequestReadModel request, CancellationToken ct)
    {
        if (request == null) return;
        ErrorMessage = null;
        try
        {
            var result = await _facade.ApproveInboundRequestAsync(request.RequesterId, ct);
            if (result.IsFailure)
            {
                ErrorMessage = $"Approve failed: {result.Error.Description}";
            }
            else
            {
                await RefreshRequestsAsync();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Approve error: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task RejectAsync(PendingInboundRequestReadModel request, CancellationToken ct)
    {
        if (request == null) return;
        ErrorMessage = null;
        try
        {
            var result = await _facade.RejectInboundRequestAsync(request.RequesterId, ct);
            if (result.IsFailure)
            {
                ErrorMessage = $"Reject failed: {result.Error.Description}";
            }
            else
            {
                await RefreshRequestsAsync();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Reject error: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task BlockAsync(PendingInboundRequestReadModel request, CancellationToken ct)
    {
        if (request == null) return;
        ErrorMessage = null;
        try
        {
            var result = await _facade.BlockInboundRequestAsync(request.RequesterId, ct);
            if (result.IsFailure)
            {
                ErrorMessage = $"Block failed: {result.Error.Description}";
            }
            else
            {
                await RefreshRequestsAsync();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Block error: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task AcceptGroupInviteAsync(PendingGroupInviteReadModel invite, CancellationToken ct)
    {
        if (invite == null) return;
        ErrorMessage = null;
        try
        {
            var result = await _facade.AcceptGroupInviteAsync(invite.InvitationId, ct);
            if (result.IsFailure)
            {
                ErrorMessage = $"Accept group invite failed: {result.Error.Description}";
            }
            else
            {
                await RefreshRequestsAsync();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Accept group invite error: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task AllowIntroductionAsync(IntroductionConsentReadModel consent, CancellationToken ct)
    {
        if (consent == null) return;
        ErrorMessage = null;
        try
        {
            var result = await _facade.RespondToIntroductionConsentAsync(consent.RequestId, IntroductionConsentDecision.Allow, ct);
            if (result.IsFailure)
            {
                ErrorMessage = $"Allow introduction failed: {result.Error.Description}";
            }
            else
            {
                await RefreshRequestsAsync();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Allow introduction error: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task DeclineIntroductionAsync(IntroductionConsentReadModel consent, CancellationToken ct)
    {
        if (consent == null) return;
        ErrorMessage = null;
        try
        {
            var result = await _facade.RespondToIntroductionConsentAsync(consent.RequestId, IntroductionConsentDecision.Decline, ct);
            if (result.IsFailure)
            {
                ErrorMessage = $"Decline introduction failed: {result.Error.Description}";
            }
            else
            {
                await RefreshRequestsAsync();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Decline introduction error: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task DeclineGroupInviteAsync(PendingGroupInviteReadModel invite, CancellationToken ct)
    {
        if (invite == null) return;
        ErrorMessage = null;
        try
        {
            var result = await _facade.DeclineGroupInviteAsync(invite.InvitationId, ct);
            if (result.IsFailure)
            {
                ErrorMessage = $"Decline group invite failed: {result.Error.Description}";
            }
            else
            {
                await RefreshRequestsAsync();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Decline group invite error: {ex.Message}";
        }
    }
}
