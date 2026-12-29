using System.Linq;
using Percolator.Domain.Common;

namespace Percolator.Relay.Domain;

/// <summary>
/// Writable directory root (blob/chunk store volume). Pure syntactic validation
/// only — rooted and non-empty; the EnsureCreated side effect is confined to
/// the environment adapter (§2.1, §2.5).
/// </summary>
internal sealed record WritableDirectoryPath
{
    public string Path { get; }

    private WritableDirectoryPath(string path) => Path = path;

    public static DomainResult<WritableDirectoryPath> Create(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return DomainResult<WritableDirectoryPath>.Failure(new DomainError(
                RelayHostErrorCodes.ConfigInvalid,
                "Writable directory path is empty or whitespace."));
        }

        if (!System.IO.Path.IsPathRooted(value))
        {
            return DomainResult<WritableDirectoryPath>.Failure(new DomainError(
                RelayHostErrorCodes.ConfigInvalid,
                "Writable directory path is not rooted."));
        }

        if (value.Split('/', '\\').Contains(".."))
        {
            return DomainResult<WritableDirectoryPath>.Failure(new DomainError(
                RelayHostErrorCodes.ConfigInvalid,
                "Writable directory path must not contain '..' segments."));
        }

        return DomainResult<WritableDirectoryPath>.Success(new WritableDirectoryPath(value));
    }
}
