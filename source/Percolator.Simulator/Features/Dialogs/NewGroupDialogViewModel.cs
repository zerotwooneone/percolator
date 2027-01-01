// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.Dialogs;

using System;
using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Common.Windowing;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.Shell;
using Percolator.Simulator.Features.State;
using Percolator.Simulator.Features.Topology;

public sealed partial class ContactCheckItemViewModel : ObservableObject
{
    public PublicIdentityId ContactId { get; }
    public string DisplayName { get; }
    public string KeyHex { get; }

    [ObservableProperty]
    private bool _isSelected;

    public ContactCheckItemViewModel(PublicIdentityId contactId, string displayName, string keyHex)
    {
        ContactId = contactId;
        DisplayName = displayName;
        KeyHex = keyHex;
    }
}

public sealed partial class NewGroupDialogViewModel : ViewModelBase
{
    private readonly IDialogContext<SimulatedNodeId, ChannelId> _dialogContext;
    private readonly ISimulatorTopologyStateService _topologyState;
    private readonly IPersonaNodeFacade _facade;

    [ObservableProperty]
    [Required(ErrorMessage = "Group title is required.")]
    [MinLength(2, ErrorMessage = "Title must be at least 2 characters.")]
    private string _groupTitle = string.Empty;

    public ObservableCollection<RelayOption> AvailableRelays { get; } = new();

    [ObservableProperty]
    private RelayOption? _selectedRelay;

    public ObservableCollection<ContactCheckItemViewModel> Contacts { get; } = new();

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    public NewGroupDialogViewModel(
        IDialogContext<SimulatedNodeId, ChannelId> dialogContext,
        ISimulatorTopologyStateService topologyState)
    {
        _dialogContext = dialogContext ?? throw new ArgumentNullException(nameof(dialogContext));
        _topologyState = topologyState ?? throw new ArgumentNullException(nameof(topologyState));

        if (!_topologyState.TryGetPersonaFacade(_dialogContext.Data, out var facade))
        {
            throw new InvalidOperationException($"Persona facade for {_dialogContext.Data} not found.");
        }
        _facade = facade;

        _groupTitle = "Project Alpha";
        _ = LoadRelaysAndContactsAsync();
    }

    private async Task LoadRelaysAndContactsAsync()
    {
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            // Populate linked / available relays
            var linked = await _facade.GetLinkedExchangesAsync();
            AvailableRelays.Clear();
            foreach (var link in linked)
            {
                AvailableRelays.Add(new RelayOption($"{link.Endpoint.Host}:{link.Endpoint.Port} (Linked)", link.Endpoint));
            }

            if (AvailableRelays.Count == 0)
            {
                foreach (var ex in _topologyState.Exchanges)
                {
                    AvailableRelays.Add(new RelayOption($"{ex.DisplayName} ({ex.EndpointText})", ex.Endpoint, IsSelfHosted: true));
                }
            }

            SelectedRelay = AvailableRelays.FirstOrDefault(o => !o.IsSelfHosted && o.Endpoint is not null)
                            ?? AvailableRelays.FirstOrDefault(o => o.Endpoint is not null);

            // Populate other personas in the workbench topology as candidate group members
            Contacts.Clear();
            foreach (var p in _topologyState.Personas)
            {
                if (p.NodeId != _dialogContext.Data && _topologyState.TryGetPersonaFacade(p.NodeId, out var peerFacade))
                {
                    var hex = peerFacade.PublicIdentityId.ToString();
                    Contacts.Add(new ContactCheckItemViewModel(peerFacade.PublicIdentityId, peerFacade.DisplayName, hex[..8]));
                }
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to initialize group dialog: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task CreateGroupAsync(CancellationToken ct)
    {
        ValidateAllProperties();
        if (HasErrors) return;

        if (SelectedRelay?.Endpoint == null)
        {
            ErrorMessage = "Select an active Sovereign Exchange to host the group ledger.";
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var selectedMembers = Contacts.Where(c => c.IsSelected).Select(c => c.ContactId).ToList();
            var result = await _facade.CreateGroupAsync(GroupTitle.Trim(), SelectedRelay.Endpoint, selectedMembers, ct: ct);
            if (result.IsSuccess)
            {
                _dialogContext.Close(result.Value);
            }
            else
            {
                ErrorMessage = $"Failed to create group: {result.Error.Description}";
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error creating group: {ex.Message}";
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
