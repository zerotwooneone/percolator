using Percolator.Domain.Common;
using Percolator.SourceGenerators;

namespace Percolator.Domain.Identities.ValueObjects;

/// <summary>
/// Immutable PNG image blob for identity avatars.
/// Invariants:
/// - At most <see cref="MaxBytes"/> and larger than the 8-byte PNG signature.
/// - Must begin with the PNG file signature — enforced for untrusted input via <see cref="Create"/>.
///   The generated <c>FromBytes</c>/<c>FromSpan</c> factories validate size only and are reserved
///   for trusted persistence rehydration where the signature was verified at write time.
/// </summary>
[ByteArray(minLength: 9, maxLength: 524288)]
public sealed partial record AvatarPng
{
    public const int MaxBytes = 512 * 1024;
    private const int SignatureLength = 8;

    private static readonly byte[] SignatureBytes = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    public static ReadOnlySpan<byte> PngSignature => SignatureBytes;

    /// <summary>Validates size and PNG signature for untrusted input (file picker, network fetch).</summary>
    public static DomainResult<AvatarPng> Create(ReadOnlySpan<byte> png)
    {
        if (png.Length is <= SignatureLength or > MaxBytes)
        {
            return DomainResult<AvatarPng>.Failure(new DomainError(
                "INVALID_AVATAR", $"Avatar PNG must be larger than {SignatureLength} bytes and at most {MaxBytes} bytes."));
        }

        if (!HasSignature(png))
        {
            return DomainResult<AvatarPng>.Failure(new DomainError(
                "INVALID_AVATAR", "Avatar must be a PNG image."));
        }

        return DomainResult<AvatarPng>.Success(FromSpan(png));
    }

    public static bool HasSignature(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= SignatureLength && bytes[..SignatureLength].SequenceEqual(SignatureBytes);
}
