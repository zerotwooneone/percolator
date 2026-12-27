// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Shell.ViewModels;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Percolator.Desktop.Common.Collections;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.ViewModels;

/// <summary>
/// Ctrl+K / Ctrl+P global quick-switcher dialog ([DESK-14]): fuzzy-filters the active persona's
/// conversations, linked relays, and shell quick commands; Enter commits the highlighted item,
/// Escape cancels.
/// </summary>
public sealed partial class QuickSwitcherViewModel : ViewModelBase
{
    public const string AddConnectionCommandId = "add-connection";
    public const string ShareInviteCommandId = "share-invite";
    public const string LockSessionCommandId = "lock-session";

    private readonly IDialogContext<R3.Unit, QuickSwitcherItemModel?> _dialogContext;
    private readonly IReadOnlyList<QuickSwitcherItemModel> _allItems;

    [ObservableProperty]
    private string _query = string.Empty;

    [ObservableProperty]
    private int _selectedIndex;

    public ObservableCollection<QuickSwitcherItemModel> FilteredItems { get; } = new();

    public QuickSwitcherItemModel? SelectedItem =>
        SelectedIndex >= 0 && SelectedIndex < FilteredItems.Count
            ? FilteredItems[SelectedIndex]
            : null;

    public QuickSwitcherViewModel(
        IDialogContext<R3.Unit, QuickSwitcherItemModel?> dialogContext,
        IConversationStateService conversationStateService,
        IRelayStateService relayStateService)
    {
        _dialogContext = dialogContext ?? throw new ArgumentNullException(nameof(dialogContext));
        ArgumentNullException.ThrowIfNull(conversationStateService);
        ArgumentNullException.ThrowIfNull(relayStateService);

        var relayNames = new Dictionary<Domain.Identities.PublicIdentityId, string>();
        foreach (var relay in relayStateService.Relays)
        {
            relayNames[relay.RelayIdentityId] = relay.DisplayName;
        }

        var items = new List<QuickSwitcherItemModel>();
        foreach (var conversation in conversationStateService.Conversations)
        {
            if (conversation.ConversationId is null)
            {
                continue;
            }

            var relayName = conversation.RelayId is { } relayId && relayNames.TryGetValue(relayId, out var name)
                ? name
                : "Direct";
            if (conversation.Kind == ConversationChannelKind.Group)
            {
                items.Add(new QuickSwitcherItemModel(
                    QuickSwitcherItemKind.GroupChat,
                    conversation.DisplayName,
                    $"Group • {relayName}",
                    conversation.RelayId,
                    conversation.ConversationId));
            }
            else
            {
                items.Add(new QuickSwitcherItemModel(
                    QuickSwitcherItemKind.DirectChat,
                    conversation.DisplayName,
                    relayName,
                    conversation.RelayId,
                    conversation.ConversationId));
            }
        }

        foreach (var relay in relayStateService.Relays)
        {
            items.Add(new QuickSwitcherItemModel(
                QuickSwitcherItemKind.Relay,
                relay.DisplayName,
                "Relay Post Office",
                relay.RelayIdentityId));
        }

        items.Add(new QuickSwitcherItemModel(
            QuickSwitcherItemKind.Command, "Add Connection", "Command", CommandId: AddConnectionCommandId));
        items.Add(new QuickSwitcherItemModel(
            QuickSwitcherItemKind.Command, "Share My Invitation", "Command", CommandId: ShareInviteCommandId));
        items.Add(new QuickSwitcherItemModel(
            QuickSwitcherItemKind.Command, "Lock Session (Stealth)", "Command", CommandId: LockSessionCommandId));

        _allItems = items;
        Refilter();
    }

    partial void OnQueryChanged(string value)
    {
        Refilter();
    }

    private void Refilter()
    {
        IReadOnlyList<QuickSwitcherItemModel> desired;
        if (string.IsNullOrWhiteSpace(Query))
        {
            desired = _allItems;
        }
        else
        {
            desired = _allItems
                .Select(item => (Item: item, Score: FuzzyScore(Query, item.Title)))
                .Where(s => s.Score.HasValue)
                .OrderByDescending(s => s.Score!.Value)
                .ThenBy(s => s.Item.Title, StringComparer.OrdinalIgnoreCase)
                .Select(s => s.Item)
                .ToList();
        }

        ObservableListDiff.SyncInPlace(
            FilteredItems,
            desired,
            item => (item.Kind, item.RelayIdentityId, item.ChannelId, item.CommandId));

        SelectedIndex = FilteredItems.Count > 0 ? 0 : -1;
        OnPropertyChanged(nameof(SelectedItem));
    }

    partial void OnSelectedIndexChanged(int value)
    {
        OnPropertyChanged(nameof(SelectedItem));
    }

    /// <summary>
    /// Ordered case-insensitive subsequence match: +1 per matched char, +20 for a match at
    /// position 0 (exact prefix), +10 when the matched char starts a word, +5 for each char
    /// consecutive with the previous match. Null when <paramref name="query"/> is not an
    /// ordered subsequence of <paramref name="target"/>.
    /// </summary>
    internal static int? FuzzyScore(string query, string target)
    {
        if (string.IsNullOrEmpty(query))
        {
            return 0;
        }

        if (string.IsNullOrEmpty(target))
        {
            return null;
        }

        var score = 0;
        var targetIndex = 0;
        var lastMatchIndex = -2;
        foreach (var rawQueryChar in query)
        {
            var queryChar = char.ToLowerInvariant(rawQueryChar);
            var found = -1;
            for (var i = targetIndex; i < target.Length; i++)
            {
                if (char.ToLowerInvariant(target[i]) == queryChar)
                {
                    found = i;
                    break;
                }
            }

            if (found < 0)
            {
                return null;
            }

            score += 1;
            if (found == 0)
            {
                score += 20;
            }

            if (IsWordBoundary(target, found))
            {
                score += 10;
            }

            if (found == lastMatchIndex + 1)
            {
                score += 5;
            }

            lastMatchIndex = found;
            targetIndex = found + 1;
        }

        return score;
    }

    private static bool IsWordBoundary(string target, int index) =>
        index == 0 || !char.IsLetterOrDigit(target[index - 1]);

    [RelayCommand]
    private void MoveSelectionUp()
    {
        if (FilteredItems.Count > 0 && SelectedIndex > 0)
        {
            SelectedIndex--;
        }
    }

    [RelayCommand]
    private void MoveSelectionDown()
    {
        if (SelectedIndex < FilteredItems.Count - 1)
        {
            SelectedIndex++;
        }
    }

    [RelayCommand]
    private void CommitSelection()
    {
        if (SelectedItem is { } item)
        {
            _dialogContext.Close(item);
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        _dialogContext.Cancel();
    }
}
