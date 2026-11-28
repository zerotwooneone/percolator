// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.ExchangeInspector;

using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.Shell;

public sealed partial class ExchangePolicyTabViewModel : ViewModelBase
{
    private readonly IExchangeNodeFacade _facade;

    [ObservableProperty]
    private bool _isOpenStrategy;

    [ObservableProperty]
    private bool _isApprovalRequiredStrategy;

    [ObservableProperty]
    private bool _isClosedStrategy;

    [ObservableProperty]
    private bool _autoApproveLocalhost;

    [ObservableProperty]
    private bool _featurePreKeys;

    [ObservableProperty]
    private bool _featureProfiles;

    [ObservableProperty]
    private bool _featureBlobs;

    [ObservableProperty]
    private bool _featureGroups;

    [ObservableProperty]
    private bool _featureSwarmTracker;

    [ObservableProperty]
    private bool _featureTransferPipe;

    [ObservableProperty]
    private int _maxMailboxes;

    [ObservableProperty]
    private long _maxMailboxMegabytes;

    [ObservableProperty]
    private int _envelopeTtlDays;

    [ObservableProperty]
    private int _maxActiveSwarms;

    [ObservableProperty]
    private int _maxConcurrentPipes;

    [ObservableProperty]
    private bool _isAppliedSuccess;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    public ExchangePolicyTabViewModel(IExchangeNodeFacade facade)
    {
        _facade = facade ?? throw new ArgumentNullException(nameof(facade));
        LoadCurrentPolicy(_facade.CurrentPolicy.CurrentValue);
    }

    public void LoadCurrentPolicy(RelayHostingPolicy policy)
    {
        if (policy == null) return;

        IsOpenStrategy = policy.RegistrationStrategy == RelayRegistrationStrategy.Open;
        IsApprovalRequiredStrategy = policy.RegistrationStrategy == RelayRegistrationStrategy.ApprovalRequired;
        IsClosedStrategy = policy.RegistrationStrategy == RelayRegistrationStrategy.Closed;

        AutoApproveLocalhost = policy.AutoApproveLocalhost;

        FeaturePreKeys = policy.IsFeatureEnabled(RelayFeatureFlags.PreKeys);
        FeatureProfiles = policy.IsFeatureEnabled(RelayFeatureFlags.Profiles);
        FeatureBlobs = policy.IsFeatureEnabled(RelayFeatureFlags.Blobs);
        FeatureGroups = policy.IsFeatureEnabled(RelayFeatureFlags.Groups);
        FeatureSwarmTracker = policy.IsFeatureEnabled(RelayFeatureFlags.SwarmTracker);
        FeatureTransferPipe = policy.IsFeatureEnabled(RelayFeatureFlags.TransferPipe);

        MaxMailboxes = policy.MaxMailboxes;
        MaxMailboxMegabytes = policy.MaxMailboxBytes / (1024 * 1024);
        EnvelopeTtlDays = (int)policy.EnvelopeTtl.TotalDays;
        MaxActiveSwarms = policy.MaxActiveSwarms;
        MaxConcurrentPipes = policy.MaxConcurrentPipes;
    }

    [RelayCommand]
    public async Task ApplyPolicyChangesAsync()
    {
        IsBusy = true;
        ErrorMessage = null;
        IsAppliedSuccess = false;

        try
        {
            var strategy = IsApprovalRequiredStrategy
                ? RelayRegistrationStrategy.ApprovalRequired
                : (IsClosedStrategy ? RelayRegistrationStrategy.Closed : RelayRegistrationStrategy.Open);

            var flags = RelayFeatureFlags.None;
            if (FeaturePreKeys) flags |= RelayFeatureFlags.PreKeys;
            if (FeatureProfiles) flags |= RelayFeatureFlags.Profiles;
            if (FeatureBlobs) flags |= RelayFeatureFlags.Blobs;
            if (FeatureGroups) flags |= RelayFeatureFlags.Groups;
            if (FeatureSwarmTracker) flags |= RelayFeatureFlags.SwarmTracker;
            if (FeatureTransferPipe) flags |= RelayFeatureFlags.TransferPipe;

            var newPolicy = new RelayHostingPolicy(
                registrationStrategy: strategy,
                autoApproveLocalhost: AutoApproveLocalhost,
                enabledFeatures: flags,
                maxMailboxes: Math.Max(1, MaxMailboxes),
                maxMailboxBytes: Math.Max(1, MaxMailboxMegabytes) * 1024 * 1024,
                envelopeTtl: TimeSpan.FromDays(Math.Max(1, EnvelopeTtlDays)),
                maxActiveSwarms: Math.Max(1, MaxActiveSwarms),
                maxConcurrentPipes: Math.Max(1, MaxConcurrentPipes));

            await _facade.ApplyPolicyAsync(newPolicy);
            IsAppliedSuccess = true;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to apply policy: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
