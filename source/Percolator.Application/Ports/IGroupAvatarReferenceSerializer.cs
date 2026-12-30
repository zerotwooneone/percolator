using Percolator.Domain.Common;
using Percolator.PluginSdk;

namespace Percolator.Application.Ports;

/// <summary>
/// Serializes the group avatar's <see cref="BlobReference"/> to and from the opaque
/// byte payload stored inside <c>EncryptedGroupAvatar.SerializedReference</c>
/// (Signal GV2 group profile parity). The application layer owns WHAT is encoded;
/// the infrastructure adapter owns the wire format (protobuf).
/// </summary>
public interface IGroupAvatarReferenceSerializer
{
    /// <summary>
    /// Serializes a blob reference into the deterministic wire form stored inside the
    /// encrypted avatar field.
    /// </summary>
    DomainResult<byte[]> Serialize(BlobReference reference);

    /// <summary>
    /// Deserializes a blob reference previously produced by <see cref="Serialize"/>.
    /// Fails on malformed input rather than throwing.
    /// </summary>
    DomainResult<BlobReference> Deserialize(ReadOnlyMemory<byte> serializedReference);
}
