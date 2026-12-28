// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Transports.Models;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using ObservableCollections;

/// <summary>
/// Base type for Left-Rail slots: a concrete <see cref="RelayChannelModel"/> relay tile or a
/// collapsible <see cref="RelayFolderModel"/> grouping member relays ([DESK-13]).
/// </summary>
public abstract class RelayRailItemModel : ObservableObject
{
}

/// <summary>
/// Collapsible Left-Rail folder grouping member relays, with an aggregate unread badge and
/// inline rename state (Enter commits via the ViewModel, Escape cancels) ([DESK-13]).
/// </summary>
public sealed partial class RelayFolderModel : RelayRailItemModel
{
    private readonly HashSet<RelayChannelModel> _subscribedMembers = new();

    /// <summary>Stable folder identity used by the persisted layout DTO.</summary>
    public RelayFolderId FolderId { get; }

    /// <summary>Member relays in display order. Mutated only by <c>RelayStateService</c>.</summary>
    public ObservableList<RelayChannelModel> Relays { get; }

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private bool _isExpanded;

    /// <summary>Switches the folder header between a <c>TextBlock</c> and an edit <c>TextBox</c>.</summary>
    [ObservableProperty]
    private bool _isRenaming;

    /// <summary>Rename edit buffer — seeded on rename begin so Escape can discard edits.</summary>
    [ObservableProperty]
    private string _editName;

    /// <summary>Aggregate unread count across all member relays.</summary>
    public int UnreadCount => Relays.Sum(r => r.UnreadCount);

    /// <summary>True when any member relay has unread messages.</summary>
    public bool HasUnread => UnreadCount > 0;

    public RelayFolderModel(RelayFolderId folderId, string name, bool isExpanded)
    {
        FolderId = folderId;
        _name = name;
        _isExpanded = isExpanded;
        _editName = name;
        Relays = new ObservableList<RelayChannelModel>();
        Relays.CollectionChanged += OnMembersChanged;
    }

    private void OnMembersChanged(in NotifyCollectionChangedEventArgs<RelayChannelModel> _)
    {
        // Rewire member subscriptions from scratch — spans in the event args cannot be
        // captured, and a full rebind stays correct under add/remove/move/reset alike.
        foreach (var member in _subscribedMembers)
        {
            member.PropertyChanged -= OnMemberPropertyChanged;
        }
        _subscribedMembers.Clear();
        foreach (var member in Relays)
        {
            member.PropertyChanged += OnMemberPropertyChanged;
            _subscribedMembers.Add(member);
        }
        RaiseAggregateUnreadChanged();
    }

    private void OnMemberPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(RelayChannelModel.UnreadCount))
        {
            RaiseAggregateUnreadChanged();
        }
    }

    private void RaiseAggregateUnreadChanged()
    {
        OnPropertyChanged(nameof(UnreadCount));
        OnPropertyChanged(nameof(HasUnread));
    }
}
