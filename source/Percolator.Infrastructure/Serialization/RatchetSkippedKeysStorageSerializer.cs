using Google.Protobuf;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;

namespace Percolator.Infrastructure.Serialization;

/// <summary>
/// Storage-only protobuf serializer for the skipped-message-keys blob on
/// <c>VaultRatchetSessionEntity.RatchetStateBlob</c>. Replaces the legacy
/// hand-rolled BinaryWriter layout (count + repeated counter/len/key), which was
/// schema-fragile: fixed field order and no optionality meant any change silently
/// corrupted or orphaned persisted rows. Proto3 field numbers make evolution additive.
/// </summary>
internal static class RatchetSkippedKeysStorageSerializer
{
    public static byte[]? Serialize(IReadOnlyDictionary<uint, byte[]> skippedKeys)
    {
        if (skippedKeys.Count == 0)
        {
            return null;
        }

        var proto = new SkippedMessageKeysProto();
        foreach (var (counter, keyBytes) in skippedKeys)
        {
            proto.Keys.Add(new SkippedMessageKey
            {
                Counter = counter,
                Key = ByteString.CopyFrom(keyBytes)
            });
        }

        return proto.ToByteArray();
    }

    public static List<KeyValuePair<uint, MessageKey>>? Deserialize(byte[]? blob)
    {
        if (blob == null || blob.Length == 0)
        {
            return null;
        }

        var proto = SkippedMessageKeysProto.Parser.ParseFrom(blob);
        if (proto.Keys.Count == 0)
        {
            return null;
        }

        var list = new List<KeyValuePair<uint, MessageKey>>(proto.Keys.Count);
        foreach (var entry in proto.Keys)
        {
            list.Add(new KeyValuePair<uint, MessageKey>(entry.Counter, MessageKey.FromSpan(entry.Key.Span)));
        }

        return list;
    }
}
