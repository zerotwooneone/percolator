namespace Percolator.Infrastructure.Tests.Serialization;

using System;
using System.IO;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Application.Ingress;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Serialization;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

[TestFixture]
public class PendingHandshakeEnvelopeSerializerTests
{
    private static readonly PublicIdentityId RecipientId = PublicIdentityId.New();
    private static readonly PublicIdentityId SenderId = PublicIdentityId.New();
    private static readonly PublicIdentityId TestRelayIdentityId = PublicIdentityId.New();

    private static InboundHandshakeEnvelope CreateEnvelope(
        RelayEndpoint? relayEndpoint = null,
        ChannelId? groupChannelId = null,
        DeviceId? recipientDeviceId = null,
        IdentityKey? senderCertificateIdentityKey = null,
        byte contentHint = 0,
        byte messageType = 0,
        uint? oneTimePreKeyId = 42,
        PublicIdentityId? relayIdentityId = null)
    {
        byte[] identityKeyBytes = new byte[32];
        Array.Fill(identityKeyBytes, (byte)0x11);
        byte[] ephemeralKeyBytes = new byte[32];
        Array.Fill(ephemeralKeyBytes, (byte)0x22);
        byte[] pqKemBytes = new byte[1569];
        Array.Fill(pqKemBytes, (byte)0x33);
        byte[] payload = "quarantined-payload"u8.ToArray();

        return new InboundHandshakeEnvelope(
            RecipientId,
            SenderId,
            new DeviceId(2),
            IdentityKey.FromSpan(identityKeyBytes),
            DhPublicKey.FromSpan(ephemeralKeyBytes),
            SignedPreKeyId: 7,
            OneTimePreKeyId: oneTimePreKeyId,
            PqPreKeyId: new PqPreKeyId(3),
            PqKemCiphertext: PqKemCiphertextBytes.FromSpan(pqKemBytes),
            EncryptedPayload: payload,
            ReceivedAtUtc: new DateTimeOffset(2026, 12, 24, 10, 30, 15, 123, TimeSpan.Zero),
            SenderRegistrationId: new RegistrationId(1u),
            GroupChannelId: groupChannelId)
        {
            RelayEndpoint = relayEndpoint,
            RecipientDeviceId = recipientDeviceId,
            SenderCertificateIdentityKey = senderCertificateIdentityKey,
            ContentHint = contentHint,
            MessageType = messageType,
            RelayIdentityId = relayIdentityId ?? TestRelayIdentityId
        };
    }

    [Test]
    public void RoundTrip_PreservesHandshakeCryptoAndTimestamp()
    {
        var envelope = CreateEnvelope();
        var bytes = PendingHandshakeEnvelopeSerializer.Serialize(envelope);

        var restored = PendingHandshakeEnvelopeSerializer.Deserialize(RecipientId, SenderId, bytes);

        restored.RecipientIdentityId.Should().Be(RecipientId);
        restored.SenderIdentityId.Should().Be(SenderId);
        restored.SenderDeviceId.Should().Be(envelope.SenderDeviceId);
        restored.SenderIdentityKey.Span.SequenceEqual(envelope.SenderIdentityKey.Span).Should().BeTrue();
        restored.SenderEphemeralKey.Span.SequenceEqual(envelope.SenderEphemeralKey.Span).Should().BeTrue();
        restored.SignedPreKeyId.Should().Be(envelope.SignedPreKeyId);
        restored.OneTimePreKeyId.Should().Be(envelope.OneTimePreKeyId);
        restored.PqPreKeyId.Should().Be(envelope.PqPreKeyId);
        restored.PqKemCiphertext.Span.SequenceEqual(envelope.PqKemCiphertext.Span).Should().BeTrue();
        restored.EncryptedPayload.ToArray().Should().BeEquivalentTo(envelope.EncryptedPayload.ToArray());
        restored.ReceivedAtUtc.Should().Be(envelope.ReceivedAtUtc);
    }

