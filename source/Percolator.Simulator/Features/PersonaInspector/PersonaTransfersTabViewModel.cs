// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.PersonaInspector;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.Shell;
using Percolator.Simulator.Platform;
using R3;

public sealed partial class TransferRowModel : ObservableObject
{
    public TransferSessionId SessionId { get; }
    public TransferRole Role { get; }
    public RootDirectoryPath? LocalRootPath { get; }

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private string _progressText = string.Empty;

    [ObservableProperty]
    private string _peersText = string.Empty;

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private bool _isPendingConsent;

    [ObservableProperty]
    private bool _isInFlight;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private bool _isSeeding;

    [ObservableProperty]
    private bool _canCancel;

    public TransferRowModel(TransferSessionReadModel session)
    {
        SessionId = session.SessionId;
        Role = session.Role;
        LocalRootPath = session.LocalRootPath;
        UpdateState(session);
    }

    public void UpdateState(TransferSessionReadModel session)
    {
        Name = session.RootName.Value;
        StatusText = session.Status switch
        {
            TransferSessionState.Offered => "Offered",
            TransferSessionState.PendingConsent => "Pending Consent",
            TransferSessionState.InFlight => "Downloading",
            TransferSessionState.Paused => "Paused",
            TransferSessionState.Completed => "Completed",
            TransferSessionState.Seeding => "Seeding",
            TransferSessionState.Stalled => "Stalled",
            TransferSessionState.Cancelled => "Cancelled",
            TransferSessionState.Failed => "Failed",
            _ => session.Status.ToString()
        };

        var totalBytes = session.TotalBytes.Bytes;
        var downloadedBytes = session.DownloadedBytes.Bytes;
        ProgressPercent = totalBytes > 0 ? (double)downloadedBytes / totalBytes * 100d : 0d;
        ProgressText = $"{FormatBytes(downloadedBytes)} / {FormatBytes(totalBytes)} ({ProgressPercent:0}%)";
        PeersText = $"{session.ConnectedPeers.Count} peer(s), {FormatBytes(session.DownloadSpeed.BytesPerSecond)}/s";

        IsPendingConsent = session.Status == TransferSessionState.PendingConsent;
        IsInFlight = session.Status == TransferSessionState.InFlight;
        IsPaused = session.Status == TransferSessionState.Paused;
        IsSeeding = session.Status == TransferSessionState.Seeding;
        CanCancel = session.Status is TransferSessionState.PendingConsent
            or TransferSessionState.InFlight
            or TransferSessionState.Paused;
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:0.#} {units[unit]}";
    }
}

public sealed partial class PersonaTransfersTabViewModel : ViewModelBase
{
    private sealed record AutoAcceptConfig(RootDirectoryPath Folder);

    private readonly IPersonaNodeFacade _facade;
    private readonly ISimulatorFilePickerService _filePicker;
    private readonly HashSet<TransferSessionId> _autoAcceptedIds = new();

    public ObservableCollection<TransferRowModel> Transfers { get; } = new();

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isPollingActive;

    private AutoAcceptConfig? AutoAccept { get; set; }

    [ObservableProperty]
    private string _autoAcceptFolderText = "No folder chosen";

    /// <summary>False until a destination folder is chosen — disables the auto-accept checkbox.</summary>
    [ObservableProperty]
    private bool _hasAutoAcceptFolder;

    private RootDirectoryPath? _lastAutoAcceptFolder;

    public bool IsAutoAcceptEnabled
    {
        get => AutoAccept is not null;
        set
        {
            AutoAccept = value && _lastAutoAcceptFolder is { } folder
                ? new AutoAcceptConfig(folder)
                : null;
            OnPropertyChanged();
        }
    }

    public PersonaTransfersTabViewModel(
        IPersonaNodeFacade facade,
        ISimulatorFilePickerService filePicker,
        TimeProvider? timeProvider = null)
    {
        _facade = facade ?? throw new ArgumentNullException(nameof(facade));
        _filePicker = filePicker ?? throw new ArgumentNullException(nameof(filePicker));

        Observable.Interval(TimeSpan.FromSeconds(1), timeProvider ?? TimeProvider.System)
            .ObserveOnCurrentSynchronizationContext()
            .Where(_ => IsPollingActive)
            .SubscribeAwait(async (_, ct) => await RefreshTransfersAsync(ct), AwaitOperation.Drop)
            .AddTo(ref Bag);

        _ = RefreshTransfersAsync(CancellationToken.None);
    }

