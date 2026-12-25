using Google.Protobuf;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Protos;

namespace Percolator.Infrastructure.Serialization;

/// <summary>
/// Storage-only protobuf serializer for the cached per-device payload blob on
/// <c>OpsOutboxJobEntity.CachedDeviceEnvelopesBlob</c>. Replaces the legacy
/// hand-rolled big-endian layout (count + repeated deviceId/regId/len/wire), which
/// was schema-fragile and could silently decode unrelated bytes to an empty map.
/// Proto3 field numbers make evolution additive and forward tolerant.
/// </summary>
internal static class OutboxCachedPayloadsStorageSerializer
{
    public static byte[]? Serialize(
        IReadOnlyDictionary<DeviceId, (RegistrationId RegistrationId, ReadOnlyMemory<byte> WireBytes)> cached)
    {
        if (cached.Count == 0)
        {
            return null;
        }

        var proto = new CachedDevicePayloadsProto();
        foreach (var (deviceId, (registrationId, wireBytes)) in cached)
        {
            proto.Payloads.Add(new CachedDevicePayload
            {
                DeviceId = deviceId.Value,
                RegistrationId = registrationId.Value,
                WireBytes = ByteString.CopyFrom(wireBytes.Span)
            });
        }

        return proto.ToByteArray();
    }

    public static Dictionary<DeviceId, (RegistrationId RegistrationId, ReadOnlyMemory<byte> WireBytes)>? Deserialize(
        byte[]? blob)
    {
        if (blob == null || blob.Length == 0)
        {
            return null;
        }

        var proto = CachedDevicePayloadsProto.Parser.ParseFrom(blob);
        if (proto.Payloads.Count == 0)
        {
            return null;
        }

        var result = new Dictionary<DeviceId, (RegistrationId, ReadOnlyMemory<byte>)>(proto.Payloads.Count);
        foreach (var entry in proto.Payloads)
        {
            if (entry.DeviceId == 0)
            {
                throw new InvalidDataException(
                    "CachedDevicePayload is missing the required device_id field.");
            }

            if (entry.RegistrationId is not (>= 1 and <= 16383))
            {
                throw new InvalidDataException(
                    $"CachedDevicePayload registration_id {entry.RegistrationId} is outside the valid range 1..16383.");
            }

            result[new DeviceId(entry.DeviceId)] =
                (new RegistrationId(entry.RegistrationId),
                 entry.WireBytes.ToByteArray());
        }

        return result;
    }
}
