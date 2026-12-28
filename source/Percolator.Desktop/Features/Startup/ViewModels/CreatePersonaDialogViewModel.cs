// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Delivery.Ports;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Validation;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Startup.Models;
using Percolator.Desktop.ViewModels;
using Percolator.Domain.Delivery.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Desktop.Features.Startup.ViewModels;

/// <summary>
/// Presentation model for an individual connected relay item inside the persona customize dialog.
/// </summary>
public sealed partial class PersonaRelayItemViewModel : ViewModelBase
{
    public PublicIdentityId RelayId { get; }
    public string DisplayName { get; }
    public string Endpoint { get; }
    public bool IsLocalHost { get; }
    public RelayBindingStatus InitialStatus { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanged))]
    private bool _isEnabled;

    public bool HasChanged => IsEnabled != (InitialStatus == RelayBindingStatus.Active);

    public PersonaRelayItemViewModel(PersonaRelayLinkReadModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        RelayId = model.RelayIdentityId;
        DisplayName = model.DisplayName;
        Endpoint = model.Endpoint.Value;
        IsLocalHost = model.IsLocalRelayHost;
        InitialStatus = model.Status;
        _isEnabled = model.Status == RelayBindingStatus.Active;
    }
}

/// <summary>
/// ViewModel for the create/edit persona dialog ([INV-DESKTOP-PRESENTATION-MODELS]).
/// Create mode generates a candidate identity whose deterministic identicon the avatar
/// picker previews; "re-roll" samples a new identity. Edit mode pins the existing
/// identity — the avatar cannot change without changing the persona.
/// The host window closes when the injected dialog context completes.
/// </summary>
public partial class CreatePersonaDialogViewModel : ViewModelBase
{
    private readonly IDialogContext<PersonaEditorInput, PersonaEditorResult?> _dialogContext;
    private readonly IIdenticonGenerator _identicons;
    private readonly IPersonaRelayQueryService _relayQuery;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IDialogService _dialogService;
    private readonly IFilePickerService _filePickerService;

    private readonly ObservableCollection<PersonaRelayItemViewModel> _connectedRelays = new();
    public ReadOnlyObservableCollection<PersonaRelayItemViewModel> ConnectedRelays { get; }

    private PublicIdentityId _candidateId;
    private bool _isEdit;

    public CreatePersonaDialogViewModel(
        IDialogContext<PersonaEditorInput, PersonaEditorResult?> dialogContext,
        IIdenticonGenerator identicons,
        IPersonaRelayQueryService relayQuery,
        IRelayDirectory relayDirectory,
        IDialogService dialogService,
        IFilePickerService filePickerService)
    {
        _dialogContext = dialogContext ?? throw new ArgumentNullException(nameof(dialogContext));
        _identicons = identicons ?? throw new ArgumentNullException(nameof(identicons));
        _relayQuery = relayQuery ?? throw new ArgumentNullException(nameof(relayQuery));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _filePickerService = filePickerService ?? throw new ArgumentNullException(nameof(filePickerService));

        ConnectedRelays = new ReadOnlyObservableCollection<PersonaRelayItemViewModel>(_connectedRelays);

        var input = dialogContext.Data;
        // Must precede Initialize* — OnPreferredPortChanged gates validation on this flag.
        IsPortEditorVisible = input?.ShowPortEditor ?? false;
        if (input is not null && input.IsEdit && input.IdentityId.HasValue)
        {
            InitializeForEdit(
                input.DisplayName ?? string.Empty,
                input.PreferredPort ?? PersonaDirectoryService.DefaultPreferredPort,
                input.IdentityId.Value,
                input.StatusBio,
                input.AvatarPng);
        }
        else
        {
            InitializeForCreate(input?.PreferredPort);
        }
    }

    [ObservableProperty]
    private string _title = "Create Persona";

    [ObservableProperty]
    private string _primaryText = "Create Persona";

    [ObservableProperty]
    private AvatarPresentation? _avatar;

    /// <summary>Avatar re-roll is only meaningful while creating (identity not yet persisted).</summary>
    [ObservableProperty]
    private bool _canRerollAvatar = true;

