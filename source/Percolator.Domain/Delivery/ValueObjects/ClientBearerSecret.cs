using Percolator.Domain.Common;

namespace Percolator.Domain.Delivery.ValueObjects;

/// <summary>
/// Validated client-chosen bearer secret (drain token, delivery token / account
/// UAK, provisioning code, blind-blob upload token, transfer credential).
/// Enforces a minimum length and rejects degenerate low-entropy values —
/// all-zero, constant-byte, and trivially low distinct-byte-count inputs —
/// that would otherwise be trivially guessable bearer credentials.
/// </summary>
public sealed record ClientBearerSecret
{
    /// <summary>Minimum accepted secret length in bytes.</summary>
    public const int MinLength = 16;

    /// <summary>
    /// Minimum count of distinct byte values a secret must contain. A 16-byte
    /// secret drawn uniformly has ~10.4 expected distinct bytes; requiring 8
    /// rejects structured/low-entropy inputs while keeping false rejections of
    /// honest CSPRNG output cryptographically negligible.
    /// </summary>
    public const int MinDistinctBytes = 8;

    public ReadOnlyMemory<byte> Value { get; }

    private ClientBearerSecret(ReadOnlyMemory<byte> value)
    {
        Value = value;
    }

    public static DomainResult<ClientBearerSecret> Create(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < MinLength)
        {
            return Failure("BEARER_SECRET_TOO_SHORT",
                $"Client bearer secret must be at least {MinLength} bytes (got {raw.Length}).");
        }

        Span<bool> seen = stackalloc bool[256];
        var distinct = 0;
        foreach (var b in raw)
        {
            if (!seen[b])
            {
                seen[b] = true;
                if (++distinct >= MinDistinctBytes)
                {
                    break;
                }
            }
        }

        if (distinct < MinDistinctBytes)
        {
            return Failure("BEARER_SECRET_LOW_ENTROPY",
                "Client bearer secret is degenerate: too few distinct byte values.");
        }

        return DomainResult<ClientBearerSecret>.Success(
            new ClientBearerSecret(raw.ToArray()));
    }

    public static ClientBearerSecret Parse(ReadOnlySpan<byte> raw)
    {
        var result = Create(raw);
        if (result.IsFailure)
        {
            throw new ArgumentException(result.Error.Description, nameof(raw));
        }

        return result.Value!;
    }

    private static DomainResult<ClientBearerSecret> Failure(string code, string description) =>
        DomainResult<ClientBearerSecret>.Failure(new DomainError(code, description));

    public bool Matches(ReadOnlySpan<byte> candidate) =>
        System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Value.Span, candidate);

    public byte[] ToArray() => Value.ToArray();
}
