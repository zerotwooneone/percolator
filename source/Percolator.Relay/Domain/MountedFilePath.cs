using System.Linq;
using Percolator.Domain.Common;

namespace Percolator.Relay.Domain;

/// <summary>
/// Deployment-mounted file path (secret files, TLS material). Pure syntactic
/// validation only — rooted and non-empty; existence/readability I/O lives in
/// the environment adapter's SecretFileReader (§2.1, §2.5).
/// </summary>
internal sealed record MountedFilePath
{
    public string Path { get; }

    private MountedFilePath(string path) => Path = path;

    public static DomainResult<MountedFilePath> Create(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return DomainResult<MountedFilePath>.Failure(new DomainError(
                RelayHostErrorCodes.ConfigInvalid,
                "Mounted file path is empty or whitespace."));
        }

        if (!System.IO.Path.IsPathRooted(value))
        {
            return DomainResult<MountedFilePath>.Failure(new DomainError(
                RelayHostErrorCodes.ConfigInvalid,
                "Mounted file path is not rooted."));
        }

        if (value.Split('/', '\\').Contains(".."))
        {
            return DomainResult<MountedFilePath>.Failure(new DomainError(
                RelayHostErrorCodes.ConfigInvalid,
                "Mounted file path must not contain '..' segments."));
        }

        return DomainResult<MountedFilePath>.Success(new MountedFilePath(value));
    }
}
