// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.Dialogs;

using System;
using System.ComponentModel.DataAnnotations;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Application.Ports;
using Percolator.Common.Windowing;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Simulator.Features.RelayedChat;
using Percolator.Simulator.Features.Shell;
using Percolator.Simulator.Features.State;
using Percolator.Simulator.Features.Topology;

public sealed partial class AddExchangeDialogViewModel : ViewModelBase
{
    private readonly IDialogResultContext<SimulatedNodeId> _dialogContext;
    private readonly ISimulatorTopologyStateService _topologyState;
    private readonly IPortReservationService _portReservationService;

    [ObservableProperty]
    [Required(ErrorMessage = "Name is required.")]
    [MinLength(2, ErrorMessage = "Name must be at least 2 characters.")]
    private string _displayName;

    [ObservableProperty]
    private bool _isAutoPort = true;

    [ObservableProperty]
    private bool _isCustomPort;

    [ObservableProperty]
    [Range(5100, 5199, ErrorMessage = "Port must be in canonical range 5100..5199.")]
    private int _customPort = 5100;

    [ObservableProperty]
    private bool _listenOnLan = true;

    [ObservableProperty]
    private string _advertisedHost = LanAddressDetector.DetectPrimaryLanIpv4();

    [ObservableProperty]
    private bool _isOpenStrategy = true;

    [ObservableProperty]
    private bool _isApprovalRequiredStrategy;

    [ObservableProperty]
    private bool _isClosedStrategy;

    [ObservableProperty]
    private bool _autoApproveLocalhost = true;

    [ObservableProperty]
    private bool _enablePreKeys = true;

    [ObservableProperty]
    private bool _enableProfiles = true;

    [ObservableProperty]
    private bool _enableBlobs = true;

    [ObservableProperty]
    private bool _enableGroups = true;

    [ObservableProperty]
    private bool _enableSwarmTracker = true;

    [ObservableProperty]
    private bool _enableTransferPipe = true;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    public RelayRegistrationStrategy SelectedStrategy =>
        IsApprovalRequiredStrategy ? RelayRegistrationStrategy.ApprovalRequired :
        IsClosedStrategy ? RelayRegistrationStrategy.Closed :
        RelayRegistrationStrategy.Open;

    public AddExchangeDialogViewModel(
        IDialogResultContext<SimulatedNodeId> dialogContext,
        ISimulatorTopologyStateService topologyState,
        IPortReservationService portReservationService)
    {
        _dialogContext = dialogContext ?? throw new ArgumentNullException(nameof(dialogContext));
        _topologyState = topologyState ?? throw new ArgumentNullException(nameof(topologyState));
        _portReservationService = portReservationService ?? throw new ArgumentNullException(nameof(portReservationService));

        var counter = _topologyState.Exchanges.Count + 1;
        _displayName = $"Relay-{counter}";
    }

    partial void OnIsAutoPortChanged(bool value)
    {
        if (value && IsCustomPort)
        {
            IsCustomPort = false;
        }
    }

    partial void OnIsCustomPortChanged(bool value)
    {
        if (value && IsAutoPort)
        {
            IsAutoPort = false;
        }
    }

    partial void OnIsOpenStrategyChanged(bool value)
    {
        if (value)
        {
            IsApprovalRequiredStrategy = false;
            IsClosedStrategy = false;
        }
    }

    partial void OnIsApprovalRequiredStrategyChanged(bool value)
    {
        if (value)
        {
            IsOpenStrategy = false;
            IsClosedStrategy = false;
        }
    }

    partial void OnIsClosedStrategyChanged(bool value)
    {
        if (value)
        {
            IsOpenStrategy = false;
            IsApprovalRequiredStrategy = false;
        }
    }

    [RelayCommand]
    public async Task CreateAsync(CancellationToken ct)
    {
        ValidateAllProperties();
        if (HasErrors) return;

        IsBusy = true;
        ErrorMessage = null;
        try
        {
            int? preferredPort = IsAutoPort ? null : CustomPort;

            var flags = RelayFeatureFlags.None;
            if (EnablePreKeys) flags |= RelayFeatureFlags.PreKeys;
            if (EnableProfiles) flags |= RelayFeatureFlags.Profiles;
            if (EnableBlobs) flags |= RelayFeatureFlags.Blobs;
            if (EnableGroups) flags |= RelayFeatureFlags.Groups;
            if (EnableSwarmTracker) flags |= RelayFeatureFlags.SwarmTracker;
            if (EnableTransferPipe) flags |= RelayFeatureFlags.TransferPipe;

            var policy = RelayHostingPolicy.Default with
            {
                RegistrationStrategy = SelectedStrategy,
                AutoApproveLocalhost = AutoApproveLocalhost,
                EnabledFeatures = flags
            };

            var advertisedHost = ListenOnLan ? AdvertisedHost.Trim() : null;
            var nodeId = await _topologyState.SpawnExchangeAsync(
                DisplayName.Trim(),
                preferredPort,
                policy,
                ListenOnLan,
                advertisedHost,
                ct);
            _dialogContext.Close(nodeId);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to spawn exchange: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        _dialogContext.Cancel();
    }
}