    [RelayCommand]
    public async Task RefreshTransfersAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var sessions = await _facade.GetFileTransfersAsync(ct);
            var byId = sessions.ToDictionary(s => s.SessionId);

            for (var i = Transfers.Count - 1; i >= 0; i--)
            {
                if (!byId.ContainsKey(Transfers[i].SessionId))
                {
                    Transfers.RemoveAt(i);
                }
            }

            foreach (var session in sessions)
            {
                var existing = Transfers.FirstOrDefault(r => r.SessionId == session.SessionId);
                if (existing is null)
                {
                    Transfers.Add(new TransferRowModel(session));
                }
                else
                {
                    existing.UpdateState(session);
                }
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to load transfers: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }

        await TryAutoAcceptPendingAsync(ct);
    }

    private async Task TryAutoAcceptPendingAsync(CancellationToken ct)
    {
        var config = AutoAccept;
        if (config is null)
        {
            return;
        }

        foreach (var row in Transfers.Where(r => r.IsPendingConsent).ToList())
        {
            if (!_autoAcceptedIds.Add(row.SessionId))
            {
                continue;
            }

            try
            {
                var result = await _facade.AcceptFileTransferAsync(row.SessionId, config.Folder, ct);
                if (result.IsFailure)
                {
                    _autoAcceptedIds.Remove(row.SessionId);
                    ErrorMessage = $"Auto-accept failed: {result.Error.Description}";
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Per-item fault tolerance — one row's throw must not abort the
                // remaining rows or escape into the polling subscription.
                _autoAcceptedIds.Remove(row.SessionId);
                ErrorMessage = $"Auto-accept error: {ex.Message}";
            }
        }
    }

    [RelayCommand]
    public async Task ChooseAutoAcceptFolderAsync(CancellationToken ct)
    {
        var path = await _filePicker.PickFolderAsync("Select Auto-Accept Destination Folder");
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var folder = RootDirectoryPath.Parse(path);
        _lastAutoAcceptFolder = folder;
        HasAutoAcceptFolder = true;
        AutoAccept = new AutoAcceptConfig(folder);
        AutoAcceptFolderText = folder.Value;
        OnPropertyChanged(nameof(IsAutoAcceptEnabled));
    }

    [RelayCommand]
    public async Task AcceptAsync(TransferRowModel row, CancellationToken ct)
    {
        if (row is null) return;
        ErrorMessage = null;
        try
        {
            var path = await _filePicker.PickFolderAsync("Select Destination Folder");
            if (string.IsNullOrWhiteSpace(path)) return;

            var result = await _facade.AcceptFileTransferAsync(row.SessionId, RootDirectoryPath.Parse(path), ct);
            if (result.IsFailure)
            {
                ErrorMessage = $"Accept failed: {result.Error.Description}";
            }
            else
            {
                await RefreshTransfersAsync(ct);
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Accept error: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task PauseAsync(TransferRowModel row, CancellationToken ct)
    {
        if (row is null) return;
        await RunTransferActionAsync(
            () => _facade.PauseFileTransferAsync(row.SessionId, ct),
            "Pause",
            ct);
    }

    [RelayCommand]
    public async Task ResumeAsync(TransferRowModel row, CancellationToken ct)
    {
        if (row is null) return;
        await RunTransferActionAsync(
            () => _facade.ResumeFileTransferAsync(row.SessionId, ct),
            "Resume",
            ct);
    }

    [RelayCommand]
    public async Task CancelAsync(TransferRowModel row, CancellationToken ct)
    {
        if (row is null) return;
        var reason = row.Role == TransferRole.Recipient
            ? TransferTerminationReason.UserDeclined
            : TransferTerminationReason.SenderCancelled;
        await RunTransferActionAsync(
            () => _facade.CancelFileTransferAsync(row.SessionId, reason, ct),
            "Cancel",
            ct);
    }

    [RelayCommand]
    public async Task StopSeedingAsync(TransferRowModel row, CancellationToken ct)
    {
        if (row is null) return;
        await RunTransferActionAsync(
            () => _facade.StopSeedingFileTransferAsync(row.SessionId, ct),
            "Stop seeding",
            ct);
    }

    private async Task RunTransferActionAsync(Func<Task<Percolator.Domain.Common.DomainResult>> action, string actionName, CancellationToken ct)
    {
        ErrorMessage = null;
        try
        {
            var result = await action();
            if (result.IsFailure)
            {
                ErrorMessage = $"{actionName} failed: {result.Error.Description}";
            }
            else
            {
                await RefreshTransfersAsync(ct);
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"{actionName} error: {ex.Message}";
        }
    }
}
