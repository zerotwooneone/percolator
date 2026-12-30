// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/CodeBehind.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Controls;

using System;

/// <summary>Where a transcript collection insertion happened relative to the tail.</summary>
internal enum TranscriptAppendKind
{
    /// <summary>Rows appended at the tail (<c>NewStartingIndex == previousCount</c>).</summary>
    TailAppend,

    /// <summary>Rows inserted ahead of the previous tail (history prepend / interior insert).</summary>
    Prepend,
}

/// <summary>Deferred viewport intent the view executes once extent metrics settle.</summary>
internal enum TranscriptScrollAction
{
    /// <summary>Keep the current offset (viewport preserved).</summary>
    None,

    /// <summary>Snap to the tail instantly (conversation open/switch, pill invoke).</summary>
    JumpToBottom,

    /// <summary>Animated scroll to the tail (pinned append, own send).</summary>
    AnimateToBottom,
}

/// <summary>
/// Outcome of a scroll-engine transition. <see cref="Action"/> is the deferred viewport
/// intent — collection changes fire before layout, so the view executes it on the next
/// ScrollChanged/flush once the ScrollViewer extent has caught up.
/// </summary>
internal readonly record struct TranscriptScrollUpdate(
    TranscriptScrollAction Action,
    /// <summary>IsPinnedToBottom flipped — the view surfaces this via TailVisibleChanged.</summary>
    bool PinnedChanged,
    bool IsPinnedToBottom,
    /// <summary>Edge-triggered backward-pagination request (latched until re-armed).</summary>
    bool RequestLoadOlder,
    /// <summary>Running count powering the "N new messages ↓" pill.</summary>
    int PendingIncomingCount);

/// <summary>
/// Pure scroll-state decision engine behind <see cref="ChatTranscriptView"/> (F2 sticky-bottom
/// scroll engine). Deliberately Avalonia-free so Percolator.Desktop.Tests can drive it
/// headlessly via InternalsVisibleTo — UI helpers stay internal per the minimal-API-surface
/// decision in ux-polish-plan.md.
/// </summary>
internal sealed class ChatTranscriptScrollEngine
{
    /// <summary>Distance-from-bottom in px that still counts as pinned to the tail.</summary>
    public const double PinnedThreshold = 48.0;

    /// <summary>Distance-from-top in px at which backward pagination is requested.</summary>
    public const double NearTopThreshold = 64.0;

    /// <summary>Sub-pixel snap tolerance for sticky corrections.</summary>
    public const double SnapEpsilon = 0.5;

    private bool _loadOlderArmed = true;

    /// <summary>True while the transcript tail is within <see cref="PinnedThreshold"/> of the viewport bottom.</summary>
    public bool IsPinnedToBottom { get; private set; } = true;

    /// <summary>Incoming messages appended while unpinned (drives the jump-to-latest pill).</summary>
    public int PendingIncomingCount { get; private set; }

    /// <summary>Kept in sync by the view from the <c>TranscriptLoadMoreHeaderRow</c> contract row.</summary>
    public bool HasOlderMessages { get; set; } = true;

    public double Offset { get; private set; }
    public double ExtentHeight { get; private set; }
    public double ViewportHeight { get; private set; }

    /// <summary>Pixels between the current offset and the extent tail.</summary>
    public double DistanceToBottom() => Math.Max(0, ExtentHeight - ViewportHeight - Offset);

    /// <summary>Raw pin evaluation — a fully-visible transcript (extent &lt;= viewport) counts as pinned.</summary>
    public bool ComputeIsPinned() =>
        ExtentHeight <= ViewportHeight || DistanceToBottom() <= PinnedThreshold;

    /// <summary>
    /// Sticky correction needed: pinned, but the tail drifted out of the viewport
    /// (window resize, composer growth, late-measured content). Skipped while the view
    /// is mid animation so programmatic frames don't fight the easing curve.
    /// </summary>
    public bool NeedsPinCorrection(bool programmaticScrollInFlight) =>
        !programmaticScrollInFlight && IsPinnedToBottom && DistanceToBottom() > SnapEpsilon;

