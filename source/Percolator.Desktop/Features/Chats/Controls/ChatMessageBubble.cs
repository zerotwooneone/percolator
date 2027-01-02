// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/CodeBehind.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Controls;

using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Percolator.Desktop.Common.Controls;
using Percolator.Desktop.Features.Chats.ViewModels;

/// <summary>
/// Unified chat-message bubble control (Slice F1). One control replaces the duplicated
/// outgoing/incoming StackPanel trees in <c>ChatView.axaml</c>; direction, grouping,
/// and lifecycle state are expressed through pseudo-classes driven by the
/// <see cref="ChatMessageViewModel"/> DataContext — zero XAML duplication.
///
/// Pseudo-classes (set from VM state via <see cref="ChatMessageBubbleState.Derive"/>):
/// <c>:outgoing</c>/<c>:incoming</c>, <c>:continuation</c> (grouped within a sender
/// group), <c>:tombstone</c> (deleted or expired), <c>:failed</c>, <c>:sending</c>,
/// <c>:edited</c>, <c>:has-reactions</c>, <c>:dm</c> (1-to-1 direct conversation — hides the
/// redundant author-name header). <c>:pointerover</c> is managed by Avalonia.
/// </summary>
[PseudoClasses(
    OutgoingPseudoClass,
    IncomingPseudoClass,
    ContinuationPseudoClass,
    TombstonePseudoClass,
    FailedPseudoClass,
    SendingPseudoClass,
    EditedPseudoClass,
    HasReactionsPseudoClass,
    FlyoutOpenPseudoClass,
    DmPseudoClass)]
[TemplatePart(PartAvatarSlot, typeof(Panel))]
[TemplatePart(PartAvatar, typeof(PeerAvatar))]
[TemplatePart(PartAuthorHeader, typeof(TextBlock))]
[TemplatePart(PartBubble, typeof(Border))]
[TemplatePart(PartReplyQuote, typeof(Button))]
[TemplatePart(PartAttachments, typeof(ItemsControl))]
[TemplatePart(PartBody, typeof(SelectableTextBlock))]
[TemplatePart(PartLinkPreview, typeof(Border))]
[TemplatePart(PartMetadata, typeof(Panel))]
[TemplatePart(PartEditedBadge, typeof(TextBlock))]
[TemplatePart(PartExpiration, typeof(TextBlock))]
[TemplatePart(PartDeliveryTick, typeof(Button))]
[TemplatePart(PartReactions, typeof(ItemsControl))]
[TemplatePart(PartFailedRow, typeof(Panel))]
[TemplatePart(PartHoverPill, typeof(Border))]
[TemplatePart(PartQuickReact, typeof(Button))]
[TemplatePart(PartMoreActions, typeof(Button))]
public class ChatMessageBubble : TemplatedControl
{
    // ---- Pseudo-class names (the ControlTheme styles these) ----
    public const string OutgoingPseudoClass = ":outgoing";
    public const string IncomingPseudoClass = ":incoming";
    public const string ContinuationPseudoClass = ":continuation";
    public const string TombstonePseudoClass = ":tombstone";
    public const string FailedPseudoClass = ":failed";
    public const string SendingPseudoClass = ":sending";
    public const string EditedPseudoClass = ":edited";
    public const string HasReactionsPseudoClass = ":has-reactions";
    public const string FlyoutOpenPseudoClass = ":flyout-open";
    public const string DmPseudoClass = ":dm";

    // ---- Template part names (see Features/Chats/Themes/ChatMessageBubble.axaml) ----
    public const string PartAvatarSlot = "PART_AvatarSlot";
    public const string PartAvatar = "PART_Avatar";
    public const string PartAuthorHeader = "PART_AuthorHeader";
    public const string PartBubble = "PART_Bubble";
    public const string PartReplyQuote = "PART_ReplyQuote";
    public const string PartAttachments = "PART_Attachments";
    public const string PartBody = "PART_Body";
    public const string PartLinkPreview = "PART_LinkPreview";
    public const string PartMetadata = "PART_Metadata";
    public const string PartEditedBadge = "PART_EditedBadge";
    public const string PartExpiration = "PART_Expiration";
    public const string PartDeliveryTick = "PART_DeliveryTick";
    public const string PartReactions = "PART_Reactions";
    public const string PartFailedRow = "PART_FailedRow";
    public const string PartHoverPill = "PART_HoverPill";
    public const string PartQuickReact = "PART_QuickReact";
    public const string PartMoreActions = "PART_MoreActions";

