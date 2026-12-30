namespace Percolator.Domain.Channels.ValueObjects;

/// <summary>
/// Reference to the group's encrypted avatar blob (Signal GV2 parity). Opaque to the
/// domain — the app layer serializes the full blob reference (id, key, nonce, storage
/// mode, dimensions) into <see cref="GroupAvatarState.Custom"/> so the aggregate carries
/// zero transport/serialization types.
/// </summary>
public sealed record EncryptedGroupAvatar(
    byte[] SerializedReference,
    long PlaintextSizeBytes,
    string MimeType,
    int? Width,
    int? Height)
{
    // SerializedReference is a byte[]; record-default equality would compare it by
    // reference. Content equality makes GroupAvatarState comparisons (and therefore
    // GroupChannel.SetAvatar idempotence) behave correctly.
    public bool Equals(EncryptedGroupAvatar? other) =>
        other is not null
        && other.PlaintextSizeBytes == PlaintextSizeBytes
        && other.MimeType == MimeType
        && other.Width == Width
        && other.Height == Height
        && other.SerializedReference.AsSpan().SequenceEqual(SerializedReference);

    public override int GetHashCode() =>
        HashCode.Combine(PlaintextSizeBytes, MimeType, Width, Height, SerializedReference.Length);
}

/// <summary>
/// Discriminated union for the group's avatar state — <see cref="None"/> (identicon
/// fallback) or <see cref="Custom"/> (encrypted blob reference + content metadata).
/// </summary>
public abstract record GroupAvatarState
{
    private GroupAvatarState() { }

    public sealed record None : GroupAvatarState;

    public sealed record Custom(EncryptedGroupAvatar Avatar) : GroupAvatarState;
}
