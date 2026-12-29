namespace Percolator.Relay.Adapters.Cli;

/// <summary>
/// Process exit codes for the relay host CLI (§2.4). An OS/CLI adapter
/// concern — not a Domain concept. <c>1</c> is deliberately unassigned so an
/// unhandled runtime crash never collides with a mapped domain outcome.
/// </summary>
internal enum HostExitCode
{
    Success = 0,
    UsageError = 2,
    ConfigurationError = 3,
    SecretLoadError = 4,
    DatabaseUnreachable = 5,
    StartupFailed = 6,
    Cancelled = 7,
    Unhealthy = 8,
}
