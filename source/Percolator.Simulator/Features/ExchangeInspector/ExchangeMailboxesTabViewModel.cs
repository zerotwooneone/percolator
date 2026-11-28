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

public sealed partial class ExchangeMailboxesTabViewModel : ViewModelBase
{
    private readonly IExchangeNodeFacade _facade;

    public ObservableCollection<ExchangeMailboxQueueReadModel> Mailboxes { get; } = new();

    [ObservableProperty]
    private string? _actionStatusMessage;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    public ExchangeMailboxesTabViewModel(IExchangeNodeFacade facade)
    {
        _facade = facade ?? throw new ArgumentNullException(nameof(facade));
        _ = RefreshMailboxesAsync();
    }

    [RelayCommand]
    public async Task RefreshMailboxesAsync()
    {
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var list = await _facade.GetMailboxQueuesAsync();
            Mailboxes.Clear();
            foreach (var m in list)
            {
                Mailboxes.Add(m);
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to read mailbox queues: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task PurgeExpiredAsync(CancellationToken ct)
    {
        IsBusy = true;
        ErrorMessage = null;
        ActionStatusMessage = null;
        try
        {
            await _facade.PurgeExpiredEnvelopesAsync(ct);
            ActionStatusMessage = "Purged expired envelopes from all hosted mailboxes.";
            await RefreshMailboxesAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Purge error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task FlipBitAsync()
    {
        ErrorMessage = null;
        ActionStatusMessage = null;
        try
        {
            var success = await _facade.FlipMailboxEnvelopeBitAsync();
            ActionStatusMessage = success
                ? "Injected 1-bit tampering corruption into active mailbox envelope payload."
                : "No active queued envelopes found to mutate.";
            await RefreshMailboxesAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Tamper error: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task DuplicateEnvelopeAsync()
    {
        ErrorMessage = null;
        ActionStatusMessage = null;
        try
        {
            var success = await _facade.DuplicateMailboxEnvelopeAsync();
            ActionStatusMessage = success
                ? "Duplicated active envelope in queue to test out-of-order replay defense."
                : "No active queued envelopes found to duplicate.";
            await RefreshMailboxesAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Duplicate error: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task ShuffleQueueAsync()
    {
        ErrorMessage = null;
        ActionStatusMessage = null;
        try
        {
            var success = await _facade.ShuffleMailboxQueueAsync();
            ActionStatusMessage = success
                ? "Permuted mailbox envelope order to test out-of-order drainage."
                : "No active queues to shuffle.";
            await RefreshMailboxesAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Shuffle error: {ex.Message}";
        }
    }
}
