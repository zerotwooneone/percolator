// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Transports.Models;

/// <summary>
/// Stable identity for a Left-Rail folder. Distinct from <see cref="Percolator.Domain.Identities.PublicIdentityId"/> —
/// a folder id and a relay identity are different concepts and must not be interchangeable.
/// </summary>
public readonly record struct RelayFolderId(Guid Value)
{
    public bool IsValid => Value != Guid.Empty;

    public void EnsureValid(string? paramName = null)
    {
        if (Value == Guid.Empty)
        {
            if (paramName is not null)
            {
                throw new ArgumentException("Identifier 'RelayFolderId' cannot be empty.", paramName);
            }
            throw new InvalidOperationException("Identifier 'RelayFolderId' cannot be uninitialized or empty.");
        }
    }

    public static RelayFolderId New() => new(Guid.NewGuid());

    public static RelayFolderId FromGuid(Guid value) => new(value);

    public override string ToString() => Value.ToString();
}
