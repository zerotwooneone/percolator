// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using Percolator.Domain.Channels.ValueObjects;

namespace Percolator.Simulator.Features.PersonaInspector;

using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Platform;
using Percolator.Simulator.Features.Shell;
using R3;

public sealed record TtlOption(string Label, TimeSpan? Duration);

/// <summary>
/// Display projection of a group member's membership state for the inspector.
/// Domain types stay on the read model; this is a view-only string projection.
/// </summary>
public sealed record GroupMemberDisplayReadModel(
    string MemberLabel,
    string RoleLabel,
    string StateLabel);

public sealed partial class PersonaConversationsTabViewModel : ViewModelBase
{
    private readonly IPersonaNodeFacade _facade;
    private readonly ISimulatorFilePickerService _filePicker;

    public ObservableCollection<ConversationSummaryReadModel> Conversations { get; } = new();

    [ObservableProperty]
    private ConversationSummaryReadModel? _selectedConversation;

    public ObservableCollection<ChatMessageReadModel> Messages { get; } = new();

    public ObservableCollection<GroupMemberDisplayReadModel> GroupMembers { get; } = new();

    [ObservableProperty]
    private bool _hasGroupMembers;

    [ObservableProperty]
    private string _composeText = string.Empty;

    public ObservableCollection<TtlOption> TtlOptions { get; } = new();

    [ObservableProperty]
    private TtlOption? _selectedTtl;

    [ObservableProperty]
    private bool _hasSelectedConversation;

    [ObservableProperty]
    private bool _isDirectConversationSelected;

    public ObservableCollection<ConversationSummaryReadModel> IntroduceCandidates { get; } = new();

    [ObservableProperty]
    private ConversationSummaryReadModel? _selectedIntroCandidate;

    [ObservableProperty]
    private string? _introNoteText;

    [ObservableProperty]
    private bool _isIntroduceFlyoutOpen;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    public PersonaConversationsTabViewModel(
        IPersonaNodeFacade facade,
        ISimulatorFilePickerService filePicker)
    {
        _facade = facade ?? throw new ArgumentNullException(nameof(facade));
        _filePicker = filePicker ?? throw new ArgumentNullException(nameof(filePicker));

        TtlOptions.Add(new TtlOption("No Expiry (Permanent)", null));
        TtlOptions.Add(new TtlOption("30 Seconds", TimeSpan.FromSeconds(30)));
        TtlOptions.Add(new TtlOption("5 Minutes", TimeSpan.FromMinutes(5)));
        TtlOptions.Add(new TtlOption("1 Hour", TimeSpan.FromHours(1)));
        TtlOptions.Add(new TtlOption("24 Hours", TimeSpan.FromHours(24)));
        SelectedTtl = TtlOptions[0];

        _facade.Events
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(evt =>
            {
                if (evt is PersonaChannelUpdatedEvent)
                {
                    _ = RefreshConversationsAsync();
                }
                else if (evt is PersonaMessageReceivedEvent msg)
                {
                    _ = RefreshConversationsAsync();
                    if (SelectedConversation?.ChannelId == msg.ChannelId)
                    {
                        _ = LoadTranscriptAsync();
                    }
                }
                else if (evt is PersonaIntroductionConsentRequestedEvent or PersonaIntroductionConsentResolvedEvent)
                {
                    _ = RefreshConversationsAsync();
                }
            })
            .AddTo(ref Bag);

        _ = RefreshConversationsAsync();
    }

    [RelayCommand]
    public async Task RefreshConversationsAsync()
    {
        try
        {
            // Capture the wanted id before Clear(): the view's TwoWay SelectedItem
            // binding writes null back into SelectedConversation during the clear,
            // which would otherwise re-trigger the select-first fallback.
            var wantedId = SelectedConversation?.ChannelId;
            var list = await _facade.GetConversationsAsync();
            Conversations.Clear();
            foreach (var c in list)
            {
                Conversations.Add(c);
            }

            SelectedConversation = Conversations.FirstOrDefault(c => c.ChannelId == wantedId)
                ?? (wantedId == null ? Conversations.FirstOrDefault() : null);
            HasSelectedConversation = SelectedConversation != null;
            UpdateIntroduceCandidates();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to load conversations: {ex.Message}";
        }
    }

    partial void OnSelectedConversationChanged(ConversationSummaryReadModel? value)
    {
        HasSelectedConversation = value != null;
        IsDirectConversationSelected = value is { IsGroup: false };
        UpdateIntroduceCandidates();
        _ = LoadTranscriptAsync();
        _ = LoadGroupMembersAsync();
    }

