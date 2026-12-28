using Percolator.Domain.Common;

namespace Percolator.Domain.Identities.ValueObjects;

/// <summary>
/// Immutable value object for a persona's free-text status bio.
/// Invariants:
/// - At most <see cref="MaxLength"/> characters.
/// - Absence is expressed by a <c>null</c> <c>StatusBio?</c>, never by an empty value.
/// </summary>
public sealed record StatusBio
{
    public const int MaxLength = 512;

    public string Value { get; }

    private StatusBio(string value)
    {
        Value = value;
    }

    public static DomainResult<StatusBio> Create(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (raw.Length > MaxLength)
        {
            return DomainResult<StatusBio>.Failure(new DomainError(
                "INVALID_STATUS_BIO", $"StatusBio must be {MaxLength} characters or fewer."));
        }

        return DomainResult<StatusBio>.Success(new StatusBio(raw));
    }

    /// <summary>Builds a <see cref="StatusBio"/>? from optional text; null input yields null.</summary>
    public static DomainResult<StatusBio?> CreateOptional(string? raw)
    {
        if (raw is null)
        {
            return DomainResult<StatusBio?>.Success(null);
        }

        var result = Create(raw);
        return result.IsSuccess
            ? DomainResult<StatusBio?>.Success(result.Value)
            : DomainResult<StatusBio?>.Failure(result.Error!);
    }

    /// <summary>Wraps a persisted value — the cap was enforced when the bio was written.</summary>
    public static StatusBio FromPersisted(string raw) => new(raw);

    public override string ToString() => Value;
}
