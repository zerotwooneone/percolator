using Percolator.Relay.Adapters.Environment;

namespace Percolator.Relay.Tests.Adapters.Environment;

/// <summary>
/// Dictionary-backed <see cref="IEnvVarSource"/> double (§4.3) — deterministic
/// and free of process-env mutation. Presence is dictionary membership, so a
/// key mapped to <see cref="string.Empty"/> is still "set" (mirroring a
/// set-but-empty real env var).
/// </summary>
internal sealed class DictionaryEnvVarSource : IEnvVarSource
{
    private readonly IReadOnlyDictionary<string, string> _vars;

    public DictionaryEnvVarSource(IReadOnlyDictionary<string, string>? vars = null) =>
        _vars = vars ?? new Dictionary<string, string>();

    public EnvVarLookupResult Get(string name) =>
        _vars.TryGetValue(name, out var value) ? new EnvVarPresent(value) : new EnvVarAbsent();
}
