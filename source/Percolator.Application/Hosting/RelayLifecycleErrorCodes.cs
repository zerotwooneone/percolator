namespace Percolator.Application.Hosting;

/// <summary>
/// <see cref="Percolator.Domain.Common.DomainError.Code"/> constants emitted by
/// the shared relay lifecycle engine. Hosts map these (plus their own codes) to
/// process exit codes; consumers assert codes, never descriptions.
/// </summary>
public static class RelayLifecycleErrorCodes
{
    /// <summary>An ordered startup step failed or threw; already-started components were rolled back in reverse order.</summary>
    public const string StartupFailed = "STARTUP_FAILED";

    /// <summary>Live signing key material was missing, did not re-derive to the composed relay identity, or violated the operator pin.</summary>
    public const string IdentityMismatch = "RELAY_IDENTITY_MISMATCH";

    /// <summary>The relay's zkgroup <c>ServerSecretParams</c> could not be loaded or validated for the composed relay identity.</summary>
    public const string SecretParamsInvalid = "SERVER_SECRET_PARAMS_INVALID";

    /// <summary>Startup was cancelled via the run token before completion.</summary>
    public const string OperationCancelled = "OPERATION_CANCELLED";
}
