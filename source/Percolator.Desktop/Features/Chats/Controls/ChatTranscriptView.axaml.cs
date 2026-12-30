// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/CodeBehind.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Controls;

using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Percolator.Desktop.Features.Chats.Models;

/// <summary>
/// F2 transcript surface: virtualized <see cref="ItemsRepeater"/> inside a
/// <see cref="ScrollViewer"/> ([VIEW-005]) with zero selection chrome. Owns ALL
/// imperative scroll mechanics here in code-behind ([CB-001]); every state decision
/// (pin/unpin, pill counting, pagination trigger, offset anchoring) is delegated to
/// the pure, headlessly-testable <see cref="ChatTranscriptScrollEngine"/>.
/// </summary>
public partial class ChatTranscriptView : UserControl
{
    /// <summary>Transcript contract rows bound by the host (ChatViewModel transcript lands Wave 3).</summary>
    public static readonly StyledProperty<IEnumerable<IChatTranscriptItem>?> ItemsSourceProperty =
        AvaloniaProperty.Register<ChatTranscriptView, IEnumerable<IChatTranscriptItem>?>(nameof(ItemsSource));

    /// <summary>Host-bound backward-pagination command (Wave 3: LoadOlderMessagesAsync).</summary>
    public static readonly StyledProperty<ICommand?> LoadOlderCommandProperty =
        AvaloniaProperty.Register<ChatTranscriptView, ICommand?>(nameof(LoadOlderCommand));

    /// <summary>Host-bound mark-read command (Wave 3: MarkAsReadAsync + focus check via TailVisibleChanged).</summary>
    public static readonly StyledProperty<ICommand?> MarkTailReadCommandProperty =
        AvaloniaProperty.Register<ChatTranscriptView, ICommand?>(nameof(MarkTailReadCommand));

    public static readonly DirectProperty<ChatTranscriptView, bool> IsPinnedToBottomProperty =
        AvaloniaProperty.RegisterDirect<ChatTranscriptView, bool>(
            nameof(IsPinnedToBottom), o => o.IsPinnedToBottom);

    /// <summary>Pending count powering the floating "N new messages ↓" pill.</summary>
    public static readonly DirectProperty<ChatTranscriptView, int> PendingIncomingCountProperty =
        AvaloniaProperty.RegisterDirect<ChatTranscriptView, int>(
            nameof(PendingIncomingCount), o => o.PendingIncomingCount);

    /// <summary>Fires when <see cref="IsPinnedToBottom"/> changes while the view is attached.</summary>
    public event EventHandler? TailVisibleChanged;

    /// <summary>Edge-triggered request for the previous page (near-top scroll).</summary>
    public event EventHandler? LoadOlderRequested;

    private static readonly TimeSpan ScrollAnimationDuration = TimeSpan.FromMilliseconds(180);
    private static readonly TimeSpan ScrollAnimationFrame = TimeSpan.FromMilliseconds(16);

    private readonly ChatTranscriptScrollEngine _engine = new();
    private readonly DispatcherTimer _scrollAnimationTimer;

    private INotifyCollectionChanged? _subscribedSource;
    private int _lastKnownItemCount;
    private bool _isPinnedToBottom = true;
    private int _pendingIncomingCount;

    private TranscriptScrollAction _pendingScrollAction;
    private bool _isAnimatingScroll;
    private double _animationFrom;
    private double _animationTo;
    private TimeSpan _animationElapsed;

    private bool _prependAnchorPending;
    private double _anchorOldOffset;
    private double _anchorOldExtent;

    public ChatTranscriptView()
    {
        InitializeComponent();

        _scrollAnimationTimer = new DispatcherTimer { Interval = ScrollAnimationFrame };
        _scrollAnimationTimer.Tick += OnScrollAnimationTick;

        NewMessagesPill.Click += OnNewMessagesPillClick;
        TranscriptRepeater.ItemsSource = ItemsSource;
    }

