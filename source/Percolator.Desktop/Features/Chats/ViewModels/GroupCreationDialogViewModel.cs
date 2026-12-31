// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.ViewModels;

using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Common.Threading;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.ViewModels;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;

/// <summary>
/// ViewModel governing the modal Group Creation Dialog ([DESK-07], [VM-001]).
/// Restricts membership to peers sharing a common relay.
/// </summary>
public sealed partial class GroupCreationDialogViewModel : ViewModelBase
{
    private readonly IDialogContext<GroupCreationDialogParameter, GroupCreationDialogResult> _dialogContext;
    private readonly IPeerContactQueryService _contactQueryService;
    private readonly IPersonaRelayQueryService _relayQueryService;
    private readonly IConversationListQueryService _conversationQueryService;
    private readonly IConversationStateService _conversationStateService;
    private readonly IGroupLifecycleService _groupLifecycleService;
    private readonly IFilePickerService _filePickerService;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<GroupCreationDialogViewModel> _logger;

    private readonly PublicIdentityId _activePersonaId;
    private IReadOnlyList<PeerContactSummaryReadModel> _activeContacts = Array.Empty<PeerContactSummaryReadModel>();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateGroupCommand))]
    private string _groupName = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateGroupCommand))]
    private PersonaRelayLinkReadModel? _selectedRelay;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string _groupDescription = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGroupAvatar))]
    private byte[]? _groupAvatarPng;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGroupAvatar))]
    private string? _groupAvatarFileName;

    /// <summary>True once an avatar PNG has been staged for upload.</summary>
    public bool HasGroupAvatar => GroupAvatarPng is { Length: > 0 };

    public ObservableCollection<PersonaRelayLinkReadModel> AvailableRelays { get; } = new();
    public ObservableCollection<ContactSelectionItemModel> Contacts { get; } = new();

    public bool CanCreate => !string.IsNullOrWhiteSpace(GroupName) &&
                             SelectedRelay != null &&
                             Contacts.Any(c => c.IsSelected);

    public GroupCreationDialogViewModel(
        IDialogContext<GroupCreationDialogParameter, GroupCreationDialogResult> dialogContext,
        IPeerContactQueryService contactQueryService,
        IPersonaRelayQueryService relayQueryService,
        IConversationListQueryService conversationQueryService,
        IConversationStateService conversationStateService,
        IGroupLifecycleService groupLifecycleService,
        IFilePickerService filePickerService,
        TimeProvider timeProvider,
        ILogger<GroupCreationDialogViewModel> logger)
    {
        _dialogContext = dialogContext ?? throw new ArgumentNullException(nameof(dialogContext));
        _contactQueryService = contactQueryService ?? throw new ArgumentNullException(nameof(contactQueryService));
        _relayQueryService = relayQueryService ?? throw new ArgumentNullException(nameof(relayQueryService));
        _conversationQueryService = conversationQueryService ?? throw new ArgumentNullException(nameof(conversationQueryService));
        _conversationStateService = conversationStateService ?? throw new ArgumentNullException(nameof(conversationStateService));
        _groupLifecycleService = groupLifecycleService ?? throw new ArgumentNullException(nameof(groupLifecycleService));
        _filePickerService = filePickerService ?? throw new ArgumentNullException(nameof(filePickerService));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _activePersonaId = dialogContext.Data.ActivePersonaId;
        _ = LoadAsync(dialogContext.Data);
    }

    public async Task LoadAsync(GroupCreationDialogParameter parameter, CancellationToken ct = default)
    {
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            var relays = await _relayQueryService.GetRelayLinksForPersonaAsync(_activePersonaId, ct).ConfigureAwait(true);
            AvailableRelays.Clear();
            foreach (var r in relays)
            {
                AvailableRelays.Add(r);
            }

            if (parameter.SelectedRelayIdentityId.HasValue)
            {
                SelectedRelay = AvailableRelays.FirstOrDefault(r => r.RelayIdentityId == parameter.SelectedRelayIdentityId.Value);
            }

            if (SelectedRelay == null && AvailableRelays.Count > 0)
            {
                SelectedRelay = AvailableRelays[0];
            }

            var contacts = await _contactQueryService.GetContactSummariesAsync(_activePersonaId, ct).ConfigureAwait(true);
            _activeContacts = contacts.Where(c => c.State == ContactState.Active).ToList();

            var timestampMs = (ulong)_timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
            var conversations = await _conversationQueryService
                .GetConversationsAsync(_activePersonaId, timestampMs, ct)
                .ConfigureAwait(true);
            _directConversations = conversations
                .Where(c => c.Kind == ConversationChannelKind.Direct && !c.IsPendingAcceptance && c.RemotePeerId.HasValue)
                .ToList();

            RefreshContactsForSelectedRelay();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load relays or contacts for group creation dialog");
            ErrorMessage = "Failed to load relays or contacts.";
        }
        finally
        {
            IsLoading = false;
        }
    }

    partial void OnSelectedRelayChanged(PersonaRelayLinkReadModel? value)
    {
        RefreshContactsForSelectedRelay();
    }

    private IReadOnlyList<ConversationSummaryReadModel> _directConversations = Array.Empty<ConversationSummaryReadModel>();

    private void RefreshContactsForSelectedRelay()
    {
        var relayId = SelectedRelay?.RelayIdentityId;
        var peerIdsOnRelay = _directConversations
            .Where(c => relayId == null || c.RelayIdentityId == relayId)
            .Select(c => c.RemotePeerId!.Value)
            .ToHashSet();

        // Reuse the sidebar's already-enriched read models: DisplayName resolves
        // nickname → profile → truncated id, and AvatarBytes carries the peer PNG —
        // no per-contact profile/avatar queries needed here.
        var enrichedByPeer = _conversationStateService.Conversations
            .Where(c => c.Kind == ConversationChannelKind.Direct)
            .GroupBy(c => c.PeerOrGroupId)
            // A peer can appear twice (per-relay rows or pending-outbound + active);
            // prefer the row carrying an avatar, then any row.
            .ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.AvatarBytes != null).First());

        foreach (var existing in Contacts)
        {
            existing.PropertyChanged -= OnContactItemPropertyChanged;
        }
        Contacts.Clear();
        foreach (var c in _activeContacts.Where(c => peerIdsOnRelay.Contains(c.IdentityId)))
        {
            enrichedByPeer.TryGetValue(c.IdentityId, out var enriched);
            var item = new ContactSelectionItemModel(
                c.IdentityId,
                enriched?.DisplayName ?? c.DisplayName,
                enriched?.AvatarBytes);
            item.PropertyChanged += OnContactItemPropertyChanged;
            Contacts.Add(item);
        }
        CreateGroupCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private async Task BrowseAvatarAsync(CancellationToken ct)
    {
        var paths = await _filePickerService
            .PickFilesAsync("Select Group Avatar", allowMultiple: false, ct)
            .ConfigureAwait(true);
        if (paths.Count == 0)
        {
            return;
        }

        var png = await Task.Run(() => LoadDownscaledPngBytes(paths[0]), ct).ConfigureAwait(true);
        if (png is null)
        {
            ErrorMessage = "The selected file could not be loaded as an image, or exceeds 512 KiB after downscaling.";
            return;
        }

        ErrorMessage = null;
        GroupAvatarPng = png;
        GroupAvatarFileName = Path.GetFileName(paths[0]);
    }

    [RelayCommand]
    private void ClearAvatar()
    {
        GroupAvatarPng = null;
        GroupAvatarFileName = null;
    }

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateGroupAsync(CancellationToken ct)
    {
        ErrorMessage = null;
        if (!CanCreate || SelectedRelay == null) return;

        var selectedMemberIds = Contacts.Where(c => c.IsSelected).Select(c => c.IdentityId).ToList();
        var groupName = GroupName.Trim();
        var description = string.IsNullOrWhiteSpace(GroupDescription) ? null : GroupDescription.Trim();
        var relay = SelectedRelay;
        var avatarPng = GroupAvatarPng;

        IsLoading = true;
        try
        {
            using var avatarStream = avatarPng is null ? null : new MemoryStream(avatarPng);
            var avatar = avatarStream is null ? null : new GroupAvatarUpload(avatarStream, "image/png");
            var result = await OffUiThread.RunAsync(
                    t => _groupLifecycleService.CreateGroupAsync(
                        new CreateGroupCommand(
                            _activePersonaId, groupName, relay.Endpoint, selectedMemberIds,
                            description, avatar), t).AsTask(),
                    ct)
                .ConfigureAwait(true);

            if (!result.IsSuccess)
            {
                _logger.LogWarning("Group creation failed: {Error}", result.Error.Description);
                ErrorMessage = $"Failed to create group: {result.Error.Description}";
                return;
            }

            var channelId = result.Value;
            _conversationStateService.RegisterRelayedConversation(
                channelId,
                groupName,
                relay.RelayIdentityId,
                isGroup: true);

            _dialogContext.Close(GroupCreationDialogResult.Success(
                channelId,
                groupName,
                relay.Endpoint,
                selectedMemberIds));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to complete group creation in dialog");
            ErrorMessage = "Failed to create group.";
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        _dialogContext.Close(GroupCreationDialogResult.Cancelled());
    }

    private void OnContactItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ContactSelectionItemModel.IsSelected))
        {
            CreateGroupCommand.NotifyCanExecuteChanged();
        }
    }

    protected override void DisposeCore()
    {
        foreach (var item in Contacts)
        {
            item.PropertyChanged -= OnContactItemPropertyChanged;
        }
        Contacts.Clear();
        base.DisposeCore();
    }

    // Mirrors PersonaProfileDrawerViewModel.LoadDownscaledPngBytes — ≤256px PNG, ≤512 KiB.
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
}
