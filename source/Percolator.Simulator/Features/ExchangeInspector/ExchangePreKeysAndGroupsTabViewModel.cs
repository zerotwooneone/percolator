// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.ExchangeInspector;

using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.RelayedChat;
using Percolator.Simulator.Features.Shell;

public sealed partial class ExchangePreKeysAndGroupsTabViewModel : ViewModelBase
{
    private readonly IExchangeNodeFacade _facade;

    public ObservableCollection<HostedPreKeySummaryReadModel> PreKeys { get; } = new();
    public ObservableCollection<HostedGroupLedgerReadModel> GroupLedgers { get; } = new();

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    public ExchangePreKeysAndGroupsTabViewModel(IExchangeNodeFacade facade)
    {
        _facade = facade ?? throw new ArgumentNullException(nameof(facade));
        _ = RefreshDataAsync();
    }

    [RelayCommand]
    public async Task RefreshDataAsync()
    {
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var preKeys = await _facade.GetHostedPreKeySummariesAsync();
            PreKeys.Clear();
            foreach (var pk in preKeys)
            {
                PreKeys.Add(pk);
            }

            var groups = await _facade.GetHostedGroupLedgersAsync();
            GroupLedgers.Clear();
            foreach (var g in groups)
            {
                GroupLedgers.Add(g);
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to load prekeys and groups: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
