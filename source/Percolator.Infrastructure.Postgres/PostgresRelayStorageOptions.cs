namespace Percolator.Infrastructure.Postgres;

using System;
using Npgsql;

/// <summary>
/// Strongly-typed connection options for <see cref="Persistence.PercolatorRelayDbContext"/>.
/// <para>
/// TLS is mandatory: the relay↔database link carries sensitive operational data
/// (queued envelopes, routing tokens), so <see cref="SslMode.Disable"/> is rejected
/// outright. <see cref="AllowInsecureLoopback"/> is the escape hatch for local
/// containers (e.g. stock Testcontainers images with ssl=off) and fails closed on
/// any non-loopback host.
/// </para>
/// <para>
/// <see cref="ToString"/> emits a credential-redacted rendering — options can never
/// leak passwords into logs or exception messages.
/// </para>
/// </summary>
public sealed class PostgresRelayStorageOptions
{
    private static readonly string[] LoopbackHosts = { "127.0.0.1", "::1", "localhost" };

    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5432;
    public string Database { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public int MaxPoolSize { get; set; } = 20;
    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(15);
    public SslMode SslMode { get; set; } = SslMode.Require;

    /// <summary>
    /// Permits <see cref="SslMode.Disable"/> strictly when <see cref="Host"/> is a
    /// loopback address. Fails closed: any other host with SslMode=Disable throws.
    /// </summary>
    public bool AllowInsecureLoopback { get; set; }

    /// <summary>
    /// The single source of truth for the loopback test shared by options
    /// validation and the host's env binder.
    /// </summary>
    public static bool IsLoopbackHost(string host) =>
        Array.Exists(LoopbackHosts, h => string.Equals(h, host, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> when any bound is violated.
    /// Called by <see cref="BuildConnectionString"/> and by
    /// <c>AddPercolatorRelayPostgresPersistence</c> so a malformed composition fails
    /// fast at startup rather than on first query.
    /// </summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host))
            throw new InvalidOperationException("PostgresRelayStorageOptions.Host must be non-empty.");
        if (string.IsNullOrWhiteSpace(Database))
            throw new InvalidOperationException("PostgresRelayStorageOptions.Database must be non-empty.");
        if (string.IsNullOrWhiteSpace(Username))
            throw new InvalidOperationException("PostgresRelayStorageOptions.Username must be non-empty.");
        if (Port is < 1 or > 65535)
            throw new InvalidOperationException($"PostgresRelayStorageOptions.Port must be in 1..65535 (was {Port}).");
        if (MaxPoolSize <= 0)
            throw new InvalidOperationException($"PostgresRelayStorageOptions.MaxPoolSize must be > 0 (was {MaxPoolSize}).");
        if (CommandTimeout <= TimeSpan.Zero)
            throw new InvalidOperationException("PostgresRelayStorageOptions.CommandTimeout must be positive.");
        if (ConnectTimeout <= TimeSpan.Zero)
            throw new InvalidOperationException("PostgresRelayStorageOptions.ConnectTimeout must be positive.");

        if (SslMode == SslMode.Disable)
        {
            if (!(AllowInsecureLoopback && IsLoopbackHost(Host)))
            {
                throw new InvalidOperationException(
                    "PostgresRelayStorageOptions.SslMode=Disable is rejected: the relay↔database link " +
                    "carries sensitive operational data. Set AllowInsecureLoopback=true with a loopback host " +
                    "(127.0.0.1/::1/localhost) for local containers, or mount a server certificate.");
            }
        }
    }

    /// <summary>Validated Npgsql connection string. Never includes credentials in <see cref="ToString"/>.</summary>
    public string BuildConnectionString()
    {
        Validate();
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = Host,
            Port = Port,
            Database = Database,
            Username = Username,
            Password = Password,
            MaxPoolSize = MaxPoolSize,
            CommandTimeout = (int)CommandTimeout.TotalSeconds,
            Timeout = (int)ConnectTimeout.TotalSeconds,
            SslMode = SslMode,
        };
        return builder.ConnectionString;
    }

    /// <summary>Credential-redacted rendering — password is never emitted.</summary>
    public override string ToString() =>
        $"Host={Host};Port={Port};Database={Database};Username={Username};" +
        $"MaxPoolSize={MaxPoolSize};CommandTimeout={CommandTimeout};ConnectTimeout={ConnectTimeout};" +
        $"SslMode={SslMode};AllowInsecureLoopback={AllowInsecureLoopback}";
}