    /// <summary>
    /// Bubbles up to the transcript host when the hover pill's \U0001f60a button is pressed —
    /// the host opens the emoji/Nerd picker flyout anchored at <see cref="RoutedEventArgs.Source"/>.
    /// </summary>
    public static readonly RoutedEvent<RoutedEventArgs> ReactionPickerRequestedEvent =
        RoutedEvent.Register<ChatMessageBubble, RoutedEventArgs>(
            nameof(ReactionPickerRequested), RoutingStrategies.Bubble);

    public event EventHandler<RoutedEventArgs>? ReactionPickerRequested
    {
        add => AddHandler(ReactionPickerRequestedEvent, value);
        remove => RemoveHandler(ReactionPickerRequestedEvent, value);
    }

    private ChatMessageViewModel? _viewModel;

    private Border? _bubble;
    private Border? _hoverPill;
    private Button? _quickReact;
    private Button? _moreActions;

    /// <summary>Current derived visual state; exposed for inspection/testing.</summary>
    internal ChatBubbleVisualState VisualState { get; private set; }

    /// <summary>Resolved template parts — exposed for headless template tests (Wave 3).</summary>
    internal Border? BubblePart => _bubble;
    internal Border? HoverPillPart => _hoverPill;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // Re-hook on (re)attachment — controls are recycled by virtualization ([CB-004]).
        HookViewModel();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        // Pair every subscription with a teardown ([CB-004]).
        UnhookViewModel();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == DataContextProperty)
        {
            HookViewModel();
        }
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        // Template parts are resolved exclusively here ([CB-005]).
        _bubble = e.NameScope.Find<Border>(PartBubble);
        _hoverPill = e.NameScope.Find<Border>(PartHoverPill);

        if (_quickReact is not null)
        {
            _quickReact.Click -= OnQuickReactClick;
        }
        if (_moreActions?.Flyout is not null)
        {
            _moreActions.Flyout.Opened -= OnPillFlyoutOpened;
            _moreActions.Flyout.Closed -= OnPillFlyoutClosed;
        }

        _quickReact = e.NameScope.Find<Button>(PartQuickReact);
        _moreActions = e.NameScope.Find<Button>(PartMoreActions);

        if (_quickReact is not null)
        {
            _quickReact.Click += OnQuickReactClick;
        }
        if (_moreActions?.Flyout is not null)
        {
            _moreActions.Flyout.Opened += OnPillFlyoutOpened;
            _moreActions.Flyout.Closed += OnPillFlyoutClosed;
        }
    }

    /// <summary>
    /// The \U0001f60a button asks the host for the full emoji/Nerd picker instead of
    /// dispatching a hardcoded reaction — the routed event carries the button as
    /// <see cref="RoutedEventArgs.Source"/> for flyout anchoring.
    /// </summary>
    private void OnQuickReactClick(object? sender, RoutedEventArgs e) =>
        RaiseEvent(new RoutedEventArgs(ReactionPickerRequestedEvent, _quickReact));

    /// <summary>The 😊 button part, exposed for flyout anchoring — bubbling re-targets
    /// <see cref="RoutedEventArgs.Source"/> to this bubble, losing the original button.</summary>
    internal Control? QuickReactPart => _quickReact;

    private void OnPillFlyoutOpened(object? sender, EventArgs e) => SetFlyoutOpen(true);

    private void OnPillFlyoutClosed(object? sender, EventArgs e) => SetFlyoutOpen(false);

    /// <summary>
    /// Marks/unmarks <c>:flyout-open</c> while a flyout anchored inside the pill is open so
    /// the pill (and therefore its anchor buttons) stays rendered after the pointer leaves.
    /// </summary>
    internal void SetFlyoutOpen(bool open) => PseudoClasses.Set(FlyoutOpenPseudoClass, open);

    private void HookViewModel()
    {
        var vm = DataContext as ChatMessageViewModel;
        if (ReferenceEquals(vm, _viewModel))
        {
            UpdatePseudoClasses();
            return;
        }

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = vm;

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        UpdatePseudoClasses();
    }

    private void UnhookViewModel()
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        UpdatePseudoClasses();
    }

    private void UpdatePseudoClasses()
    {
        var state = ChatMessageBubbleState.Derive(_viewModel);
        VisualState = state;

        PseudoClasses.Set(OutgoingPseudoClass, state.HasFlag(ChatBubbleVisualState.Outgoing));
        PseudoClasses.Set(IncomingPseudoClass, state.HasFlag(ChatBubbleVisualState.Incoming));
        PseudoClasses.Set(ContinuationPseudoClass, state.HasFlag(ChatBubbleVisualState.Continuation));
        PseudoClasses.Set(TombstonePseudoClass, state.HasFlag(ChatBubbleVisualState.Tombstone));
        PseudoClasses.Set(FailedPseudoClass, state.HasFlag(ChatBubbleVisualState.Failed));
        PseudoClasses.Set(SendingPseudoClass, state.HasFlag(ChatBubbleVisualState.Sending));
        PseudoClasses.Set(EditedPseudoClass, state.HasFlag(ChatBubbleVisualState.Edited));
        PseudoClasses.Set(HasReactionsPseudoClass, state.HasFlag(ChatBubbleVisualState.HasReactions));
        PseudoClasses.Set(DmPseudoClass, state.HasFlag(ChatBubbleVisualState.DirectMessage));
    }
}

