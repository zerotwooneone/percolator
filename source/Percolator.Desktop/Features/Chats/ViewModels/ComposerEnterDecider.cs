// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using Percolator.Desktop.Common.Storage;

namespace Percolator.Desktop.Features.Chats.ViewModels;

/// <summary>What the composer's tunneling Enter handler should do for a key press.</summary>
internal enum ComposerEnterAction
{
    /// <summary>No-op: consume the press (empty Enter never produces a newline).</summary>
    Suppress,

    /// <summary>Let the press fall through so the <c>TextBox</c> inserts a newline.</summary>
    InsertNewline,

    /// <summary>Consume the press and invoke the send command.</summary>
    Send,
}

/// <summary>
/// Pure decision helper for composer Enter-key semantics. Deterministic and headless so the
/// behavior matrix (empty Enter no-op, Shift+Enter newline, Ctrl+Enter send) is unit-testable
/// without Avalonia input plumbing.
/// </summary>
internal static class ComposerEnterDecider
{
    /// <summary>
    /// Decide the action for an Enter press.
    /// </summary>
    /// <param name="hasContent">True when the composer holds text or attachments.</param>
    /// <param name="isShiftDown">Shift modifier state.</param>
    /// <param name="isCtrlDown">Ctrl modifier state.</param>
    /// <param name="canSend">True when the send gate is open (Ready, not pending/flagged).</param>
    /// <param name="behavior">The user's persisted Enter behavior.</param>
    internal static ComposerEnterAction Decide(
        bool hasContent,
        bool isShiftDown,
        bool isCtrlDown,
        bool canSend,
        ComposerEnterBehavior behavior)
    {
        if (isShiftDown)
        {
            // Shift always wins: explicit newline request.
            return ComposerEnterAction.InsertNewline;
        }

        if (isCtrlDown && behavior == ComposerEnterBehavior.NewlineOnEnter)
        {
            return canSend && hasContent ? ComposerEnterAction.Send : ComposerEnterAction.Suppress;
        }

        if (behavior == ComposerEnterBehavior.NewlineOnEnter)
        {
            // Enter is purely a newline in this mode, even when empty.
            return ComposerEnterAction.InsertNewline;
        }

        // SendOnEnter (default).
        if (!hasContent || !canSend)
        {
            return ComposerEnterAction.Suppress;
        }

        return ComposerEnterAction.Send;
    }
}
