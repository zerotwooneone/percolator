
public sealed class PeerIdentityKeyPinEntity
{
    public Guid OwnerIdentityId { get; set; }
    public Guid PeerIdentityId { get; set; }
    public byte[] IdentityPublicKey { get; set; } = Array.Empty<byte>();
    public DateTimeOffset PinnedAtUtc { get; set; }
}
