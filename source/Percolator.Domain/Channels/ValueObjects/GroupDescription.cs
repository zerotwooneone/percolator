using Percolator.Domain.Common;

namespace Percolator.Domain.Channels.ValueObjects;

/// <summary>
/// Optional free-text group description (Signal GV2 parity). Stored and synced
/// end-to-end encrypted — never a naked <see cref="string"/> on the aggregate.
/// </summary>
public sealed record GroupDescription
{
    public const int MaxLength = 480;

    public string Value { get; }

    private GroupDescription(string value)
    {
        Value = value;
    }

    public static DomainResult<GroupDescription> Create(string? value)
    {
        if (value is null)
        {
            return DomainResult<GroupDescription>.Failure(new DomainError(
                "INVALID_GROUP_DESCRIPTION", "Group description cannot be null; omit the field for no description."));
        }

        var trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            return DomainResult<GroupDescription>.Failure(new DomainError(
                "INVALID_GROUP_DESCRIPTION", "Group description cannot be empty or whitespace."));
        }

        if (trimmed.Length > MaxLength)
        {
            return DomainResult<GroupDescription>.Failure(new DomainError(
                "INVALID_GROUP_DESCRIPTION", $"Group description cannot exceed {MaxLength} characters."));
        }

        return DomainResult<GroupDescription>.Success(new GroupDescription(trimmed));
    }

    public override string ToString() => Value;
}
