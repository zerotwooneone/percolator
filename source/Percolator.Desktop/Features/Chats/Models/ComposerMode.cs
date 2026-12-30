// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Models;

/// <summary>
/// Declarative composer mode. <see cref="Compose"/> is the default; <see cref="Reply"/>
/// and <see cref="Edit"/> carry the target <see cref="ChatMessageSnapshot"/> so the
/// banner can render a read-only snapshot (VM-002 keeps domain types out of the view).
/// </summary>
public abstract record ComposerMode
{
    private ComposerMode()
    {
    }

    /// <summary>Default free-text composition.</summary>
    public static readonly ComposerMode Compose = new ComposeMode();

    private sealed record ComposeMode : ComposerMode;

    /// <summary>Reply composition; the target snapshot renders the context banner and
    /// seeds <c>ReplyContext</c> on the outgoing <see cref="Percolator.Apps.Chat.Features.Messaging.SendMessageCommand"/>.</summary>
    public sealed record Reply(ChatMessageSnapshot Target) : ComposerMode;

    /// <summary>Edit composition; the target snapshot renders the context banner and its
    /// <c>Id</c> drives <see cref="Percolator.Apps.Chat.Features.Messaging.EditMessageCommand"/>.</summary>
    public sealed record Edit(ChatMessageSnapshot Target) : ComposerMode;
}

/// <summary>
/// Input/send gating state for the composer card. Distinct from <see cref="ComposerMode"/>:
/// the mode describes <em>what</em> is being composed while the gate describes <em>whether</em>
/// outbound content is currently allowed.
/// </summary>
public abstract record ComposerGate
{
    private ComposerGate()
    {
    }

    /// <summary>Composer fully enabled.</summary>
    public static readonly ComposerGate Ready = new ReadyGate();

    /// <summary>Outbound peer connection is awaiting acceptance; input and send are disabled.</summary>
    public static readonly ComposerGate PendingAcceptance = new PendingAcceptanceGate();

    /// <summary>The peer's safety number changed; outbound sends halt behind an explicit
    /// review affordance (SYS-KEY-CHANGE-TRUST-HALT).</summary>
    public static readonly ComposerGate SafetyNumberChanged = new SafetyNumberChangedGate();

    /// <summary>True when the gate also disables typing (pending acceptance).</summary>
    public bool BlocksInput => this == PendingAcceptance;

    /// <summary>True when the gate blocks outbound send/transfer actions.</summary>
    public bool BlocksSend => this != Ready;

    private sealed record ReadyGate : ComposerGate;

    private sealed record PendingAcceptanceGate : ComposerGate;

    private sealed record SafetyNumberChangedGate : ComposerGate;
}
