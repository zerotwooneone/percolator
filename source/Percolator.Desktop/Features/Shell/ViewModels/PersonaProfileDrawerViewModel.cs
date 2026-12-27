// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using System.ComponentModel.DataAnnotations;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Validation;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Startup.Models;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.ViewModels;
using Percolator.Desktop.ViewModels;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Desktop.Features.Shell.ViewModels;

/// <summary>
/// In-shell persona profile drawer: edits the active persona's published display name,
/// status bio, and custom PNG avatar through <see cref="IPersonaDirectory.UpdateProfileAsync"/>,
/// and exposes the Share My Invitation flow ([DESK-09]).
/// </summary>
public sealed partial class PersonaProfileDrawerViewModel : ViewModelBase
{
    private readonly ICurrentPersonaService _currentPersonaService;
    private readonly IPersonaDirectory _personaDirectory;
    private readonly IFilePickerService _filePickerService;
    private readonly IDialogService _dialogService;
    private readonly IWindowManager _windowManager;
    private readonly ILocalIdentityKeyStore _identityKeyStore;
    private readonly IRelayDirectory _relayDirectory;
    private readonly ILogger<PersonaProfileDrawerViewModel> _logger;

    public PersonaProfileDrawerViewModel(
        ICurrentPersonaService currentPersonaService,
        IPersonaDirectory personaDirectory,
        IFilePickerService filePickerService,
        IDialogService dialogService,
        IWindowManager windowManager,
        ILocalIdentityKeyStore identityKeyStore,
        IRelayDirectory relayDirectory,
        IIdenticonGenerator identicons,
        ILogger<PersonaProfileDrawerViewModel> logger)
    {
        _currentPersonaService = currentPersonaService ?? throw new ArgumentNullException(nameof(currentPersonaService));
        _personaDirectory = personaDirectory ?? throw new ArgumentNullException(nameof(personaDirectory));
        _filePickerService = filePickerService ?? throw new ArgumentNullException(nameof(filePickerService));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
        _identityKeyStore = identityKeyStore ?? throw new ArgumentNullException(nameof(identityKeyStore));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        ArgumentNullException.ThrowIfNull(identicons);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        var persona = _currentPersonaService.CurrentPersona;
        if (persona is not null)
        {
            _displayName = persona.DisplayName;
            _statusBio = persona.StatusBio;
            _customAvatarPng = persona.AvatarBytes;
            IdenticonAvatar = AvatarPresentation.FromIdenticon(identicons.Generate(persona.IdentityId));
        }
        else
        {
            _displayName = string.Empty;
            IdenticonAvatar = null;
        }
    }

    public AvatarPresentation? IdenticonAvatar { get; }

    [ObservableProperty]
    [NotWhitespace(ErrorMessage = "Display name is required.")]
    [MaxLength(32, ErrorMessage = "Display name must be 32 characters or fewer.")]
    [NotifyDataErrorInfo]
    [NotifyCanExecuteChangedFor(nameof(SaveProfileCommand))]
    private string _displayName;

    [ObservableProperty]
    [MaxLength(Percolator.Domain.Identities.Model.IdentityProfile.MaxStatusBioLength,
        ErrorMessage = "Status bio must be 512 characters or fewer.")]
    [NotifyDataErrorInfo]
    [NotifyCanExecuteChangedFor(nameof(SaveProfileCommand))]
    private string? _statusBio;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomAvatar))]
    [NotifyCanExecuteChangedFor(nameof(SaveProfileCommand))]
    private byte[]? _customAvatarPng;

    public bool HasCustomAvatar => CustomAvatarPng is { Length: > 0 };

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveProfileCommand))]
    private bool _isSaving;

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
                "Cancel"), ct).ConfigureAwait(true);
            return;
        }

        CustomAvatarPng = png;
    }

    [RelayCommand]
    private void ResetAvatar()
    {
        CustomAvatarPng = null;
    }

    [RelayCommand(CanExecute = nameof(CanSaveProfile))]
    private async Task SaveProfileAsync(CancellationToken ct)
    {
        var persona = _currentPersonaService.CurrentPersona;
        if (persona is null || !persona.IdentityId.IsValid)
        {
            return;
        }

        IsSaving = true;
        try
        {
            await _personaDirectory.UpdateProfileAsync(
                persona.IdentityId,
                DisplayName.Trim(),
                string.IsNullOrWhiteSpace(StatusBio) ? null : StatusBio.Trim(),
                CustomAvatarPng,
                ct).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save persona profile for {IdentityId}", persona.IdentityId);
            await _dialogService.ShowAsync(new DialogRequest(
                "Save Failed",
                $"The profile could not be saved: {ex.Message}",
                "OK",
                "Cancel"), ct).ConfigureAwait(true);
        }
        finally
        {
            IsSaving = false;
        }
    }

    private bool CanSaveProfile() => !IsSaving && !HasErrors;

    /// <summary>Launches the Share My Invitation dialog for the active persona.</summary>
    [RelayCommand]
    private async Task ShareMyInvitationAsync()
    {
        var persona = _currentPersonaService.CurrentPersona;
        if (persona is null || !persona.IdentityId.IsValid)
        {
            return;
        }

        try
        {
            var identityKey = await _identityKeyStore
                .GetIdentityPublicKeyAsync(persona.IdentityId)
                .ConfigureAwait(true);

            var allRelays = await _relayDirectory.ListAsync().ConfigureAwait(true);
            var linkedEntries = allRelays
                .Where(r => r.LinkedOwnerIdentityIds.Contains(persona.IdentityId))
                .ToList();
            IReadOnlyList<RelayEndpoint> linkedRelays = linkedEntries
                .Select(r => r.Endpoint)
                .Distinct()
                .ToList();
            var relaySigningKeys = new Dictionary<RelayEndpoint, IdentityKey>();
            foreach (var entry in linkedEntries)
            {
                if (entry.RelaySigningPublicKey is not null)
                {
                    relaySigningKeys.TryAdd(entry.Endpoint, entry.RelaySigningPublicKey);
                }
            }

            var dialogParams = new ShareInvitationDialogParams(
                IdentityId: persona.IdentityId,
                IdentityKey: identityKey,
                RelayEndpoint: linkedRelays.FirstOrDefault(),
                AvailableRelays: linkedRelays,
                RelaySigningKeys: relaySigningKeys);

            await _windowManager.ShowDialogAsync<ShareInvitationDialogViewModel, ShareInvitationDialogParams>(dialogParams);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open Share Invitation dialog from profile drawer");
        }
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
                return bytes.Length <= Percolator.Domain.Identities.Model.IdentityProfile.MaxAvatarPngBytes
                    ? bytes
                    : null;
            }
        }
        catch
        {
            return null;
        }
    }
}