    private void UpdateIntroduceCandidates()
    {
        var selectedPeerId = SelectedConversation?.RemotePeerId;
        IntroduceCandidates.Clear();
        foreach (var c in Conversations.Where(c =>
                     !c.IsGroup && c.RemotePeerId is not null && c.RemotePeerId != selectedPeerId))
        {
            IntroduceCandidates.Add(c);
        }
    }

    [RelayCommand]
    public async Task SendIntroductionAsync(CancellationToken ct)
    {
        if (SelectedConversation is null || !IsDirectConversationSelected) return;
        if (SelectedIntroCandidate?.RemotePeerId is not { } candidatePeerId) return;

        ErrorMessage = null;
        try
        {
            var note = string.IsNullOrWhiteSpace(IntroNoteText) ? null : IntroNoteText.Trim();
            var result = await _facade.IntroducePeerAsync(
                SelectedConversation.ChannelId, candidatePeerId, note, ct);
            if (result.IsFailure)
            {
                ErrorMessage = $"Introduction failed: {result.Error.Description}";
            }
            else
            {
                IsIntroduceFlyoutOpen = false;
                IntroNoteText = null;
                SelectedIntroCandidate = null;
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Introduction error: {ex.Message}";
        }
    }

    public async Task LoadGroupMembersAsync()
    {
        if (SelectedConversation == null || !SelectedConversation.IsGroup)
        {
            GroupMembers.Clear();
            HasGroupMembers = false;
            return;
        }

        try
        {
            var members = await _facade.GetGroupMembersAsync(SelectedConversation.ChannelId);
            GroupMembers.Clear();
            foreach (var member in members)
            {
                GroupMembers.Add(new GroupMemberDisplayReadModel(
                    "#" + member.MemberId.ToString()[..8],
                    member.Role.ToString(),
                    member.State switch
                    {
                        MembershipState.Active => "Active",
                        MembershipState.Invited => "Invited",
                        MembershipState.Declined => "Declined",
                        MembershipState.Expired => "Expired",
                        _ => "Unknown"
                    }));
            }
            HasGroupMembers = GroupMembers.Count > 0;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to load group members: {ex.Message}";
        }
    }

    public async Task LoadTranscriptAsync()
    {
        if (SelectedConversation == null)
        {
            Messages.Clear();
            return;
        }

        try
        {
            var transcript = await _facade.GetTranscriptAsync(SelectedConversation.ChannelId);
            Messages.Clear();
            foreach (var m in transcript)
            {
                Messages.Add(m);
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to load transcript: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task SendMessageAsync(CancellationToken ct)
    {
        if (SelectedConversation == null || string.IsNullOrWhiteSpace(ComposeText)) return;

        var textToSend = ComposeText.Trim();
        ComposeText = string.Empty;
        ErrorMessage = null;

        try
        {
            var result = SelectedConversation.IsGroup
                ? await _facade.SendGroupMessageAsync(SelectedConversation.ChannelId, textToSend, ct)
                : await _facade.SendDirectMessageAsync(SelectedConversation.ChannelId, textToSend, SelectedTtl?.Duration, ct);

            if (result.IsFailure)
            {
                ErrorMessage = $"Failed to send message: {result.Error.Description}";
            }
            else
            {
                await LoadTranscriptAsync();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Send error: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task AttachFileAsync(CancellationToken ct)
    {
        if (SelectedConversation == null) return;

        ErrorMessage = null;
        try
        {
            var filePath = await _filePicker.PickOpenFileAsync("Select File Attachment to Encrypt and Transfer");
            if (string.IsNullOrWhiteSpace(filePath)) return;

            var result = await _facade.SendAttachmentAsync(SelectedConversation.ChannelId, filePath, ct);
            if (result.IsFailure)
            {
                ErrorMessage = $"Failed to send attachment: {result.Error.Description}";
            }
            else
            {
                await LoadTranscriptAsync();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Attachment error: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task AddReactionAsync(string emoji)
    {
        if (SelectedConversation == null || Messages.Count == 0) return;
        var lastMessage = Messages[^1];
        try
        {
            await _facade.AddReactionAsync(SelectedConversation.ChannelId, lastMessage.MessageId, emoji);
            await LoadTranscriptAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Reaction error: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task DeleteMessageAsync(Guid messageId)
    {
        if (SelectedConversation == null) return;
        try
        {
            await _facade.DeleteMessageAsync(SelectedConversation.ChannelId, messageId);
            await LoadTranscriptAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Delete error: {ex.Message}";
        }
    }
}
