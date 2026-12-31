using System.Text;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.PluginSdk;

namespace Percolator.Apps.Chat.Tests.TestDoubles;

/// <summary>
/// Deterministic fake for <see cref="IGroupAvatarReferenceSerializer"/>. Uses a trivial
/// binary encoding — enough for round-trip tests without coupling to protobuf.
/// </summary>
public sealed class FakeGroupAvatarReferenceSerializer : IGroupAvatarReferenceSerializer
{
    public int SerializeCallCount { get; private set; }
    public int DeserializeCallCount { get; private set; }

    public DomainResult<byte[]> Serialize(BlobReference reference)
    {
        SerializeCallCount++;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(reference.Id.HexDigest);
        writer.Write(reference.CiphertextSha256.Length);
        writer.Write(reference.CiphertextSha256);
        writer.Write(reference.EncryptionKey.Length);
        writer.Write(reference.EncryptionKey);
        writer.Write(reference.BaseNonce.Length);
        writer.Write(reference.BaseNonce);
        writer.Write(reference.PlaintextSizeBytes);
        writer.Write(reference.CiphertextSizeBytes);
        writer.Write(reference.MimeType);
        writer.Write(reference.ExpiresAtUtc.ToUnixTimeSeconds());
        writer.Write((int)reference.StorageMode);
        writer.Write(reference.RelayEndpointUri ?? string.Empty);
        writer.Write(reference.Width ?? -1);
        writer.Write(reference.Height ?? -1);
        writer.Flush();
        return DomainResult<byte[]>.Success(stream.ToArray());
    }

    public DomainResult<BlobReference> Deserialize(ReadOnlyMemory<byte> serializedReference)
    {
        DeserializeCallCount++;
        try
        {
            using var stream = new MemoryStream(serializedReference.ToArray());
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            var reference = new BlobReference
            {
                Id = new BlobId(reader.ReadString()),
                CiphertextSha256 = reader.ReadBytes(reader.ReadInt32()),
                EncryptionKey = reader.ReadBytes(reader.ReadInt32()),
                BaseNonce = reader.ReadBytes(reader.ReadInt32()),
                PlaintextSizeBytes = reader.ReadInt64(),
                CiphertextSizeBytes = reader.ReadInt64(),
                MimeType = reader.ReadString(),
                ExpiresAtUtc = DateTimeOffset.FromUnixTimeSeconds(reader.ReadInt64()),
                StorageMode = (BlobStorageMode)reader.ReadInt32(),
                RelayEndpointUri = reader.ReadString() is { Length: > 0 } uri ? uri : null
            };
            var width = reader.ReadInt32();
            var height = reader.ReadInt32();
            return DomainResult<BlobReference>.Success(reference with
            {
                Width = width >= 0 ? width : null,
                Height = height >= 0 ? height : null
            });
        }
        catch (Exception ex)
        {
            return DomainResult<BlobReference>.Failure(
                new DomainError("AVATAR_REFERENCE_DECODE_FAILED", ex.Message));
        }
    }
}

/// <summary>
/// In-memory <see cref="IChannelRelayResolver"/> — records registered channel→relay
/// bindings so tests can assert the group avatar upload was pinned to the group relay.
/// </summary>
public sealed class FakeChannelRelayResolver : IChannelRelayResolver
{
    private readonly Dictionary<ChannelId, RelayEndpoint> _registrations = [];

    public IReadOnlyDictionary<ChannelId, RelayEndpoint> Registrations => _registrations;

    public void RegisterRelayForChannel(ChannelId channelId, RelayEndpoint relayEndpoint)
    {
        _registrations[channelId] = relayEndpoint;
    }

    public ValueTask<RelayEndpoint?> ResolveRelayForChannelAsync(ChannelId channelId, CancellationToken ct = default)
    {
        return ValueTask.FromResult(_registrations.TryGetValue(channelId, out var endpoint) ? endpoint : (RelayEndpoint?)null);
    }
}
