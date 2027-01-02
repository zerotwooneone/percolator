// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/View.spec.md before modifying this file.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Percolator.Desktop;
using Percolator.Apps.Chat.Features.Media;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Desktop.Features.Chats.Controls;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.PluginSdk;

namespace Percolator.Desktop.Tests.Features.Chats;

/// <summary>
/// F2 scroll-engine seam tests — pinned→auto-scroll, unpinned→pill increments,
/// near-top pagination trigger, prepend offset-anchor math (ux-polish-plan test matrix).
/// Drives <see cref="ChatTranscriptScrollEngine"/> directly; the view only interprets
/// <see cref="TranscriptScrollUpdate"/> decisions into ScrollViewer offsets.
/// </summary>
[TestFixture]
public sealed class ChatTranscriptScrollEngineTests
{
    private const double Viewport = 200;
    private const double Extent = 1000;
    private const double BottomOffset = Extent - Viewport; // 800

    private static ChatTranscriptScrollEngine PinnedEngine()
    {
        var engine = new ChatTranscriptScrollEngine();
        engine.UpdateMetrics(BottomOffset, Extent, Viewport, holdPinned: false);
        return engine;
    }

    private static ChatTranscriptScrollEngine UnpinnedEngine(double offset = 400)
    {
        var engine = PinnedEngine();
        engine.UpdateMetrics(offset, Extent, Viewport, holdPinned: false);
        return engine;
    }

    // ----- pin detection -----

    [Test]
    public void UpdateMetrics_AtExactBottom_IsPinned()
    {
        var engine = new ChatTranscriptScrollEngine();

        var update = engine.UpdateMetrics(BottomOffset, Extent, Viewport, holdPinned: false);

        update.IsPinnedToBottom.Should().BeTrue();
        update.PinnedChanged.Should().BeFalse("engine starts pinned and the tail is already visible");
    }

    [Test]
    public void UpdateMetrics_WithinPinnedThreshold_IsStillPinned()
    {
        var engine = new ChatTranscriptScrollEngine();

        // 40px above the tail — inside the ~48px sticky band.
        var update = engine.UpdateMetrics(BottomOffset - 40, Extent, Viewport, holdPinned: false);

        update.IsPinnedToBottom.Should().BeTrue();
    }

    [Test]
    public void UpdateMetrics_BeyondPinnedThreshold_Unpins()
    {
        var engine = PinnedEngine();

        var update = engine.UpdateMetrics(BottomOffset - 100, Extent, Viewport, holdPinned: false);

        update.IsPinnedToBottom.Should().BeFalse();
        update.PinnedChanged.Should().BeTrue("leaving the tail must surface TailVisibleChanged");
    }

    [Test]
    public void UpdateMetrics_FullyVisibleTranscript_IsPinned()
    {
        var engine = new ChatTranscriptScrollEngine();
        engine.UpdateMetrics(0, Extent, Viewport, holdPinned: false); // scrolled up, long list
        engine.IsPinnedToBottom.Should().BeFalse();

        var update = engine.UpdateMetrics(0, 150, Viewport, holdPinned: false); // short list, all visible

        update.IsPinnedToBottom.Should().BeTrue("a transcript that fits the viewport shows its tail");
    }

    [Test]
    public void UpdateMetrics_HoldPinned_KeepsPinDuringProgrammaticScroll()
    {
        var engine = PinnedEngine();

        // Mid-animation frame far above the tail — pin must not flap while we drive to bottom.
        var held = engine.UpdateMetrics(BottomOffset - 400, Extent, Viewport, holdPinned: true);
        held.IsPinnedToBottom.Should().BeTrue();

        var honest = engine.UpdateMetrics(BottomOffset - 400, Extent, Viewport, holdPinned: false);
        honest.IsPinnedToBottom.Should().BeFalse("without the hold the same offset is genuinely unpinned");
    }

    // ----- tail append decisions -----

