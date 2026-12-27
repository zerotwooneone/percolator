namespace Percolator.Desktop.Common.Services;

/// <summary>
/// Closed union for a conversation's mute state — "off", "muted until a UTC instant", or
/// "always". Replaces the old three-state-in-a-`DateTimeOffset?` encoding where
/// `MaxValue` secretly meant Always and a corrupt persisted value silently read as
/// unmuted.
/// </summary>
public abstract record ConversationMuteState
{
    private ConversationMuteState()
    {
    }

    /// <summary>Not muted.</summary>
    public sealed record Off : ConversationMuteState
    {
        public static readonly Off Instance = new();
    }

    /// <summary>Muted until <paramref name="UntilUtc"/> (exclusive).</summary>
    public sealed record MutedUntil(DateTimeOffset UntilUtc) : ConversationMuteState;

    /// <summary>Muted indefinitely.</summary>
    public sealed record Always : ConversationMuteState
    {
        public static readonly Always Instance = new();
    }

    public bool IsMutedAt(DateTimeOffset nowUtc) => this switch
    {
        Always => true,
        MutedUntil m => m.UntilUtc > nowUtc,
        _ => false
    };
}
