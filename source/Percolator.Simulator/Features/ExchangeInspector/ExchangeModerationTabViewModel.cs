// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.ExchangeInspector;

using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.Shell;

public sealed partial class ExchangeModerationTabViewModel : ViewModelBase
{
    private readonly IExchangeNodeFacade _facade;

    public ObservableCollection<PendingRegistrationReadModel> Registrations { get; } = new();

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    public ExchangeModerationTabViewModel(IExchangeNodeFacade facade)
    {
        _facade = facade ?? throw new ArgumentNullException(nameof(facade));
        _ = RefreshRegistrationsAsync();
    }

    [RelayCommand]
    public async Task RefreshRegistrationsAsync()
    {
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var list = await _facade.GetPendingRegistrationsAsync();
            Registrations.Clear();
            foreach (var r in list)
            {
                Registrations.Add(r);
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to load pending registrations: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static PublicIdentityId ParseToken(string hex)
    {
        var bytes = Convert.FromHexString(hex);
        return new PublicIdentityId(new Guid(bytes));
    }

    [RelayCommand]
    public async Task ApproveAsync(PendingRegistrationReadModel registration, CancellationToken ct)
    {
        if (registration == null) return;
        ErrorMessage = null;
        try
        {
            var token = ParseToken(registration.RoutingTokenHex);
            await _facade.ApproveRegistrationAsync(token, ct);
            await RefreshRegistrationsAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Approve registration failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task RejectAsync(PendingRegistrationReadModel registration, CancellationToken ct)
    {
        if (registration == null) return;
        ErrorMessage = null;
        try
        {
            var token = ParseToken(registration.RoutingTokenHex);
            await _facade.RejectRegistrationAsync(token, ct);
            await RefreshRegistrationsAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Reject registration failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task BlockAsync(PendingRegistrationReadModel registration, CancellationToken ct)
    {
        if (registration == null) return;
        ErrorMessage = null;
        try
        {
            var token = ParseToken(registration.RoutingTokenHex);
            await _facade.BlockRegistrationAsync(token, ct);
            await RefreshRegistrationsAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Block registration failed: {ex.Message}";
        }
    }
}
