// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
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

public sealed partial class PersonaConversationsTabViewModel : ViewModelBase
{
    private readonly IPersonaNodeFacade _facade;
    private readonly ISimulatorFilePickerService _filePicker;

    public ObservableCollection<ConversationSummaryReadModel> Conversations { get; } = new();

    public ObservableCollection<PendingGroupInviteReadModel> PendingGroupInvites { get; } = new();

    [ObservableProperty]
    private bool _hasPendingGroupInvites;

    [ObservableProperty]
    private ConversationSummaryReadModel? _selectedConversation;

    public ObservableCollection<ChatMessageReadModel> Messages { get; } = new();

    [ObservableProperty]
    private string _composeText = string.Empty;

    public ObservableCollection<TtlOption> TtlOptions { get; } = new();

    [ObservableProperty]
    private TtlOption? _selectedTtl;

    [ObservableProperty]
    private bool _hasSelectedConversation;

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
            .Subscribe(evt =>
            {
                if (evt is PersonaChannelUpdatedEvent || evt is PersonaGroupInvitationReceivedEvent)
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
            })
            .AddTo(ref Bag);

        _ = RefreshConversationsAsync();
    }

    [RelayCommand]
    public async Task RefreshConversationsAsync()
    {
        try
        {
            var pendingInvites = await _facade.GetPendingGroupInvitesAsync();
            PendingGroupInvites.Clear();
            foreach (var inv in pendingInvites)
            {
                PendingGroupInvites.Add(inv);
            }
            HasPendingGroupInvites = PendingGroupInvites.Count > 0;

            var list = await _facade.GetConversationsAsync();
            Conversations.Clear();
            foreach (var c in list)
            {
                Conversations.Add(c);
            }

            if (SelectedConversation == null && Conversations.Count > 0)
            {
                SelectedConversation = Conversations[0];
            }
            else if (SelectedConversation != null)
            {
                var match = Conversations.FirstOrDefault(c => c.ChannelId == SelectedConversation.ChannelId);
                SelectedConversation = match;
            }
            HasSelectedConversation = SelectedConversation != null;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to load conversations: {ex.Message}";
        }
    }

    partial void OnSelectedConversationChanged(ConversationSummaryReadModel? value)
    {
        HasSelectedConversation = value != null;
        _ = LoadTranscriptAsync();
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
    public async Task AcceptGroupInviteAsync(string invitationId)
    {
        ErrorMessage = null;
        try
        {
            var res = await _facade.AcceptGroupInviteAsync(invitationId);
            if (res.IsFailure)
            {
                ErrorMessage = $"Failed to accept group invite: {res.Error.Description}";
            }
            else
            {
                await RefreshConversationsAsync();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error accepting group invite: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task DeclineGroupInviteAsync(string invitationId)
    {
        ErrorMessage = null;
        try
        {
            var res = await _facade.DeclineGroupInviteAsync(invitationId);
            if (res.IsFailure)
            {
                ErrorMessage = $"Failed to decline group invite: {res.Error.Description}";
            }
            else
            {
                await RefreshConversationsAsync();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error declining group invite: {ex.Message}";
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
