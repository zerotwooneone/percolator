namespace Percolator.Infrastructure.Tests.Serialization;

using System;
using System.Collections.Generic;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Serialization;

[TestFixture]
public class OutboxCachedPayloadsStorageSerializerTests
{
    [Test]
    public void Serialize_Empty_ReturnsNull()
    {
        OutboxCachedPayloadsStorageSerializer
            .Serialize(new Dictionary<DeviceId, (RegistrationId, ReadOnlyMemory<byte>)>())
            .Should().BeNull();
    }

    [Test]
    public void Deserialize_NullOrEmpty_ReturnsNull()
    {
        OutboxCachedPayloadsStorageSerializer.Deserialize(null).Should().BeNull();
        OutboxCachedPayloadsStorageSerializer.Deserialize(Array.Empty<byte>()).Should().BeNull();
    }

    [Test]
    public void RoundTrip_PreservesAllDevicesRegistrationsAndWireBytes()
    {
        var cached = new Dictionary<DeviceId, (RegistrationId RegistrationId, ReadOnlyMemory<byte> WireBytes)>
        {
            [new DeviceId(1)] = (new RegistrationId(100), new byte[] { 0x01, 0x02, 0x03 }),
            [new DeviceId(2)] = (new RegistrationId(16383), new byte[] { 0xAA, 0xBB }),
            [new DeviceId(0xFFFFFFFF)] = (new RegistrationId(1), Array.Empty<byte>())
        };

        var blob = OutboxCachedPayloadsStorageSerializer.Serialize(cached);
        blob.Should().NotBeNull();

        var restored = OutboxCachedPayloadsStorageSerializer.Deserialize(blob);

        restored.Should().NotBeNull();
        restored!.Should().HaveCount(cached.Count);
        foreach (var (deviceId, expected) in cached)
        {
            restored.Should().ContainKey(deviceId);
            restored[deviceId].RegistrationId.Should().Be(expected.RegistrationId);
            restored[deviceId].WireBytes.ToArray().Should().Equal(expected.WireBytes.ToArray());
        }
    }

    [Test]
    public void Deserialize_CorruptBlob_Throws()
    {
        var act = () => OutboxCachedPayloadsStorageSerializer.Deserialize(new byte[] { 0xFF, 0xFF, 0xFF });

        act.Should().Throw<Exception>("a corrupt storage blob must fail closed, not silently drop cached device payloads");
    }
}