    /// <summary>
    /// Re-evaluates pin state and the near-top pagination trigger from fresh
    /// ScrollViewer metrics. <paramref name="holdPinned"/> keeps the previous pin
    /// value during programmatic animated scrolls (intermediate frames can exceed
    /// the threshold without the user ever leaving the tail).
    /// </summary>
    public TranscriptScrollUpdate UpdateMetrics(
        double offset,
        double extentHeight,
        double viewportHeight,
        bool holdPinned)
    {
        Offset = offset;
        ExtentHeight = extentHeight;
        ViewportHeight = viewportHeight;

        var pinned = holdPinned ? IsPinnedToBottom : ComputeIsPinned();
        var pinnedChanged = pinned != IsPinnedToBottom;
        IsPinnedToBottom = pinned;
        if (pinned)
        {
            // Arriving at the tail (scroll-to-bottom, pill, own send) acknowledges the backlog.
            PendingIncomingCount = 0;
        }

        // Near-top backward pagination, edge-triggered: fires once per visit to the top,
        // re-arms when the user scrolls away or a prepend page lands (keeps filling
        // viewports that are not yet scrollable).
        var requestLoadOlder = false;
        if (extentHeight > 0 && offset <= NearTopThreshold && HasOlderMessages)
        {
            if (_loadOlderArmed)
            {
                requestLoadOlder = true;
                _loadOlderArmed = false;
            }
        }
        if (offset > NearTopThreshold)
        {
            _loadOlderArmed = true;
        }

        return new TranscriptScrollUpdate(
            TranscriptScrollAction.None,
            pinnedChanged,
            pinned,
            requestLoadOlder,
            PendingIncomingCount);
    }

    /// <summary>Conversation open/switch or wholesale reset — land on the latest message.</summary>
    public TranscriptScrollUpdate OnItemsReset()
    {
        var pinnedChanged = !IsPinnedToBottom;
        IsPinnedToBottom = true;
        PendingIncomingCount = 0;
        _loadOlderArmed = true;
        return new TranscriptScrollUpdate(TranscriptScrollAction.JumpToBottom, pinnedChanged, true, false, 0);
    }

    /// <summary>
    /// Tail append. Own send always scrolls to bottom; incoming while pinned smooth-scrolls;
    /// incoming while scrolled up preserves the viewport and grows the unread pill.
    /// </summary>
    public TranscriptScrollUpdate OnTailAppended(bool containsOutgoingMessage, int incomingMessageCount)
    {
        if (containsOutgoingMessage)
        {
            var pinnedChanged = !IsPinnedToBottom;
            IsPinnedToBottom = true;
            PendingIncomingCount = 0;
            return new TranscriptScrollUpdate(TranscriptScrollAction.AnimateToBottom, pinnedChanged, true, false, 0);
        }

        if (IsPinnedToBottom)
        {
            return new TranscriptScrollUpdate(
                TranscriptScrollAction.AnimateToBottom, false, true, false, PendingIncomingCount);
        }

        PendingIncomingCount += Math.Max(0, incomingMessageCount);
        return new TranscriptScrollUpdate(TranscriptScrollAction.None, false, false, false, PendingIncomingCount);
    }

    /// <summary>"N new messages ↓" pill invoked — snap to the tail and clear the backlog.</summary>
    public TranscriptScrollUpdate OnPillInvoked()
    {
        var pinnedChanged = !IsPinnedToBottom;
        IsPinnedToBottom = true;
        PendingIncomingCount = 0;
        return new TranscriptScrollUpdate(TranscriptScrollAction.JumpToBottom, pinnedChanged, true, false, 0);
    }

    /// <summary>Re-arms the near-top latch after a prepend page lands.</summary>
    public void NotifyPrependApplied() => _loadOlderArmed = true;

    /// <summary>Prepend vs tail-append classification — only index == previousCount lands at the tail.</summary>
    public static TranscriptAppendKind ClassifyInsertion(int newStartingIndex, int previousCount) =>
        newStartingIndex >= previousCount ? TranscriptAppendKind.TailAppend : TranscriptAppendKind.Prepend;

    /// <summary>
    /// Scroll anchoring for prepended history:
    /// <c>newOffset = oldOffset + (newExtent − oldExtent)</c> — keeps the same messages
    /// under the viewport so loading older history doesn't jerk the scroll position.
    /// </summary>
    public static double ComputePrependAnchoredOffset(
        double oldOffset,
        double oldExtentHeight,
        double newExtentHeight) =>
        oldOffset + (newExtentHeight - oldExtentHeight);
}
