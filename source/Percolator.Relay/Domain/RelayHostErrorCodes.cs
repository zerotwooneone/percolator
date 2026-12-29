using Percolator.Domain.Common;

namespace Percolator.Relay.Domain;

/// <summary>
/// Closed set of <see cref="DomainError.Code"/> constants emitted by the relay host.
/// These (plus existing kernel codes in <c>DomainErrorCodes</c>) are the only codes
/// the CLI exit-code mapper understands (§2.1, §2.4).
/// </summary>
internal static class RelayHostErrorCodes
{
    /// <summary>Malformed or unknown argv — CLI usage failure.</summary>
    public const string UsageError = "USAGE_ERROR";

    /// <summary>A required configuration value (env var, mounted path) is absent.</summary>
    public const string ConfigMissing = "CONFIG_MISSING";

    /// <summary>A supplied configuration value is malformed or out of range.</summary>
    public const string ConfigInvalid = "CONFIG_INVALID";

    /// <summary>A mounted secret file is missing, unreadable, or has unsafe permissions.</summary>
    public const string SecretFileUnreadable = "SECRET_FILE_UNREADABLE";

    /// <summary>The operational Postgres store cannot be reached.</summary>
    public const string DbUnreachable = "DB_UNREACHABLE";

    /// <summary>A startup workflow step failed.</summary>
    public const string StartupFailed = "STARTUP_FAILED";

    /// <summary>The operation was cancelled before completion (SIGINT/SIGTERM).</summary>
    public const string OperationCancelled = "OPERATION_CANCELLED";

    /// <summary>The transport listener did not accept a probe connection.</summary>
    public const string HealthcheckFailed = "HEALTHCHECK_FAILED";
}