    public IEnumerable<IChatTranscriptItem>? ItemsSource
    {
        get => GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public ICommand? LoadOlderCommand
    {
        get => GetValue(LoadOlderCommandProperty);
        set => SetValue(LoadOlderCommandProperty, value);
    }

    public ICommand? MarkTailReadCommand
    {
        get => GetValue(MarkTailReadCommandProperty);
        set => SetValue(MarkTailReadCommandProperty, value);
    }

    public bool IsPinnedToBottom
    {
        get => _isPinnedToBottom;
        private set
        {
            if (!SetAndRaise(IsPinnedToBottomProperty, ref _isPinnedToBottom, value))
            {
                return;
            }

            // TailVisibleChanged fires only while attached ([CB-007]: GetTopLevel is null pre-attach).
            if (TopLevel.GetTopLevel(this) is null)
            {
                return;
            }

            TailVisibleChanged?.Invoke(this, EventArgs.Empty);
            if (value && IsWindowActive())
            {
                TryExecuteCommand(MarkTailReadCommand);
            }
        }
    }

    public int PendingIncomingCount
    {
        get => _pendingIncomingCount;
        private set
        {
            if (SetAndRaise(PendingIncomingCountProperty, ref _pendingIncomingCount, value))
            {
                UpdatePillVisual();
            }
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ItemsSourceProperty)
        {
            TranscriptRepeater.ItemsSource = ItemsSource;
            SubscribeToSource();
            _lastKnownItemCount = CountItems(ItemsSource);
            _prependAnchorPending = false;
            UpdateHeaderState();
            ApplyUpdate(_engine.OnItemsReset());
            SchedulePendingFlush();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        TranscriptScrollViewer.ScrollChanged += OnScrollViewerScrollChanged;
        TranscriptScrollViewer.PointerWheelChanged += OnUserWheelChanged;
        SubscribeToSource();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        TranscriptScrollViewer.ScrollChanged -= OnScrollViewerScrollChanged;
        TranscriptScrollViewer.PointerWheelChanged -= OnUserWheelChanged;
        UnsubscribeFromSource();
        CancelScrollAnimation();
        _pendingScrollAction = TranscriptScrollAction.None;
    }

    // ----- collection observation (reset / tail-append / prepend classification) -----

    private void SubscribeToSource()
    {
        UnsubscribeFromSource();
        _subscribedSource = ItemsSource as INotifyCollectionChanged;
        if (_subscribedSource is not null)
        {
            _subscribedSource.CollectionChanged += OnSourceCollectionChanged;
        }
    }

    private void UnsubscribeFromSource()
    {
        if (_subscribedSource is not null)
        {
            _subscribedSource.CollectionChanged -= OnSourceCollectionChanged;
            _subscribedSource = null;
        }
    }

    private void OnSourceCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Reset:
                _prependAnchorPending = false;
                _lastKnownItemCount = CountItems(ItemsSource);
                UpdateHeaderState();
                ApplyUpdate(_engine.OnItemsReset());
                break;

            case NotifyCollectionChangedAction.Add when e.NewStartingIndex >= 0:
                if (ChatTranscriptScrollEngine.ClassifyInsertion(e.NewStartingIndex, _lastKnownItemCount)
                    == TranscriptAppendKind.Prepend)
                {
                    // Capture anchor BEFORE layout grows the extent; corrected in ScrollChanged.
                    _anchorOldOffset = TranscriptScrollViewer.Offset.Y;
                    _anchorOldExtent = TranscriptScrollViewer.Extent.Height;
                    _prependAnchorPending = true;
                }
                else
                {
                    var containsOutgoing = e.NewItems?
                        .OfType<TranscriptMessageRow>()
                        .Any(r => r.Message.IsOutgoing) == true;
                    var incomingCount = e.NewItems?
                        .OfType<TranscriptMessageRow>()
                        .Count(r => !r.Message.IsOutgoing) ?? 0;
                    ApplyUpdate(_engine.OnTailAppended(containsOutgoing, incomingCount));
                }

                _lastKnownItemCount += e.NewItems?.Count ?? 0;
                break;

            case NotifyCollectionChangedAction.Remove:
                _lastKnownItemCount -= e.OldItems?.Count ?? 0;
                break;

            case NotifyCollectionChangedAction.Replace:
                UpdateHeaderState();
                break;
        }

        SchedulePendingFlush();
    }

    // ----- scroll mechanics (engine decisions → ScrollViewer offsets) -----

    private void OnScrollViewerScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        // 1) Scroll anchoring: extent grew because older rows materialized above the viewport.
        if (_prependAnchorPending && TranscriptScrollViewer.Extent.Height > _anchorOldExtent)
        {
            _prependAnchorPending = false;
            _engine.NotifyPrependApplied();
            var anchored = ChatTranscriptScrollEngine.ComputePrependAnchoredOffset(
                _anchorOldOffset, _anchorOldExtent, TranscriptScrollViewer.Extent.Height);
            TranscriptScrollViewer.Offset = new Vector(TranscriptScrollViewer.Offset.X, anchored);
        }

        // 2) Consume the deferred scroll intent queued by the collection change.
        var pending = _pendingScrollAction;
        _pendingScrollAction = TranscriptScrollAction.None;
        ExecuteScrollAction(pending);

        // 3) Re-evaluate metrics (pin detection + near-top pagination trigger).
        var update = _engine.UpdateMetrics(
            TranscriptScrollViewer.Offset.Y,
            TranscriptScrollViewer.Extent.Height,
            TranscriptScrollViewer.Viewport.Height,
            holdPinned: _isAnimatingScroll);
        ApplyUpdate(update);

