namespace Percolator.Relay.Adapters.Environment;

/// <summary>
/// Production <see cref="IEnvVarSource"/> over
/// <see cref="System.Environment.GetEnvironmentVariable(string)"/>.
/// </summary>
internal sealed class SystemEnvVarSource : IEnvVarSource
{
    public EnvVarLookupResult Get(string name)
    {
        var value = global::System.Environment.GetEnvironmentVariable(name);
        return value is null ? new EnvVarAbsent() : new EnvVarPresent(value);
    }
}