    [Test]
    public void OnTailAppended_PinnedIncoming_AnimatesToBottom()
    {
        var engine = PinnedEngine();

        var update = engine.OnTailAppended(containsOutgoingMessage: false, incomingMessageCount: 1);

        update.Action.Should().Be(TranscriptScrollAction.AnimateToBottom);
        update.IsPinnedToBottom.Should().BeTrue();
        update.PendingIncomingCount.Should().Be(0);
    }

    [Test]
    public void OnTailAppended_UnpinnedIncoming_PreservesViewportAndCountsPill()
    {
        var engine = UnpinnedEngine();

        var first = engine.OnTailAppended(containsOutgoingMessage: false, incomingMessageCount: 2);
        var second = engine.OnTailAppended(containsOutgoingMessage: false, incomingMessageCount: 1);

        first.Action.Should().Be(TranscriptScrollAction.None, "viewport is preserved while scrolled up");
        second.PendingIncomingCount.Should().Be(3);
        engine.IsPinnedToBottom.Should().BeFalse();
    }

    [Test]
    public void OnTailAppended_OwnSend_AlwaysScrollsToBottom()
    {
        var engine = UnpinnedEngine();
        engine.OnTailAppended(containsOutgoingMessage: false, incomingMessageCount: 2);

        var update = engine.OnTailAppended(containsOutgoingMessage: true, incomingMessageCount: 0);

        update.Action.Should().Be(TranscriptScrollAction.AnimateToBottom);
        update.IsPinnedToBottom.Should().BeTrue();
        update.PinnedChanged.Should().BeTrue("re-pinning on own send surfaces the tail again");
        update.PendingIncomingCount.Should().Be(0, "own send acknowledges the backlog");
    }

    [Test]
    public void OnTailAppended_PinnedOutgoing_AnimatesToBottom()
    {
        var engine = PinnedEngine();

        var update = engine.OnTailAppended(containsOutgoingMessage: true, incomingMessageCount: 0);

        update.Action.Should().Be(TranscriptScrollAction.AnimateToBottom);
        update.PinnedChanged.Should().BeFalse("already pinned — no transition");
    }

    // ----- pill -----

    [Test]
    public void OnPillInvoked_JumpsToBottomAndClearsCount()
    {
        var engine = UnpinnedEngine();
        engine.OnTailAppended(containsOutgoingMessage: false, incomingMessageCount: 4);

        var update = engine.OnPillInvoked();

        update.Action.Should().Be(TranscriptScrollAction.JumpToBottom);
        update.PendingIncomingCount.Should().Be(0);
        update.IsPinnedToBottom.Should().BeTrue();
        update.PinnedChanged.Should().BeTrue();
    }

    [Test]
    public void UpdateMetrics_ReachingBottomByScroll_ClearsPill()
    {
        var engine = UnpinnedEngine();
        engine.OnTailAppended(containsOutgoingMessage: false, incomingMessageCount: 5);
        engine.PendingIncomingCount.Should().Be(5);

        var update = engine.UpdateMetrics(BottomOffset, Extent, Viewport, holdPinned: false);

        update.PinnedChanged.Should().BeTrue();
        update.PendingIncomingCount.Should().Be(0, "scrolling to the tail acknowledges the backlog");
    }

    // ----- reset -----

    [Test]
    public void OnItemsReset_JumpsToBottomAndResetsState()
    {
        var engine = UnpinnedEngine();
        engine.OnTailAppended(containsOutgoingMessage: false, incomingMessageCount: 3);

        var update = engine.OnItemsReset();

        update.Action.Should().Be(TranscriptScrollAction.JumpToBottom);
        update.IsPinnedToBottom.Should().BeTrue();
        update.PinnedChanged.Should().BeTrue("conversation switch lands on the latest message");
        update.PendingIncomingCount.Should().Be(0);
    }

    // ----- near-top backward pagination -----