/// <summary>
/// Bitmask of bubble visual states — the pure, headless-testable core behind the
/// pseudo-classes. Kept free of Avalonia control dependencies.
/// </summary>
[Flags]
internal enum ChatBubbleVisualState
{
    None = 0,
    Outgoing = 1 << 0,
    Incoming = 1 << 1,
    Continuation = 1 << 2,
    Tombstone = 1 << 3,
    Failed = 1 << 4,
    Sending = 1 << 5,
    Edited = 1 << 6,
    HasReactions = 1 << 7,
    DirectMessage = 1 << 8,
}

/// <summary>
/// Derives <see cref="ChatBubbleVisualState"/> from <see cref="ChatMessageViewModel"/>.
/// Pure function — unit-tested in Percolator.Desktop.Tests without a headless host.
/// </summary>
internal static class ChatMessageBubbleState
{
    public static ChatBubbleVisualState Derive(ChatMessageViewModel? vm)
    {
        if (vm is null)
        {
            return ChatBubbleVisualState.Incoming;
        }

        var state = vm.IsOutgoing
            ? ChatBubbleVisualState.Outgoing
            : ChatBubbleVisualState.Incoming;

        if (vm.IsContinuation)
        {
            state |= ChatBubbleVisualState.Continuation;
        }

        // Expired messages render the tombstone placeholder ("This message was deleted"),
        // so they share the tombstone visual state (A3 tombstone italics fix).
        if (vm.IsTombstone || vm.IsExpired)
        {
            state |= ChatBubbleVisualState.Tombstone;
        }

        if (vm.IsFailed)
        {
            state |= ChatBubbleVisualState.Failed;
        }

        if (vm.IsSending)
        {
            state |= ChatBubbleVisualState.Sending;
        }

        if (vm.IsEdited)
        {
            state |= ChatBubbleVisualState.Edited;
        }

        if (vm.HasReactions)
        {
            state |= ChatBubbleVisualState.HasReactions;
        }

        if (vm.IsDirectMessage)
        {
            state |= ChatBubbleVisualState.DirectMessage;
        }

        return state;
    }
}