    [ObservableProperty]
    private bool _hasConnectedRelays;

    [ObservableProperty]
    [NotWhitespace(ErrorMessage = "Display name is required.")]
    [MaxLength(32, ErrorMessage = "Display name must be 32 characters or fewer.")]
    [NotifyDataErrorInfo]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _displayName = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private int _preferredPort = PersonaDirectoryService.DefaultPreferredPort;

    /// <summary>True only for the self-hosted Exchange edit path — personas lease no ports.</summary>
    [ObservableProperty]
    private bool _isPortEditorVisible;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string? _portErrorMessage;

    /// <summary>Port validation is gated on <see cref="IsPortEditorVisible"/>: a hidden editor can never produce an error.</summary>
    partial void OnPreferredPortChanged(int value)
    {
        PortErrorMessage = IsPortEditorVisible && value is < 1024 or > 65535
            ? "Port must be between 1024 and 65535."
            : null;
    }

    /// <summary>
    /// Persona profile fields — only shown when <see cref="IsPortEditorVisible"/> is false
    /// (the shared Exchange edit path has no bio/avatar).
    /// </summary>
    [ObservableProperty]
    [MaxLength(Percolator.Domain.Identities.ValueObjects.StatusBio.MaxLength,
        ErrorMessage = "Status bio must be 512 characters or fewer.")]
    [NotifyDataErrorInfo]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string? _statusBio;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomAvatar))]
    private byte[]? _customAvatarPng;

    public bool HasCustomAvatar => CustomAvatarPng is { Length: > 0 };

    /// <summary>Create mode: a fresh candidate identity seeds the preview identicon.</summary>
    public void InitializeForCreate(int? preferredPort = null)
    {
        _isEdit = false;
        _candidateId = PublicIdentityId.New();
        Title = "Create Persona";
        PrimaryText = "Create Persona";
        CanRerollAvatar = true;
        HasConnectedRelays = false;
        _connectedRelays.Clear();
        Avatar = AvatarPresentation.FromIdenticon(_identicons.Generate(_candidateId.Value));
        PreferredPort = preferredPort ?? PersonaDirectoryService.DefaultPreferredPort;
    }

    /// <summary>Edit mode: the existing identity pins the identicon; name, bio, avatar, port, and relay links are editable.</summary>
    public void InitializeForEdit(
        string displayName,
        int preferredPort,
        PublicIdentityId identityId,
        string? statusBio = null,
        byte[]? avatarPng = null)
    {
        _isEdit = true;
        _candidateId = identityId;
        Title = "Edit Profile";
        PrimaryText = "Save Changes";
        CanRerollAvatar = false;
        Avatar = AvatarPresentation.FromIdenticon(_identicons.Generate(identityId));
        DisplayName = displayName;
        PreferredPort = preferredPort;
        StatusBio = statusBio;
        CustomAvatarPng = avatarPng;

        _ = LoadRelaysAsync(identityId);
    }

    /// <summary>Asynchronously loads connected relays via the CQRS query port.</summary>
    public async Task LoadRelaysAsync(PublicIdentityId identityId, CancellationToken ct = default)
    {
        try
        {
            var links = await _relayQuery.GetRelayLinksForPersonaAsync(identityId, ct).ConfigureAwait(true);
            _connectedRelays.Clear();
            foreach (var link in links)
            {
                _connectedRelays.Add(new PersonaRelayItemViewModel(link));
            }
            HasConnectedRelays = _connectedRelays.Count > 0;
        }
        catch
        {
            // Query failure is non-fatal for editing basic profile properties
        }
    }

    /// <summary>Avatar picker: samples a new candidate identity and re-renders the preview.</summary>
    [RelayCommand]
    private void RerollAvatar()
    {
        _candidateId = PublicIdentityId.New();
        Avatar = AvatarPresentation.FromIdenticon(_identicons.Generate(_candidateId.Value));
    }

    /// <summary>Picks a custom PNG avatar; the image is downscaled to max 256x256 and capped at 512 KiB.</summary>
    [RelayCommand]
    private async Task BrowseAvatarAsync(CancellationToken ct)
    {
        var paths = await _filePickerService.PickFilesAsync("Select Avatar Image", allowMultiple: false, ct).ConfigureAwait(true);
        if (paths.Count == 0)
        {
            return;
        }

        var png = await Task.Run(() => LoadDownscaledPngBytes(paths[0]), ct).ConfigureAwait(true);
        if (png is null)
        {
            await _dialogService.ShowAsync(new DialogRequest(
                "Invalid Avatar",
                "The selected file could not be loaded as an image, or exceeds 512 KiB after downscaling.",
                "OK",
                "Cancel"), ct, host: _dialogContext.WindowHandle).ConfigureAwait(true);
            return;
        }

        CustomAvatarPng = png;
    }

    /// <summary>Reverts the persona to identicon rendering (clears the custom PNG).</summary>
    [RelayCommand]
    private void ResetAvatar()
    {
        CustomAvatarPng = null;
    }

    private static byte[]? LoadDownscaledPngBytes(string path)
    {
        try
        {
            using var source = new Avalonia.Media.Imaging.Bitmap(path);
            var largest = Math.Max(source.PixelSize.Width, source.PixelSize.Height);
            var bitmap = source;
            Avalonia.Media.Imaging.Bitmap? scaled = null;
            if (largest > 256)
            {
                var ratio = 256.0 / largest;
                scaled = source.CreateScaledBitmap(
                    new Avalonia.PixelSize(
                        Math.Max(1, (int)(source.PixelSize.Width * ratio)),
                        Math.Max(1, (int)(source.PixelSize.Height * ratio))),
                    Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
                bitmap = scaled;
            }

            using (scaled)
            using (var ms = new MemoryStream())
            {
                bitmap.Save(ms);
                var bytes = ms.ToArray();
                return bytes.Length <= Percolator.Domain.Identities.ValueObjects.AvatarPng.MaxBytes
                    ? bytes
                    : null;
            }
        }
        catch
        {
            return null;
        }
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync(CancellationToken ct)
    {
        if (_isEdit)
        {
            // HAZ-CROSS-RELAY-IDENTITY-CORRELATION: enabling a relay while this persona
            // is already linked elsewhere requires explicit consent.
            var enabling = _connectedRelays.Where(r => r.HasChanged && r.IsEnabled).ToList();
            if (enabling.Count > 0)
            {
                var entries = await _relayDirectory.ListAsync(ct).ConfigureAwait(true);
                var needsConfirm = enabling.Any(item =>
                    entries.Any(e => e.LinkedOwnerIdentityIds.Contains(_candidateId)
                                     && e.RelayIdentityId != item.RelayId));
                if (needsConfirm)
                {
                    var confirm = await _dialogService.ShowAsync(new DialogRequest(
                        "Cross-Relay Identity Correlation",
                        "This persona is already linked to another Relay. Linking the same persona across multiple Relays lets peers or operators across those Relays correlate your PublicIdentityId. Link anyway?",
                        "Link Anyway",
                        "Cancel"), ct, host: _dialogContext.WindowHandle).ConfigureAwait(true);
                    if (confirm != DialogResult.Primary)
                    {
                        return;
                    }
                }
            }

            foreach (var item in _connectedRelays.Where(r => r.HasChanged))
            {
                var newStatus = item.IsEnabled ? RelayBindingStatus.Active : RelayBindingStatus.Inactive;
                await _relayDirectory.SetMailboxBindingStatusAsync(item.RelayId, _candidateId, Percolator.Domain.Identities.ValueObjects.DeviceId.Primary, newStatus, ct).ConfigureAwait(true);
            }
        }

        var result = new PersonaEditorResult(
            _isEdit ? null : _candidateId,
            DisplayName.Trim(),
            PreferredPort,
            string.IsNullOrWhiteSpace(StatusBio) ? null : StatusBio.Trim(),
            CustomAvatarPng);
        _dialogContext.Close(result);
    }

    [RelayCommand]
    private void Cancel()
    {
        _dialogContext.Cancel();
    }

    private bool CanSave() => !HasErrors && PortErrorMessage is null;
}
