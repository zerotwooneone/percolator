namespace Percolator.ApplicationIntegrationTests.Harness;

using System.Collections.Generic;
using Percolator.Relay.Adapters.Environment;

/// <summary>
/// Dictionary-backed <see cref="IEnvVarSource"/> double — deterministic and
/// free of process-env mutation, so <c>Program.RunAsync</c> verbs can run in-
/// process without env leakage. Presence is dictionary membership, so a key
/// mapped to <see cref="string.Empty"/> is still "set" (mirroring a set-but-
/// empty real env var). Mirrors the Percolator.Relay.Tests double of the same
/// name; duplicated because <see cref="IEnvVarSource"/> is internal to
/// Percolator.Relay.
/// </summary>
internal sealed class DictionaryEnvVarSource : IEnvVarSource
{
    private readonly IReadOnlyDictionary<string, string> _vars;

    public DictionaryEnvVarSource(IReadOnlyDictionary<string, string>? vars = null) =>
        _vars = vars ?? new Dictionary<string, string>();

    public EnvVarLookupResult Get(string name) =>
        _vars.TryGetValue(name, out var value) ? new EnvVarPresent(value) : new EnvVarAbsent();
}
