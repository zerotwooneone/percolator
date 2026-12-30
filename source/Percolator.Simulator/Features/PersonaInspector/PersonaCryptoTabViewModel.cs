// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.PersonaInspector;

using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.Shell;
using R3;

public sealed partial class PersonaCryptoTabViewModel : ViewModelBase
{
    private readonly IPersonaNodeFacade _facade;

    [ObservableProperty]
    private string _identityKeyHex = string.Empty;

    [ObservableProperty]
    private string _signedPreKeyHex = string.Empty;

    [ObservableProperty]
    private int _signedPreKeyId;

    [ObservableProperty]
    private int _availableOpkCount;

    [ObservableProperty]
    private bool _isOpkPoolLow;

    [ObservableProperty]
    private int _totalActiveSessions;

    [ObservableProperty]
    private int _availablePqOpkCount;

    [ObservableProperty]
    private int _pqSignedPreKeyId;

    [ObservableProperty]
    private bool _isPqOpkPoolLow;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    public PersonaCryptoTabViewModel(IPersonaNodeFacade facade)
    {
        _facade = facade ?? throw new ArgumentNullException(nameof(facade));

        _facade.Events
            .Where(evt => evt is PersonaCryptoStateChangedEvent)
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(evt =>
            {
                _ = RefreshCryptoStateAsync();
            })
            .AddTo(ref Bag);

        _ = RefreshCryptoStateAsync();
    }

    [RelayCommand]
    public async Task RefreshCryptoStateAsync()
    {
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var state = await _facade.GetCryptoStateAsync();
            IdentityKeyHex = state.IdentityKeyHex;
            SignedPreKeyHex = state.SignedPreKeyHex;
            SignedPreKeyId = state.SignedPreKeyId;
            AvailableOpkCount = state.ActiveOneTimePreKeyCount;
            IsOpkPoolLow = state.ActiveOneTimePreKeyCount < 35;
            TotalActiveSessions = state.TotalActiveSessions;
            AvailablePqOpkCount = state.ActivePqOneTimePreKeyCount;
            PqSignedPreKeyId = state.PqSignedPreKeyId;
            IsPqOpkPoolLow = state.ActivePqOneTimePreKeyCount < 35;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to read cryptographic state: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task RotateSignedPreKeyAsync(CancellationToken ct)
    {
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var result = await _facade.RotateSignedPreKeyAsync(ct);
            if (result.IsFailure)
            {
                ErrorMessage = $"Rotate SPK failed: {result.Error.Description}";
            }
            else
            {
                await RefreshCryptoStateAsync();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Rotate SPK error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task ReplenishOpkPoolAsync(CancellationToken ct)
    {
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var result = await _facade.ReplenishOneTimePreKeysAsync(ct);
            if (result.IsFailure)
            {
                ErrorMessage = $"Replenish OPKs failed: {result.Error.Description}";
            }
            else
            {
                await RefreshCryptoStateAsync();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Replenish OPKs error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
