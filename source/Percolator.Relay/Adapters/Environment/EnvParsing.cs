using System.Globalization;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Identities;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Adapters.Environment;

/// <summary>
/// Shared low-level env-value parsing for the binders (§2.5). Parse helpers
/// fail with <see cref="RelayHostErrorCodes.ConfigInvalid"/>; presence helpers
/// decide <see cref="RelayHostErrorCodes.ConfigMissing"/> vs. default.
/// <para>
/// Conventions: a present-but-blank value is treated as unset (required →
/// <c>CONFIG_MISSING</c>, optional → default). All durations are integer
/// <b>seconds</b> — no unit suffixes — matching the Npgsql timeout convention.
/// All numbers parse with the invariant culture.
/// </para>
/// </summary>
internal static class EnvParsing
{
    /// <summary>
    /// The single env key shared by both verbs outside the
    /// <c>POSTGRES__*</c> block — owned here rather than by either verb binder.
    /// </summary>
    internal const string RelayIdentityIdKey = "PERCOLATOR_RELAY__RELAYIDENTITYID";

    /// <summary>True when the variable is set at all (even to a blank value).</summary>
    public static bool IsSet(IEnvVarSource env, string key) =>
        env.Get(key) is EnvVarPresent;

    /// <summary>Trimmed value when present and non-blank; <c>null</c> otherwise.</summary>
    public static string? Optional(IEnvVarSource env, string key) =>
        env.Get(key) is EnvVarPresent { Value: { } raw } && !string.IsNullOrWhiteSpace(raw)
            ? raw.Trim()
            : null;

    /// <summary>Trimmed value; missing or blank → <see cref="RelayHostErrorCodes.ConfigMissing"/>.</summary>
    public static DomainResult<string> Required(IEnvVarSource env, string key)
    {
        var value = Optional(env, key);
        return value is null
            ? DomainResult<string>.Failure(new DomainError(
                RelayHostErrorCodes.ConfigMissing,
                $"Required environment variable {key} is not set."))
            : DomainResult<string>.Success(value);
    }

    public static DomainResult<int> Port(string envName, string raw)
    {
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            || value is < 1 or > 65535)
        {
            return Invalid<int>(envName, raw, "a port in 1..65535");
        }

