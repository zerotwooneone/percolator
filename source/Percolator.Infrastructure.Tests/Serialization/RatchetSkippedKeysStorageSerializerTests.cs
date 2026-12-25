namespace Percolator.Infrastructure.Tests.Serialization;

using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Serialization;

[TestFixture]
public class RatchetSkippedKeysStorageSerializerTests
{
    [Test]
    public void Serialize_Empty_ReturnsNull()
    {
        RatchetSkippedKeysStorageSerializer.Serialize(new Dictionary<uint, byte[]>()).Should().BeNull();
    }

    [Test]
    public void Deserialize_NullOrEmpty_ReturnsNull()
    {
        RatchetSkippedKeysStorageSerializer.Deserialize(null).Should().BeNull();
        RatchetSkippedKeysStorageSerializer.Deserialize(Array.Empty<byte>()).Should().BeNull();
    }

    [Test]
    public void RoundTrip_PreservesAllCountersAndKeys()
    {
        var skippedKeys = new Dictionary<uint, byte[]>
        {
            [0] = Enumerable.Repeat((byte)0xA1, 32).ToArray(),
            [5] = Enumerable.Repeat((byte)0xB2, 32).ToArray(),
            [uint.MaxValue] = Enumerable.Repeat((byte)0xC3, 32).ToArray()
        };

        var blob = RatchetSkippedKeysStorageSerializer.Serialize(skippedKeys);
        blob.Should().NotBeNull();

        var restored = RatchetSkippedKeysStorageSerializer.Deserialize(blob);

        restored.Should().NotBeNull();
        restored!.Should().HaveCount(skippedKeys.Count);
        foreach (var (counter, keyBytes) in skippedKeys)
        {
            var pair = restored.Single(p => p.Key == counter);
            pair.Value.Span.SequenceEqual(keyBytes).Should().BeTrue();
        }
    }

    [Test]
    public void Deserialize_CorruptBlob_Throws()
    {
        var act = () => RatchetSkippedKeysStorageSerializer.Deserialize(new byte[] { 0xFF, 0xFF, 0xFF });

        act.Should().Throw<Exception>("a corrupt storage blob must fail closed, not silently drop skipped keys");
    }
}
