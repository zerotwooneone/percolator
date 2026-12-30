// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/CodeBehind.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Views;

using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Domain.Channels.ValueObjects;

/// <summary>
/// Conversation surface chrome ([CB-001] view mechanics only). The one imperative
/// seam: the VM's <see cref="ChatViewModel.JumpToMessageRequested"/> event is
/// converted into a row-index scroll on the transcript repeater.
/// </summary>
public partial class ChatView : UserControl
{
    private ChatViewModel? _viewModel;

    public ChatView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        // Reload with the same DataContext fires no DataContextChanged ([CB-004]).
        if (_viewModel is null && DataContext is ChatViewModel vm)
        {
            _viewModel = vm;
            vm.JumpToMessageRequested += OnJumpToMessageRequested;
        }
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e) => Unwire();

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        Unwire();
        if (DataContext is ChatViewModel vm)
        {
            _viewModel = vm;
            vm.JumpToMessageRequested += OnJumpToMessageRequested;
        }
    }

    private void Unwire()
    {
        if (_viewModel is not null)
        {
            _viewModel.JumpToMessageRequested -= OnJumpToMessageRequested;
            _viewModel = null;
        }
    }

    /// <summary>Scrolls the replied-to parent row into view (flash highlight is a future polish seam).</summary>
    private void OnJumpToMessageRequested(PayloadId parentId)
    {
        if (Transcript.ItemsSource is not { } items)
        {
            return;
        }

        var index = 0;
        foreach (var item in items)
        {
            if (item is TranscriptMessageRow row && row.Message.Id == parentId)
            {
                Transcript.ScrollToItem(index);
                return;
            }

            index++;
        }
    }
}