    [Test]
    public void UpdateMetrics_NearTop_RequestsLoadOlder_OnlyOnce()
    {
        var engine = UnpinnedEngine();

        var first = engine.UpdateMetrics(10, Extent, Viewport, holdPinned: false);
        var second = engine.UpdateMetrics(10, Extent, Viewport, holdPinned: false);

        first.RequestLoadOlder.Should().BeTrue("offset within the near-top threshold requests a page");
        second.RequestLoadOlder.Should().BeFalse("the trigger is latched while dwelling at the top");
    }

    [Test]
    public void UpdateMetrics_NearTop_ReArmsAfterScrollingAway()
    {
        var engine = UnpinnedEngine();
        engine.UpdateMetrics(10, Extent, Viewport, holdPinned: false);

        engine.UpdateMetrics(300, Extent, Viewport, holdPinned: false); // scrolled away
        var again = engine.UpdateMetrics(10, Extent, Viewport, holdPinned: false);

        again.RequestLoadOlder.Should().BeTrue("scrolling away then back re-arms the latch");
    }

    [Test]
    public void UpdateMetrics_NearTop_NoRequest_WhenNoOlderMessages()
    {
        var engine = UnpinnedEngine();
        engine.HasOlderMessages = false;

        var update = engine.UpdateMetrics(10, Extent, Viewport, holdPinned: false);

        update.RequestLoadOlder.Should().BeFalse();
    }

    [Test]
    public void NotifyPrependApplied_ReArmsLoadOlder()
    {
        var engine = UnpinnedEngine();
        engine.UpdateMetrics(10, Extent, Viewport, holdPinned: false); // fires + disarms

        engine.NotifyPrependApplied();
        var after = engine.UpdateMetrics(10, Extent + 600, Viewport, holdPinned: false);

        after.RequestLoadOlder.Should().BeTrue(
            "a landed page re-arms the latch so short viewports keep filling");
    }

    // ----- insertion classification & anchor math -----

    [Test]
    public void ClassifyInsertion_IndexAtPreviousCount_IsTailAppend()
    {
        ChatTranscriptScrollEngine.ClassifyInsertion(50, 50)
            .Should().Be(TranscriptAppendKind.TailAppend);
        ChatTranscriptScrollEngine.ClassifyInsertion(0, 0)
            .Should().Be(TranscriptAppendKind.TailAppend, "first row of an empty list is a tail append");
    }

    [Test]
    public void ClassifyInsertion_IndexBeforeTail_IsPrepend()
    {
        ChatTranscriptScrollEngine.ClassifyInsertion(0, 50)
            .Should().Be(TranscriptAppendKind.Prepend);
        ChatTranscriptScrollEngine.ClassifyInsertion(1, 50)
            .Should().Be(TranscriptAppendKind.Prepend, "inserts under the LoadMore header row prepend history");
    }

    [Test]
    public void ComputePrependAnchoredOffset_PreservesViewport()
    {
        // newOffset = oldOffset + (newExtent − oldExtent) — F2 scroll anchoring contract.
        ChatTranscriptScrollEngine.ComputePrependAnchoredOffset(120, 1000, 1600)
            .Should().Be(720);

        ChatTranscriptScrollEngine.ComputePrependAnchoredOffset(0, 1000, 1500)
            .Should().Be(500, "anchored at top keeps offset on the same content");
    }

    // ----- sticky correction -----

    [Test]
    public void NeedsPinCorrection_PinnedWithDrift_RequiresSnap()
    {
        var engine = PinnedEngine();
        // Extent grew beneath us (e.g. late-measured content): distance re-opens while pinned.
        engine.UpdateMetrics(BottomOffset, Extent + 100, Viewport, holdPinned: true);

        engine.NeedsPinCorrection(programmaticScrollInFlight: false).Should().BeTrue();
        engine.NeedsPinCorrection(programmaticScrollInFlight: true)
            .Should().BeFalse("in-flight programmatic scrolls must not fight the easing curve");
    }

