namespace Percolator.Domain.Channels.Model;

/// <summary>
/// Shared validation for channel-level disappearing message timers.
/// <c>null</c> or <c>0</c> means disabled (normalized to <c>null</c>); valid non-zero range is
/// 1 second through 28 days (2,419,200 seconds), matching Signal's maximum.
/// </summary>
internal static class DisappearingMessageTimerRules
{
    public const uint MaxTimerSeconds = 2_419_200;

    public static bool TryNormalize(uint? seconds, out uint? normalized)
    {
        if (seconds is null or 0)
        {
            normalized = null;
            return true;
        }

        if (seconds.Value > MaxTimerSeconds)
        {
            normalized = null;
            return false;
        }

        normalized = seconds.Value;
        return true;
    }
}