        // 4) Sticky correction: any extent/viewport drift while pinned re-docks the tail
        //    (covers resize and composer growth without a separate SizeChanged subscription).
        if (_engine.NeedsPinCorrection(_isAnimatingScroll))
        {
            JumpToBottom();
        }
    }

    private void ExecuteScrollAction(TranscriptScrollAction action)
    {
        switch (action)
        {
            case TranscriptScrollAction.JumpToBottom:
                JumpToBottom();
                break;
            case TranscriptScrollAction.AnimateToBottom:
                AnimateToBottom();
                break;
        }
    }

    private void JumpToBottom() =>
        TranscriptScrollViewer.Offset = new Vector(
            0,
            Math.Max(0, TranscriptScrollViewer.Extent.Height - TranscriptScrollViewer.Viewport.Height));

    private void AnimateToBottom()
    {
        var target = Math.Max(0, TranscriptScrollViewer.Extent.Height - TranscriptScrollViewer.Viewport.Height);
        if (Math.Abs(target - TranscriptScrollViewer.Offset.Y) < 1.0)
        {
            TranscriptScrollViewer.Offset = new Vector(0, target);
            return;
        }

        _animationFrom = TranscriptScrollViewer.Offset.Y;
        _animationTo = target;
        _animationElapsed = TimeSpan.Zero;
        _isAnimatingScroll = true;
        _scrollAnimationTimer.Start();
    }

    private void OnScrollAnimationTick(object? sender, EventArgs e)
    {
        _animationElapsed += ScrollAnimationFrame;
        var t = Math.Min(1.0, _animationElapsed / ScrollAnimationDuration);
        var eased = 1 - Math.Pow(1 - t, 3); // ease-out cubic
        TranscriptScrollViewer.Offset =
            new Vector(0, _animationFrom + (_animationTo - _animationFrom) * eased);

        if (t >= 1.0)
        {
            _scrollAnimationTimer.Stop();
            _isAnimatingScroll = false;
            // The offset set just raised a ScrollChanged — honest pin re-eval lands there.
        }
    }

    private void CancelScrollAnimation()
    {
        if (_isAnimatingScroll)
        {
            _isAnimatingScroll = false;
            _scrollAnimationTimer.Stop();
        }
    }

    private void OnUserWheelChanged(object? sender, PointerWheelEventArgs e) => CancelScrollAnimation();

    /// <summary>
    /// Fallback flush for deferred intents when no ScrollChanged arrives (e.g. reset to a
    /// same-extent collection). The sticky correction in ScrollChanged converges any
    /// mistimed jump once the real extent lands.
    /// </summary>
    private void SchedulePendingFlush()
    {
        if (_pendingScrollAction == TranscriptScrollAction.None)
        {
            return;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                var pending = _pendingScrollAction;
                _pendingScrollAction = TranscriptScrollAction.None;
                ExecuteScrollAction(pending);
            },
            DispatcherPriority.Default);
    }

    // ----- engine output plumbing -----

    private void ApplyUpdate(in TranscriptScrollUpdate update)
    {
        if (update.PinnedChanged)
        {
            IsPinnedToBottom = update.IsPinnedToBottom;
        }

        PendingIncomingCount = update.PendingIncomingCount;

        if (update.RequestLoadOlder)
        {
            LoadOlderRequested?.Invoke(this, EventArgs.Empty);
            TryExecuteCommand(LoadOlderCommand);
        }

        if (update.Action != TranscriptScrollAction.None)
        {
            _pendingScrollAction = update.Action;
        }
    }

    private void UpdatePillVisual()
    {
        var count = PendingIncomingCount;
        NewMessagesPill.IsVisible = count > 0;
        if (count > 0)
        {
            NewMessagesPill.Content = $"{count} new message{(count == 1 ? string.Empty : "s")} ↓";
        }
    }

    private void OnNewMessagesPillClick(object? sender, RoutedEventArgs e)
    {
        var update = _engine.OnPillInvoked();
        // No collection change follows a click — execute the jump immediately.
        var action = update.Action;
        ApplyUpdate(update);
        if (action == TranscriptScrollAction.JumpToBottom)
        {
            _pendingScrollAction = TranscriptScrollAction.None;
            JumpToBottom();
        }
    }

    private void UpdateHeaderState() =>
        _engine.HasOlderMessages =
            ItemsSource?.FirstOrDefault() is TranscriptLoadMoreHeaderRow header
                ? header.HasOlderMessages
                : true;

    /// <summary>
    /// Brings the row at <paramref name="index"/> into the viewport (reply-jump);
    /// <see cref="ItemsRepeater.GetOrCreateElement"/> realizes still-virtualized rows.
    /// </summary>
    public void ScrollToItem(int index)
    {
        if (index < 0)
        {
            return;
        }

        TranscriptRepeater.GetOrCreateElement(index)?.BringIntoView();
    }

    private bool IsWindowActive() =>
        TopLevel.GetTopLevel(this) is not Window window || window.IsActive;

    private static void TryExecuteCommand(ICommand? command)
    {
        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
        }
    }

    private static int CountItems(IEnumerable<IChatTranscriptItem>? items) => items switch
    {
        null => 0,
        IReadOnlyCollection<IChatTranscriptItem> ro => ro.Count,
        ICollection c => c.Count,
        _ => items.Count(),
    };
}
