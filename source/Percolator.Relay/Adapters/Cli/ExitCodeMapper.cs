using Percolator.Application.Hosting;
using Percolator.Domain.Common;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Adapters.Cli;

/// <summary>
/// Maps a <see cref="DomainResult"/> to a <see cref="HostExitCode"/> over the
/// closed code set — <see cref="RelayHostErrorCodes"/> plus the shared
/// <see cref="RelayLifecycleErrorCodes"/> (§2.4). Success is always 0; any
/// unrecognized <see cref="DomainError.Code"/> maps to
/// <see cref="HostExitCode.StartupFailed"/>. <see cref="DomainError.Description"/>
/// is never inspected.
/// </summary>
internal static class ExitCodeMapper
{
    public static int Map(DomainResult result)
    {
        if (result.IsSuccess)
        {
            return (int)HostExitCode.Success;
        }

        HostExitCode exitCode = result.Error.Code switch
        {
            RelayHostErrorCodes.UsageError => HostExitCode.UsageError,
            RelayHostErrorCodes.ConfigMissing or RelayHostErrorCodes.ConfigInvalid => HostExitCode.ConfigurationError,
            RelayHostErrorCodes.SecretFileUnreadable or RelayLifecycleErrorCodes.SecretParamsInvalid => HostExitCode.SecretLoadError,
            RelayHostErrorCodes.DbUnreachable => HostExitCode.DatabaseUnreachable,
            // RelayHostErrorCodes.StartupFailed and RelayLifecycleErrorCodes.StartupFailed
            // are the same "STARTUP_FAILED" literal; one arm covers both. Identity
            // mismatch is a startup-phase verification failure, and every
            // unrecognized code is a startup failure by the closed-table rule.
            RelayHostErrorCodes.OperationCancelled => HostExitCode.Cancelled,
            RelayHostErrorCodes.HealthcheckFailed => HostExitCode.Unhealthy,
            RelayHostErrorCodes.StartupFailed or RelayLifecycleErrorCodes.StartupFailed or RelayLifecycleErrorCodes.IdentityMismatch => HostExitCode.StartupFailed,
            _ => HostExitCode.StartupFailed,
        };

        return (int)exitCode;
    }

    /// <summary>Convenience for the typed parse result — maps the error code of a failed <see cref="DomainResult{T}"/>.</summary>
    public static int Map<T>(DomainResult<T> result) =>
        result.IsSuccess
            ? (int)HostExitCode.Success
            : Map(DomainResult.Failure(result.Error));
}
