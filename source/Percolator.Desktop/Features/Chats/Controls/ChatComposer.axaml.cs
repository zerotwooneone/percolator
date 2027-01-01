// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/CodeBehind.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Controls;

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Percolator.Desktop.Features.Chats.ViewModels;

/// <summary>
/// Unified composer card chrome. All state lives in <see cref="ChatComposerViewModel"/>;
/// this code-behind only owns view-specific mechanics that compiled bindings cannot express:
/// the tunneling Enter-key interception (F3/A5 — the handler must run BEFORE the TextBox's
/// own <c>AcceptsReturn</c> newline handling, so a tunnel subscription is the only correct
/// hook; documented VIEW-009 carve-out), the drag-drop destination overlay, and focus
/// re-requests when the DataContext swaps between LRU-cached composer VMs.
/// </summary>
public partial class ChatComposer : UserControl
{
    private ChatComposerViewModel? _viewModel;
    private Avalonia.Controls.Presenters.TextPresenter? _textPresenter;

    public ChatComposer()
    {
        InitializeComponent();

        // Tunneling interception: Enter must be observed before TextBox consumes it.
        ComposerInput.AddHandler(InputElement.KeyDownEvent, OnComposerKeyDown, RoutingStrategies.Tunnel);

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnComposerDragOver);
        AddHandler(DragDrop.DragEnterEvent, OnComposerDragEnter);
        AddHandler(DragDrop.DragLeaveEvent, OnComposerDragLeave);
        AddHandler(DragDrop.DropEvent, OnComposerDrop);

        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        // The DataContext may already be assigned before the control loads.
        if (_viewModel is null && DataContext is ChatComposerViewModel vm)
        {
            AttachViewModel(vm);
        }

        // Cache the inner presenter — IME composition state lives on its PreeditText.
        _textPresenter = ComposerInput.GetVisualDescendants()
            .OfType<Avalonia.Controls.Presenters.TextPresenter>()
            .FirstOrDefault();

        FocusInput();
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        DetachViewModel();
        DropOverlay.IsVisible = false;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        DetachViewModel();

        if (DataContext is ChatComposerViewModel vm)
        {
            AttachViewModel(vm);

            // A5: swapping in a different (LRU-cached) composer VM re-requests focus so the
            // input caret stays live across conversation switches.
            if (IsLoaded)
            {
                FocusInput();
            }
        }
    }

    private void AttachViewModel(ChatComposerViewModel vm)
    {
        _viewModel = vm;
        vm.FocusRequested += OnViewModelFocusRequested;
        vm.EmojiPickerRequested += OnViewModelEmojiPickerRequested;
    }

    private void DetachViewModel()
    {
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.FocusRequested -= OnViewModelFocusRequested;
        _viewModel.EmojiPickerRequested -= OnViewModelEmojiPickerRequested;
        _viewModel = null;
    }

    /// <summary>
    /// Tunneling Enter/shift+Enter/ctrl+Enter decision: delegated to the VM's pure
    /// <see cref="ChatComposerViewModel.HandleEnterKey"/> so the behavior matrix is
    /// headless-testable. Anything but <see cref="ComposerEnterAction.InsertNewline"/>
    /// is consumed here so the TextBox never sees it.
    /// </summary>
    private void OnComposerKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        // During an active IME composition the commit-Enter arrives while the
        // presenter's PreeditText is still set — swallowing it there would send a
        // partial draft; bail and let the IME consume the keystroke.
        if (!string.IsNullOrEmpty(_textPresenter?.PreeditText))
        {
            return;
        }

        if (e.Key == Key.Enter || e.Key == Key.Return)
        {
            var action = _viewModel.HandleEnterKey(
                e.KeyModifiers.HasFlag(KeyModifiers.Shift),
                e.KeyModifiers.HasFlag(KeyModifiers.Control));

            if (action != ComposerEnterAction.InsertNewline)
            {
                e.Handled = true;
            }

            return;
        }

        // Quick-edit affordance: Up-arrow on an empty composer asks the host to edit the
        // most recent own message (the VM no-ops when text or listeners are absent).
        if (e.Key == Key.Up)
        {
            e.Handled = _viewModel.RequestQuickEditLastMessage();
        }
    }

    /// <summary>
    /// Emoji-picker seam (Wave 3): opens the sibling <see cref="EmojiPickerFlyout"/>
    /// anchored to the emoji button and feeds picks back through
    /// <see cref="ChatComposerViewModel.InsertEmoji"/>, then returns focus to the input.
    /// </summary>
    private void OnViewModelEmojiPickerRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        var pickerVm = _viewModel.EmojiPickerViewModelFactory?.Invoke();
        if (pickerVm is null)
        {
            return;
        }

        var picker = new EmojiPickerFlyout(pickerVm);
        var flyout = new Flyout
        {
            Content = picker,
            Placement = PlacementMode.TopEdgeAlignedRight,
        };

        picker.EmojiPicked += glyph =>
        {
            _viewModel.InsertEmoji(glyph);
            flyout.Hide();
            FocusInput();
        };
        picker.DismissRequested += (_, _) => flyout.Hide();
        flyout.Closed += (_, _) => pickerVm.Dispose();

        flyout.ShowAt(EmojiButton);
    }

    private void OnViewModelFocusRequested(object? sender, EventArgs e) => FocusInput();

    private void FocusInput()
    {
        if (IsLoaded)
        {
            ComposerInput.Focus();
        }
    }

    private void OnComposerDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) && _viewModel?.IsInputEnabled == true
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnComposerDragEnter(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(DataFormat.File))
        {
            DropOverlay.IsVisible = true;
        }
    }

    private void OnComposerDragLeave(object? sender, DragEventArgs e)
    {
        DropOverlay.IsVisible = false;
    }

    private void OnComposerDrop(object? sender, DragEventArgs e)
    {
        DropOverlay.IsVisible = false;

        IReadOnlyList<IStorageItem>? items = e.DataTransfer.TryGetFiles();
        var paths = items?
            .OfType<IStorageFile>()
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrEmpty(p))
            .Cast<string>()
            .ToList();

        if (paths is { Count: > 0 })
        {
            _viewModel?.StageFiles(paths);
        }

        e.Handled = true;
    }
}