        return DomainResult<int>.Success(value);
    }

    public static DomainResult<int> PositiveInt(string envName, string raw)
    {
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            || value <= 0)
        {
            return Invalid<int>(envName, raw, "a positive integer");
        }

        return DomainResult<int>.Success(value);
    }

    public static DomainResult<long> PositiveLong(string envName, string raw)
    {
        if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            || value <= 0)
        {
            return Invalid<long>(envName, raw, "a positive integer");
        }

        return DomainResult<long>.Success(value);
    }

    /// <summary>Parses a positive integer number of seconds into a <see cref="TimeSpan"/>.</summary>
    public static DomainResult<TimeSpan> PositiveSeconds(string envName, string raw)
    {
        if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            || seconds <= 0
            || seconds > int.MaxValue)
        {
            return Invalid<TimeSpan>(envName, raw, "a positive integer number of seconds");
        }

        return DomainResult<TimeSpan>.Success(TimeSpan.FromSeconds(seconds));
    }

    /// <summary>Parses a named enum member (case-insensitive); numeric strings are rejected outright — operators must pass explicit names.</summary>
    public static DomainResult<TEnum> DefinedEnum<TEnum>(string envName, string raw)
        where TEnum : struct, Enum
    {
        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
            || !Enum.TryParse<TEnum>(raw, ignoreCase: true, out var value)
            || !Enum.IsDefined(value))
        {
            return Invalid<TEnum>(envName, raw, $"one of {string.Join("/", Enum.GetNames<TEnum>())}");
        }

        return DomainResult<TEnum>.Success(value);
    }

    public static DomainResult<PublicIdentityId> ParsePublicIdentityId(string envName, string raw)
    {
        if (!PublicIdentityId.TryParse(raw, CultureInfo.InvariantCulture, out var id) || !id.IsValid)
        {
            return Invalid<PublicIdentityId>(envName, raw, "a non-empty GUID");
        }

        return DomainResult<PublicIdentityId>.Success(id);
    }

    public static DomainResult<int> OptionalPort(IEnvVarSource env, string key, int fallback) =>
        Optional(env, key) is { } raw ? Port(key, raw) : DomainResult<int>.Success(fallback);

    public static DomainResult<int> OptionalPositiveInt(IEnvVarSource env, string key, int fallback) =>
        Optional(env, key) is { } raw ? PositiveInt(key, raw) : DomainResult<int>.Success(fallback);

    public static DomainResult<long> OptionalPositiveLong(IEnvVarSource env, string key, long fallback) =>
        Optional(env, key) is { } raw ? PositiveLong(key, raw) : DomainResult<long>.Success(fallback);

    public static DomainResult<TimeSpan> OptionalSeconds(IEnvVarSource env, string key, TimeSpan fallback) =>
        Optional(env, key) is { } raw ? PositiveSeconds(key, raw) : DomainResult<TimeSpan>.Success(fallback);

    public static DomainResult<TEnum> OptionalEnum<TEnum>(IEnvVarSource env, string key, TEnum fallback)
        where TEnum : struct, Enum =>
        Optional(env, key) is { } raw ? DefinedEnum<TEnum>(key, raw) : DomainResult<TEnum>.Success(fallback);

    /// <summary>
    /// Parses a <see cref="RelayFeatureFlags"/> combination (e.g.
    /// <c>"PreKeys,Profiles"</c>); any bit outside <see cref="RelayFeatureFlags.All"/> is rejected.
    /// </summary>
    public static DomainResult<RelayFeatureFlags> OptionalFeatures(
        IEnvVarSource env,
        string key,
        RelayFeatureFlags fallback)
    {
        if (Optional(env, key) is not { } raw)
        {
            return DomainResult<RelayFeatureFlags>.Success(fallback);
        }

        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
            || !Enum.TryParse<RelayFeatureFlags>(raw, ignoreCase: true, out var flags)
            || (flags & ~RelayFeatureFlags.All) != 0)
        {
            return Invalid<RelayFeatureFlags>(
                key,
                raw,
                $"a combination of {string.Join("/", Enum.GetNames<RelayFeatureFlags>())}");
        }

        return DomainResult<RelayFeatureFlags>.Success(flags);
    }

    /// <summary>Null when unset — a null bound means "leave the option default" (H-1 limits).</summary>
    public static DomainResult<int?> OptionalNullablePositiveInt(IEnvVarSource env, string key)
    {
        if (Optional(env, key) is not { } raw)
        {
            return DomainResult<int?>.Success(null);
        }

        var parsed = PositiveInt(key, raw);
        return parsed.IsFailure
            ? DomainResult<int?>.Failure(parsed.Error)
            : DomainResult<int?>.Success(parsed.Value);
    }

    /// <summary>Null when unset — a null bound means "leave the option default" (H-1 keepalive bounds).</summary>
    public static DomainResult<TimeSpan?> OptionalNullableSeconds(IEnvVarSource env, string key)
    {
        if (Optional(env, key) is not { } raw)
        {
            return DomainResult<TimeSpan?>.Success(null);
        }

        var parsed = PositiveSeconds(key, raw);
        return parsed.IsFailure
            ? DomainResult<TimeSpan?>.Failure(parsed.Error)
            : DomainResult<TimeSpan?>.Success(parsed.Value);
    }

    // Raw values are never echoed: a misconfigured secret placed in the wrong
    // variable must not leak into error output (privacy invariant).
    private static DomainResult<T> Invalid<T>(string envName, string raw, string expected) =>
        DomainResult<T>.Failure(new DomainError(
            RelayHostErrorCodes.ConfigInvalid,
            $"{envName} is not {expected}."));
}
