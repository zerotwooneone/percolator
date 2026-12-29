using Npgsql;
using Percolator.Domain.Common;
using Percolator.Infrastructure.Postgres;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Adapters.Environment;

/// <summary>
/// Binds <c>PERCOLATOR_RELAY__POSTGRES__*</c> into
/// <see cref="PostgresRelayStorageOptions"/> (§2.5) — the single config
/// surface shared by <c>serve</c> and <c>admin</c>. Fails closed on the first
/// invalid value: every bound is validated here and never delegated to
/// <see cref="PostgresRelayStorageOptions.Validate"/> (which still runs at
/// composition as a defense-in-depth backstop).
/// <para>
/// Required: <c>DATABASE</c>, <c>USERNAME</c>, <c>PASSWORDFILE</c>
/// (<see cref="RelayHostErrorCodes.ConfigMissing"/> when absent). Optional
/// with option-matching defaults: <c>HOST</c> (localhost), <c>PORT</c> (5432),
/// <c>SSLMODE</c> (Require), <c>MAXPOOLSIZE</c> (20), <c>COMMANDTIMEOUT</c>
/// (30s), <c>CONNECTTIMEOUT</c> (15s). Durations are integer seconds.
/// </para>
/// <para>
/// Secret material never transits an env var (§3.6): an inline
/// <c>PASSWORD</c> env is rejected whenever present, and the password is
/// loaded from the mounted <c>PASSWORDFILE</c> only.
/// <c>SSLMODE=Disable</c> is rejected for any non-loopback host
/// (<c>INV-PG-ENCRYPTED-DB-LINK</c>); on loopback it binds with
/// <see cref="PostgresRelayStorageOptions.AllowInsecureLoopback"/> set.
/// </para>
/// </summary>
internal static class PostgresEnvBinder
{
    internal const string Prefix = "PERCOLATOR_RELAY__POSTGRES__";
    internal const string HostKey = Prefix + "HOST";
    internal const string PortKey = Prefix + "PORT";
    internal const string DatabaseKey = Prefix + "DATABASE";
    internal const string UsernameKey = Prefix + "USERNAME";
    internal const string PasswordKey = Prefix + "PASSWORD";
    internal const string PasswordFileKey = Prefix + "PASSWORDFILE";
    internal const string SslModeKey = Prefix + "SSLMODE";
    internal const string MaxPoolSizeKey = Prefix + "MAXPOOLSIZE";
    internal const string CommandTimeoutKey = Prefix + "COMMANDTIMEOUT";
    internal const string ConnectTimeoutKey = Prefix + "CONNECTTIMEOUT";

    /// <summary>Mirrors the loopback list inside <see cref="PostgresRelayStorageOptions"/>.</summary>
    private static readonly string[] LoopbackHosts = { "127.0.0.1", "::1", "localhost" };

    public static DomainResult<PostgresRelayStorageOptions> Bind(IEnvVarSource env, SecretFileReader secrets)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(secrets);

        // Fail closed on the inline password channel before anything else is read.
        if (EnvParsing.IsSet(env, PasswordKey))
        {
            return Fail(new DomainError(
                RelayHostErrorCodes.ConfigInvalid,
                $"{PasswordKey} is not supported: secret material is always file-mounted. " +
                $"Set {PasswordFileKey} to a mounted path instead."));
        }

        var host = EnvParsing.Optional(env, HostKey) ?? "localhost";

        var port = EnvParsing.OptionalPort(env, PortKey, 5432);
        if (port.IsFailure)
        {
            return Fail(port.Error);
        }

        var database = EnvParsing.Required(env, DatabaseKey);
        if (database.IsFailure)
        {
            return Fail(database.Error);
        }

        var username = EnvParsing.Required(env, UsernameKey);
        if (username.IsFailure)
        {
            return Fail(username.Error);
        }

        var passwordFileRaw = EnvParsing.Required(env, PasswordFileKey);
        if (passwordFileRaw.IsFailure)
        {
            return Fail(passwordFileRaw.Error);
        }

        var passwordFile = MountedFilePath.Create(passwordFileRaw.Value);
        if (passwordFile.IsFailure)
        {
            return Fail(passwordFile.Error);
        }

        var password = secrets.ReadPasswordFile(passwordFile.Value);
        if (password.IsFailure)
        {
            return Fail(password.Error);
        }

        var sslMode = EnvParsing.OptionalEnum(env, SslModeKey, SslMode.Require);
        if (sslMode.IsFailure)
        {
            return Fail(sslMode.Error);
        }

        var maxPoolSize = EnvParsing.OptionalPositiveInt(env, MaxPoolSizeKey, 20);
        if (maxPoolSize.IsFailure)
        {
            return Fail(maxPoolSize.Error);
        }

        var commandTimeout = EnvParsing.OptionalSeconds(env, CommandTimeoutKey, TimeSpan.FromSeconds(30));
        if (commandTimeout.IsFailure)
        {
            return Fail(commandTimeout.Error);
        }

        var connectTimeout = EnvParsing.OptionalSeconds(env, ConnectTimeoutKey, TimeSpan.FromSeconds(15));
        if (connectTimeout.IsFailure)
        {
            return Fail(connectTimeout.Error);
        }

        var allowInsecureLoopback = false;
        if (sslMode.Value == SslMode.Disable)
        {
            var loopback = Array.Exists(
                LoopbackHosts,
                h => string.Equals(h, host, StringComparison.OrdinalIgnoreCase));
            if (!loopback)
            {
                return Fail(new DomainError(
                    RelayHostErrorCodes.ConfigInvalid,
                    $"{SslModeKey}=Disable is rejected for non-loopback host '{host}' " +
                    "(INV-PG-ENCRYPTED-DB-LINK). Use Require/VerifyCA/VerifyFull, or run " +
                    "against a loopback Postgres for local dev."));
            }

            allowInsecureLoopback = true;
        }

        return DomainResult<PostgresRelayStorageOptions>.Success(new PostgresRelayStorageOptions
        {
            Host = host,
            Port = port.Value,
            Database = database.Value,
            Username = username.Value,
            Password = password.Value,
            MaxPoolSize = maxPoolSize.Value,
            CommandTimeout = commandTimeout.Value,
            ConnectTimeout = connectTimeout.Value,
            SslMode = sslMode.Value,
            AllowInsecureLoopback = allowInsecureLoopback,
        });
    }

    private static DomainResult<PostgresRelayStorageOptions> Fail(DomainError error) =>
        DomainResult<PostgresRelayStorageOptions>.Failure(error);
}
