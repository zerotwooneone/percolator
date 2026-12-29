namespace Percolator.Relay.Adapters.Environment;

/// <summary>
/// Adapter-internal read seam over process environment variables (§2.5). Never
/// an Application port — the environment adapter owns every
/// <c>PERCOLATOR_RELAY__*</c> lookup; tests substitute a dictionary-backed
/// source so no test mutates real process env state.
/// </summary>
internal interface IEnvVarSource
{
    /// <summary>Looks up <paramref name="name"/> exactly once.</summary>
    EnvVarLookupResult Get(string name);
}

/// <summary>
/// Discriminated result of an env-var lookup — present with a raw string value
/// or absent. Replaces the <c>bool</c> + nullable-<c>out</c> pattern (§2.5).
/// </summary>
internal abstract record EnvVarLookupResult;

/// <summary>The variable is set; <see cref="Value"/> is the raw, untrimmed value.</summary>
internal sealed record EnvVarPresent(string Value) : EnvVarLookupResult;

/// <summary>The variable is not set.</summary>
internal sealed record EnvVarAbsent : EnvVarLookupResult;