    [Test]
    public void RoundTrip_PreservesAllEnvelopeMetadata()
    {
        // The legacy BinaryWriter blob silently dropped all six metadata fields;
        // the protobuf storage must round-trip every one of them.
        byte[] certKeyBytes = new byte[32];
        Array.Fill(certKeyBytes, (byte)0x44);
        var groupChannelId = ChannelId.New();
        var relayEndpoint = RelayEndpoint.Parse("percolator://relay.example.test:5001");

        var envelope = CreateEnvelope(
            relayEndpoint: relayEndpoint,
            groupChannelId: groupChannelId,
            recipientDeviceId: new DeviceId(5),
            senderCertificateIdentityKey: IdentityKey.FromSpan(certKeyBytes),
            contentHint: 2,
            messageType: 3);

        var restored = PendingHandshakeEnvelopeSerializer.Deserialize(
            RecipientId, SenderId, PendingHandshakeEnvelopeSerializer.Serialize(envelope));

        restored.RelayEndpoint.Should().Be(relayEndpoint);
        restored.GroupChannelId.Should().Be(groupChannelId);
        restored.ChannelId.Should().Be(groupChannelId);
        restored.RecipientDeviceId.Should().Be(new DeviceId(5));
        restored.SenderCertificateIdentityKey.Should().NotBeNull();
        restored.SenderCertificateIdentityKey!.Span.SequenceEqual(certKeyBytes).Should().BeTrue();
        restored.ContentHint.Should().Be((byte)2);
        restored.MessageType.Should().Be((byte)3);
        restored.RelayIdentityId.Should().Be(TestRelayIdentityId);
    }

    [Test]
    public void Serialize_MissingRelayIdentityId_ThrowsInvalidData()
    {
        var envelope = CreateEnvelope() with { RelayIdentityId = null };

        var act = () => PendingHandshakeEnvelopeSerializer.Serialize(envelope);

        act.Should().Throw<InvalidDataException>();
    }

    [Test]
    public void RoundTrip_AbsentOptionalMetadata_PreservesNulls()
    {
        var envelope = CreateEnvelope(
            relayEndpoint: null,
            groupChannelId: null,
            recipientDeviceId: null,
            senderCertificateIdentityKey: null,
            contentHint: 0,
            messageType: 0,
            oneTimePreKeyId: null);

        var restored = PendingHandshakeEnvelopeSerializer.Deserialize(
            RecipientId, SenderId, PendingHandshakeEnvelopeSerializer.Serialize(envelope));

        restored.RelayEndpoint.Should().BeNull();
        restored.GroupChannelId.Should().BeNull();
        restored.RecipientDeviceId.Should().BeNull();
        restored.SenderCertificateIdentityKey.Should().BeNull();
        restored.OneTimePreKeyId.Should().BeNull();
        restored.ContentHint.Should().Be((byte)0);
        restored.MessageType.Should().Be((byte)0);
    }

    [Test]
    public void RoundTrip_EmptyEncryptedPayload_IsPreserved()
    {
        var envelope = CreateEnvelope();
        envelope = new InboundHandshakeEnvelope(
            envelope.RecipientIdentityId,
            envelope.SenderIdentityId,
            envelope.SenderDeviceId,
            envelope.SenderIdentityKey,
            envelope.SenderEphemeralKey,
            envelope.SignedPreKeyId,
            envelope.OneTimePreKeyId,
            envelope.PqPreKeyId,
            envelope.PqKemCiphertext,
            ReadOnlyMemory<byte>.Empty,
            envelope.ReceivedAtUtc,
            envelope.SenderRegistrationId,
            envelope.GroupChannelId)
        {
            RelayIdentityId = envelope.RelayIdentityId
        };

        var restored = PendingHandshakeEnvelopeSerializer.Deserialize(
            RecipientId, SenderId, PendingHandshakeEnvelopeSerializer.Serialize(envelope));

        restored.EncryptedPayload.Length.Should().Be(0);
    }
}