    [Test]
    public void NeedsPinCorrection_UnpinnedOrDocked_NoSnap()
    {
        var unpinned = UnpinnedEngine();
        unpinned.NeedsPinCorrection(programmaticScrollInFlight: false)
            .Should().BeFalse("scrolled-up viewport is preserved, not dragged to the tail");

        var docked = PinnedEngine();
        docked.NeedsPinCorrection(programmaticScrollInFlight: false)
            .Should().BeFalse("tail already within snap tolerance");
    }

    // ----- view construction smoke (validates compiled XAML + selector wiring) -----

    [Test]
    public async Task ChatTranscriptView_Constructs_WithCompiledXaml()
    {
        // Must run on the session's UI thread: compiling the view materializes shared
        // theme/style resources, and AvaloniaObjects built on the runner thread bind to
        // that thread's dispatcher — they'd fail VerifyAccess when the session later
        // renders them.
        var session = HeadlessUnitTestSession.GetOrStartForAssembly(
            typeof(HeadlessTestAppBuilder).Assembly);
        await session.Dispatch(() =>
        {
            var view = new ChatTranscriptView();

            view.ItemsSource = new IChatTranscriptItem[]
            {
                new TranscriptLoadMoreHeaderRow(IsLoading: false, HasOlderMessages: true),
                new TranscriptDateSeparatorRow(DateTimeOffset.Now),
                new TranscriptUnreadDividerRow(UnreadCount: 3),
            };

            view.ItemsSource.Should().NotBeNull();
            view.IsPinnedToBottom.Should().BeTrue("a fresh transcript starts pinned to the tail");
        }, CancellationToken.None);
    }

    // ----- mixed-row realization (RecyclingElementFactory per-type pools) -----

    private static ChatMessageViewModel NewMessageVm(
        bool isOutgoing,
        ReplyPreviewModel? replyPreview = null,
        IReadOnlyList<ChatAttachmentModel>? attachments = null)
    {
        var model = new ChatMessageModel(
            PayloadId.New(),
            ChannelId.New(),
            PublicIdentityId.New(),
            "Alice",
            "hello",
            DateTimeOffset.UtcNow,
            isOutgoing,
            attachments: attachments,
            replyPreview: replyPreview);
        return new ChatMessageViewModel(model);
    }

    private static ChatAttachmentModel NewAttachment() =>
        new(new MediaAttachmentDto(
            new BlobId("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"),
            "report.pdf",
            "application/pdf",
            12_345,
            Width: null,
            Height: null,
            Waveform: null,
            InlineBytes: null));

