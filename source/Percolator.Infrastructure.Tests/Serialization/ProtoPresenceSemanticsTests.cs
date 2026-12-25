namespace Percolator.Infrastructure.Tests.Serialization;

using System.IO;
using FluentAssertions;
using Google.Protobuf;
using NUnit.Framework;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Serialization;
using Percolator.Infrastructure.Serialization.GroupWire;
using GroupChangeActions = Percolator.Infrastructure.Serialization.GroupWire.GroupChangeActions;

/// <summary>
/// INT-REF-04G / DEC-PROTO-PRESENCE-BOUNDARY: proto3 'optional' presence must
/// distinguish absent from zero/empty, required-field validators must fail
/// closed, and parsers must tolerate unknown fields for forward compatibility.
/// </summary>
[TestFixture]
public class ProtoPresenceSemanticsTests
{
    // ---- absent -> no presence (not a zero sentinel) ----

    [Test]
    public void OptionalFields_WhenUnset_ReportNoPresence()
    {
        new FetchPreKeyBundleAnonymousRequestProto().HasDeviceId.Should().BeFalse();
        new EnqueueMailboxRequestProto().HasEphemeral.Should().BeFalse();
        new EnqueueMailboxRequestProto().HasUrgent.Should().BeFalse();
        new SendMultiRecipientMessageResponseProto().HasErrorMessage.Should().BeFalse();
        new FetchPreKeyBundleRequestProto().HasTargetDeviceId.Should().BeFalse();
        new RegisterMailboxRequest().HasExistingDrainToken.Should().BeFalse();
        new BlindBlobChunkProto().HasUploadToken.Should().BeFalse();
        new BlindBlobChunkProto().HasBlobId.Should().BeFalse();
        new AuthResultProto().HasReason.Should().BeFalse();
        new MailboxStreamServerMessage().HasQueueEmpty.Should().BeFalse();
        new GetPreKeyStatusResponse().HasSignedPrekeyId.Should().BeFalse();
        new DecryptionErrorReceiptProto().HasChannelId.Should().BeFalse();
        new DecryptionErrorReceiptProto().HasContentHint.Should().BeFalse();
        new PipeChunkProto().HasRendezvousToken.Should().BeFalse();
        new PipeChunkProto().HasRelayTransferCredential.Should().BeFalse();
        new GroupChangeActions().HasNewRole.Should().BeFalse();
        new GroupChangeActions().HasTargetUuidCiphertext.Should().BeFalse();
    }

    [Test]
    public void OptionalFields_WhenSet_ReportPresence()
    {
        new FetchPreKeyBundleAnonymousRequestProto { DeviceId = 7 }.HasDeviceId.Should().BeTrue();
        new FetchPreKeyBundleRequestProto { TargetDeviceId = 3 }.HasTargetDeviceId.Should().BeTrue();
        new BlindBlobChunkProto { UploadToken = ByteString.CopyFrom(new byte[32]) }.HasUploadToken.Should().BeTrue();
        new GroupChangeActions { NewRole = 2 }.HasNewRole.Should().BeTrue();
    }

    [Test]
    public void OptionalFields_Unset_NotSerializedOnWire()
    {
        var proto = new FetchPreKeyBundleAnonymousRequestProto
        {
            TargetIdentityId = ByteString.CopyFrom(new byte[16])
        };

        var parsed = FetchPreKeyBundleAnonymousRequestProto.Parser.ParseFrom(proto.ToByteArray());
        parsed.HasDeviceId.Should().BeFalse("absent must not round-trip into a device-0 sentinel");
        parsed.DeviceId.Should().Be(0u, "getter still yields proto3 default when absent");
    }

    // ---- empty-vs-absent distinction ----

    [Test]
    public void OptionalBytes_SetToEmpty_IsStillPresent()
    {
        var proto = new BlindBlobChunkProto { UploadToken = ByteString.Empty };

        proto.HasUploadToken.Should().BeTrue("explicitly-written empty differs from never-sent");
        BlindBlobChunkProto.Parser.ParseFrom(proto.ToByteArray()).HasUploadToken.Should().BeTrue();
    }

    [Test]
    public void OptionalScalar_SetToZero_IsStillPresent()
    {
        var proto = new FetchPreKeyBundleRequestProto { TargetDeviceId = 0 };

        proto.HasTargetDeviceId.Should().BeTrue("an explicit 0 wire value differs from absent");
    }

    // ---- unknown-field tolerance (forward compatibility) ----

    [Test]
    public void Parse_WithUnknownFields_IgnoresThemAndKeepsKnownFields()
    {
        var original = new EnqueueMailboxRequestProto
        {
            TargetIdentityId = ByteString.CopyFrom(new byte[16]),
            EnvelopeType = 2u,
            Ephemeral = true
        };

        byte[] wire;
        using (var ms = new MemoryStream())
        {
            original.WriteTo(ms);
            var output = new CodedOutputStream(ms);
            output.WriteTag(50, WireFormat.WireType.Varint); // hypothetical future field
            output.WriteUInt64(0xDEADBEEF);
            output.WriteTag(51, WireFormat.WireType.LengthDelimited);
            output.WriteBytes(ByteString.CopyFrom(new byte[] { 1, 2, 3 }));
            output.Flush();
            wire = ms.ToArray();
        }

        var parsed = EnqueueMailboxRequestProto.Parser.ParseFrom(wire);

        parsed.TargetIdentityId.Length.Should().Be(16);
        parsed.EnvelopeType.Should().Be(2u);
        parsed.HasEphemeral.Should().BeTrue();
        parsed.Ephemeral.Should().BeTrue();
    }

    // ---- missing required -> fail closed (storage deserializers) ----

    [Test]
    public void PendingHandshakeDeserialize_MissingRequiredField_Throws()
    {
        var proto = new PendingHandshakeEnvelopeProto
        {
            // SenderDeviceId deliberately absent -> 0
            SenderIdentityKey = ByteString.CopyFrom(new byte[32]),
            SenderEphemeralKey = ByteString.CopyFrom(new byte[32]),
            SignedPreKeyId = 1u,
            PqPreKeyId = 2u,
            PqKemCiphertext = ByteString.CopyFrom(new byte[8]),
            EncryptedPayload = ByteString.CopyFrom(new byte[8]),
            ReceivedAtUnixMs = 1,
            RelayIdentityId = ByteString.CopyFrom(new byte[16])
        };

        var act = () => PendingHandshakeEnvelopeSerializer.Deserialize(
            Domain.Identities.PublicIdentityId.New(),
            Domain.Identities.PublicIdentityId.New(),
            proto.ToByteArray());

        act.Should().Throw<InvalidDataException>()
            .WithMessage("*required field*");
    }

    [Test]
    public void OutboxCachedPayloadsDeserialize_ZeroDeviceId_Throws()
    {
        var proto = new CachedDevicePayloadsProto();
        proto.Payloads.Add(new CachedDevicePayload
        {
            DeviceId = 0, // required, never 0
            RegistrationId = 1,
            WireBytes = ByteString.CopyFrom(new byte[] { 1 })
        });

        var act = () => OutboxCachedPayloadsStorageSerializer.Deserialize(proto.ToByteArray());

        act.Should().Throw<InvalidDataException>()
            .WithMessage("*device_id*");
    }

}
