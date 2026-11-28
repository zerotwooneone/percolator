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

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    public PersonaInboundRequestsTabViewModel(IPersonaNodeFacade facade)
    {
        _facade = facade ?? throw new ArgumentNullException(nameof(facade));
        
        _facade.Events
            .Where(evt => evt is PersonaInboundRequestReceivedEvent or PersonaInboundRequestResolvedEvent)
            .Subscribe(evt =>
            {
                _ = RefreshRequestsAsync();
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
            var list = await _facade.GetPendingInboundRequestsAsync();
            Requests.Clear();
            foreach (var r in list)
            {
                Requests.Add(r);
            }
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
}