    [Test]
    public async Task ChatTranscriptView_MixedRows_RealizePerType_AndBubbleKeepsVmDataContext()
    {
        var incoming = NewMessageVm(isOutgoing: false);
        var outgoing = NewMessageVm(isOutgoing: true);
        // A row whose bubble inflates the reply-quote + attachment buttons — the
        // visibility-gated template children the plain rows never realize.
        var quoted = NewMessageVm(
            isOutgoing: false,
            replyPreview: new ReplyPreviewModel(
                PayloadId.New(), PublicIdentityId.New(), "Bob", "earlier text"),
            attachments: new[] { NewAttachment() });

        // Shared per-assembly session (single dispatcher thread) — see
        // HeadlessTestAppBuilder. Not disposed here: other fixtures reuse it.
        var session = HeadlessUnitTestSession.GetOrStartForAssembly(
            typeof(HeadlessTestAppBuilder).Assembly);
        // Dispatch returns a Task that carries dispatcher-thread exceptions — awaiting it
        // is what makes the assertions (and theme-build failures) observable.
        await session.Dispatch(() =>
        {
            var view = new ChatTranscriptView
            {
                ItemsSource = new IChatTranscriptItem[]
                {
                    new TranscriptLoadMoreHeaderRow(IsLoading: false, HasOlderMessages: true),
                    new TranscriptDateSeparatorRow(DateTimeOffset.Now.AddDays(-1)),
                    incoming,
                    new TranscriptUnreadDividerRow(UnreadCount: 1),
                    new TranscriptDateSeparatorRow(DateTimeOffset.Now),
                    outgoing,
                    quoted,
                },
            };

            var window = new Window { Width = 600, Height = 400, Content = view };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();

                var repeater = view.GetVisualDescendants().OfType<ItemsRepeater>().Single();

                // GetOrCreateElement builds the row's template and assigns DataContext —
                // a wrong-typed ControlTheme cast would throw InvalidCastException here
                // (the exact failure the TranscriptMessageRow wrapper + DataContext-unwrap
                // produced on first realization).
                for (var i = 0; i < 7; i++)
                {
                    view.ScrollToItem(i);
                    Dispatcher.UIThread.RunJobs();
                    repeater.TryGetElement(i).Should().NotBeNull($"row {i} should realize");
                }

                var incomingBubble = repeater.TryGetElement(2)
                    .Should().BeOfType<ChatMessageBubble>("the message template builds a bubble")
                    .Which;
                incomingBubble.DataContext.Should().BeSameAs(incoming,
                    "the row IS the VM — no unwrap binding can leave a transient row DataContext");
                var outgoingBubble = repeater.TryGetElement(5)
                    .Should().BeOfType<ChatMessageBubble>()
                    .Which;
                outgoingBubble.DataContext.Should().BeSameAs(outgoing);

                // Row 6 carries a reply preview + attachment: PART_ReplyQuote and the
                // attachment card button must be realized AND their own templates
                // inflated (a ContentPresenter under each) — the styles attached to
                // template children are evaluated at that point, so illegal `^`
                // selectors in Button.Styles throw here.
                var quotedBubble = repeater.TryGetElement(6).Should().BeOfType<ChatMessageBubble>().Which;
                var quotedButtons = quotedBubble.GetVisualDescendants().OfType<Button>().ToList();
                quotedButtons.Should().Contain(b => b.Name == "PART_ReplyQuote",
                    "HasReplyPreview makes the quote card visible");
                quotedButtons.Should().Contain(b =>
                        b.GetVisualDescendants().OfType<ContentPresenter>().Any(),
                    "a visible button's template inflated — this is where Button.Styles children evaluate");

                // The 😊 button raises ReactionPickerRequested with itself as source, but
                // bubbling out of the ControlTemplate re-targets e.Source to the bubble —
                // the transcript handler must resolve the bubble via 'as' OR ancestor-walk.
                ChatMessageBubble? resolved = null;
                Control? requestedSource = null;
                quotedBubble.AddHandler(ChatMessageBubble.ReactionPickerRequestedEvent, (_, e) =>
                {
                    requestedSource = e.Source as Control;
                    resolved = requestedSource as ChatMessageBubble
                        ?? requestedSource?.FindAncestorOfType<ChatMessageBubble>();
                });
                quotedBubble.QuickReactPart.Should().NotBeNull("the quick-react part exists in the template");
                quotedBubble.QuickReactPart!.RaiseEvent(
                    new RoutedEventArgs(Button.ClickEvent, quotedBubble.QuickReactPart));
                resolved.Should().BeSameAs(quotedBubble,
                    "handler must find the bubble regardless of Source re-targeting");
                requestedSource.Should().BeSameAs(quotedBubble,
                    "documents the retargeting: Source is the templated parent, not the button");

                // Wave 5.1 — hover pill reserved-slot layout. Grid.Column comes from the
                // baseline style rules (an inline LocalValue would block the :outgoing
                // override — STYLE-002); the slot stays measured while hidden so a wide
                // bubble can't re-wrap when the pill appears.
                var inBubblePart = incomingBubble.BubblePart!;
                var inPill = incomingBubble.HoverPillPart!;
                Grid.GetColumn(inBubblePart).Should().Be(0, "incoming renders [bubble|pill]");
                Grid.GetColumn(inPill).Should().Be(1);
                Grid.GetColumn(outgoingBubble.BubblePart!).Should().Be(1, "outgoing renders [pill|bubble]");
                Grid.GetColumn(outgoingBubble.HoverPillPart!).Should().Be(0);

                var rowGrid = incomingBubble.GetVisualDescendants()
                    .OfType<Grid>().Single(g => g.Name == "PART_BubbleRow");

                inPill.Opacity.Should().Be(0, "hidden baseline keeps the slot reserved");
                inPill.IsHitTestVisible.Should().BeFalse(
                    "an invisible pill must not swallow clicks meant for the bubble edge");
                inPill.Bounds.Width.Should().BeGreaterThan(0, "the slot is measured even while hidden");
                var rowWidthBefore = rowGrid.Bounds.Width;

                var hoverPoint = incomingBubble.TranslatePoint(new Point(4, 4), window)
                    ?? throw new InvalidOperationException("bubble is not in the window's visual tree");
                window.MouseMove(hoverPoint);
                Dispatcher.UIThread.RunJobs();

                inPill.Opacity.Should().Be(1);
                inPill.IsHitTestVisible.Should().BeTrue();
                rowGrid.Bounds.Width.Should().Be(rowWidthBefore,
                    "the pill column is reserved — showing it must not reflow the row");

                var bubbleRect = new Rect(
                    inBubblePart.TranslatePoint(new Point(), rowGrid) ?? default, inBubblePart.Bounds.Size);
                var pillRect = new Rect(
                    inPill.TranslatePoint(new Point(), rowGrid) ?? default, inPill.Bounds.Size);
                pillRect.Intersects(bubbleRect).Should().BeFalse(
                    "the pill sits beside the bubble, not overlaid on its text");

                // Crossing the bubble→pill gap must NOT drop :pointerover — the
                // TemplateBinding'd Background on the template root Grid is what
                // hit-tests there (TemplatedControl.Background alone never does).
                var gapInWindow = rowGrid.TranslatePoint(
                        new Point((bubbleRect.Right + pillRect.Left) / 2, bubbleRect.Center.Y),
                        window)
                    ?? throw new InvalidOperationException("row is not in the window's visual tree");
                window.MouseMove(gapInWindow);
                Dispatcher.UIThread.RunJobs();

                var gapHit = window.InputHitTest(gapInWindow) as Visual;
                gapHit.Should().NotBeNull("the gap must hit-test the transparent row background");
                incomingBubble.GetVisualDescendants().Should().Contain((Visual)gapHit!,
                    "the gap resolves inside the bubble's own template, not a sibling row");
                inPill.Opacity.Should().Be(1, "hovering the gap keeps :pointerover alive");
                inPill.IsHitTestVisible.Should().BeTrue();

                // Continuing onto the pill itself — the full transit never dropped hover.
                var pillCenter = inPill.TranslatePoint(pillRect.Center - pillRect.Position, window)
                    ?? throw new InvalidOperationException("pill is not in the window's visual tree");
                window.MouseMove(pillCenter);
                Dispatcher.UIThread.RunJobs();
                window.InputHitTest(pillCenter).Should().NotBeNull(
                    "the pill is clickable once reached");
                inPill.Opacity.Should().Be(1);

                // The bubble's ControlTheme applied and its palette resolves —
                // CardBackgroundFillColorSecondaryBrush is the incoming-bubble surface,
                // AccentFillColorDefaultBrush the outgoing one.
                window.TryFindResource("CardBackgroundFillColorSecondaryBrush", out var incomingBrush)
                    .Should().BeTrue();
                incomingBrush.Should().BeAssignableTo<Avalonia.Media.IBrush>();
                window.TryFindResource("AccentFillColorDefaultBrush", out _)
                    .Should().BeTrue("outgoing bubble consumes the accent brush directly");
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

}
