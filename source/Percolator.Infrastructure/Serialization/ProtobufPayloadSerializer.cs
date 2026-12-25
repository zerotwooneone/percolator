using System.Buffers;
using Google.Protobuf;
using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Apps.Chat.Features.Media;

using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Apps.Chat.Features.Reactions;
using Percolator.Apps.FileTransfer.Domain.Common;
using Percolator.Apps.FileTransfer.Domain.ManifestManagement;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure2.Protos;

using Percolator.PluginSdk;
using Percolator.PluginSdk.Profiles;

namespace Percolator.Infrastructure.Serialization;

public sealed class ProtobufPayloadSerializer : IPayloadSerializer
{
    private const int Sha256ByteLength = 32;

    public void Serialize<T>(T payload, IBufferWriter<byte> writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        IMessage message = ToProtoMessage(payload);
        message.WriteTo(writer);
    }

    public ReadOnlyMemory<byte> Serialize<T>(T payload)
    {
        IMessage message = ToProtoMessage(payload);
        return message.ToByteArray();
    }

    public DomainResult<T> Deserialize<T>(ReadOnlyMemory<byte> data)
    {
        if (data.IsEmpty)
        {
            return DomainResult<T>.Failure(new DomainError("Serialization.EmptyPayload", "Cannot deserialize empty payload."));
        }

        try
        {
            object result = typeof(T) switch
            {
                Type t when t == typeof(TransferManifest) => FromManifestProto(TransferManifestProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(FileTransferOfferPayload) => FromOfferProto(FileTransferOfferProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(FileTransferAcceptPayload) => FromAcceptProto(FileTransferAcceptProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(FileTransferCancelPayload) => FromCancelProto(FileTransferCancelProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(FileTransferPeerJoinPayload) => FromPeerJoinProto(FileTransferPeerJoinProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(FileTransferIceSignalPayload) => FromIceSignalProto(FileTransferIceSignalProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(ChatPayloadEnvelopeDto) => FromEnvelopeProto(ChatPayloadEnvelopeProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(ChatMessageDto) => FromChatMessageProto(ChatMessageProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(MessageEditDto) => FromEditProto(MessageEditProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(MessageTombstoneDto) => FromTombstoneProto(MessageTombstoneProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(ReactionUpdateDto) => FromReactionProto(ReactionUpdateProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(ReadReceiptDto) => FromReadReceiptProto(ReadReceiptProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(DeliveryReceiptDto) => FromDeliveryReceiptProto(DeliveryReceiptProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(SystemNoticeDto) => FromNoticeProto(SystemNoticeProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(GroupInvitationDto) => FromInviteProto(GroupInvitationProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(GroupInvitationResponseDto) => FromInviteResponseProto(GroupInvitationResponseProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(GroupChangeDto) => FromGroupChangeNotificationProto(GroupChangeNotificationProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(ProfileCapabilityDto) => FromProfileCapabilityProto(ProfileCapabilityProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(IntroductionConsentRequestDto) => FromIntroductionConsentRequestProto(PeerIntroductionConsentRequestProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(IntroductionConsentResponseDto) => FromIntroductionConsentResponseProto(PeerIntroductionConsentResponseProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(PeerIntroductionCardDto) => FromPeerIntroductionCardProto(PeerIntroductionCardProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(PeerInvitationWireDto) => FromPeerInvitationProto(PeerInvitationProto.Parser.ParseFrom(data.Span)),
                Type t when t == typeof(ExpirationTimerUpdateDto) => FromExpirationTimerUpdateProto(ExpirationTimerUpdateProto.Parser.ParseFrom(data.Span)),
                _ => throw new NotSupportedException($"Payload type '{typeof(T).FullName}' is not registered in ProtobufPayloadSerializer.")


            };

            return DomainResult<T>.Success((T)result);
        }
        catch (Exception ex)
        {
            return DomainResult<T>.Failure(new DomainError("Serialization.DeserializationFailed", ex.Message));
        }
    }

    private static IMessage ToProtoMessage<T>(T payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        return payload switch
        {
            TransferManifest manifest => ToManifestProto(manifest),
            FileTransferOfferPayload offer => ToOfferProto(offer),
            FileTransferAcceptPayload accept => ToAcceptProto(accept),
            FileTransferCancelPayload cancel => ToCancelProto(cancel),
            FileTransferPeerJoinPayload peerJoin => ToPeerJoinProto(peerJoin),
            FileTransferIceSignalPayload iceSignal => ToIceSignalProto(iceSignal),
            ChatPayloadEnvelopeDto envelope => ToEnvelopeProto(envelope),
            ChatMessageDto msg => ToChatMessageProto(msg),
            MessageEditDto edit => ToEditProto(edit),
            MessageTombstoneDto tomb => ToTombstoneProto(tomb),
            ReactionUpdateDto rx => ToReactionProto(rx),
            ReadReceiptDto rr => ToReadReceiptProto(rr),
            DeliveryReceiptDto dr => ToDeliveryReceiptProto(dr),
            SystemNoticeDto notice => ToNoticeProto(notice),
            GroupInvitationDto invite => ToInviteProto(invite),
            GroupInvitationResponseDto inviteResp => ToInviteResponseProto(inviteResp),
            GroupChangeDto groupChange => ToGroupChangeNotificationProto(groupChange),
            ProfileCapabilityDto profCap => ToProfileCapabilityProto(profCap),
            IntroductionConsentRequestDto introReq => ToIntroductionConsentRequestProto(introReq),
            IntroductionConsentResponseDto introResp => ToIntroductionConsentResponseProto(introResp),
            PeerIntroductionCardDto introCard => ToPeerIntroductionCardProto(introCard),
            PeerInvitationWireDto peerInv => ToPeerInvitationProto(peerInv),
            ExpirationTimerUpdateDto timerUpdate => ToExpirationTimerUpdateProto(timerUpdate),
            _ => throw new NotSupportedException($"Payload type '{typeof(T).FullName}' is not registered in ProtobufPayloadSerializer.")


        };
    }

    private static ExpirationTimerUpdateProto ToExpirationTimerUpdateProto(ExpirationTimerUpdateDto dto)
    {
        var proto = new ExpirationTimerUpdateProto
        {
            ChannelId = ByteString.CopyFrom(dto.ChannelId.ToByteArray()),
            TimestampUnixMs = dto.TimestampUnixMs
        };
        if (dto.TimerSeconds.HasValue)
        {
            proto.TimerSeconds = dto.TimerSeconds.Value;
        }
        return proto;
    }

    private static ExpirationTimerUpdateDto FromExpirationTimerUpdateProto(ExpirationTimerUpdateProto proto)
    {
        return new ExpirationTimerUpdateDto(
            ChannelId.FromBytes(proto.ChannelId.Span),
            proto.HasTimerSeconds ? proto.TimerSeconds : null,
            proto.TimestampUnixMs);
    }

    private static TransferManifestProto ToManifestProto(TransferManifest manifest)
    {
        byte[] concatenatedLeaves = new byte[manifest.MerkleTree.Leaves.Count * Sha256ByteLength];
        for (int i = 0; i < manifest.MerkleTree.Leaves.Count; i++)
        {
            manifest.MerkleTree.Leaves[i].Span.CopyTo(concatenatedLeaves.AsSpan(i * Sha256ByteLength, Sha256ByteLength));
        }

        TransferManifestProto proto = new()
        {
            ManifestId = ByteString.CopyFrom(manifest.ManifestId.ToByteArray()),
            RootName = manifest.RootName.Value,
            TotalSizeBytes = manifest.TotalSize.Bytes,
            ChunkSizeBytes = manifest.ChunkSize.Bytes,
            MerkleRoot = ByteString.CopyFrom(manifest.MerkleTree.Root.Span),
            ConcatenatedLeaves = ByteString.CopyFrom(concatenatedLeaves)
        };

        foreach (FileEntry file in manifest.Files)
        {
            proto.Files.Add(new FileEntryProto
            {
                Index = file.Index.Value,
                RelativePath = file.RelativePath.Value,
                FileSizeBytes = file.FileSize.Bytes,
                StartOffset = file.StartOffset.Offset,
                LastModifiedUnixSeconds = file.LastModifiedUtc.UnixSeconds
            });
        }

        return proto;
    }

    private static TransferManifest FromManifestProto(TransferManifestProto proto)
    {
        TransferSessionId manifestId = TransferSessionId.FromBytes(proto.ManifestId.Span);
        RootBundleName rootName = RootBundleName.Parse(proto.RootName);
        ChunkSizeBytes chunkSize = ChunkSizeBytes.FromBytes(proto.ChunkSizeBytes);
        MerkleRoot merkleRoot = MerkleRoot.FromSpan(proto.MerkleRoot.Span);

        ReadOnlySpan<byte> leavesSpan = proto.ConcatenatedLeaves.Span;
        if (leavesSpan.Length == 0 || leavesSpan.Length % Sha256ByteLength != 0)
            throw new InvalidOperationException("Manifest concatenated leaves byte length must be a positive multiple of 32.");

        int leafCount = leavesSpan.Length / Sha256ByteLength;
        List<ChunkHash> leaves = new(leafCount);
        for (int i = 0; i < leafCount; i++)
        {
            leaves.Add(ChunkHash.FromSpan(leavesSpan.Slice(i * Sha256ByteLength, Sha256ByteLength)));
        }

        MerkleTreeIndex merkleTree = MerkleTreeIndex.Create(merkleRoot, leaves);

        List<FileEntry> files = new(proto.Files.Count);
        foreach (FileEntryProto f in proto.Files)
        {
            files.Add(new FileEntry(
                FileIndex.FromInt(f.Index),
                SanitizedRelativePath.Parse(f.RelativePath),
                FileSizeBytes.FromBytes(f.FileSizeBytes),
                BundleByteOffset.FromOffset(f.StartOffset),
                FileLastModifiedUtc.FromUnixSeconds(f.LastModifiedUnixSeconds)));
        }

        return TransferManifest.Create(manifestId, rootName, chunkSize, merkleTree, files);
    }

    private static FileTransferOfferProto ToOfferProto(FileTransferOfferPayload offer)
    {
        ManifestDistributionProto distProto = new()
        {
            Kind = (uint)offer.Manifest.Kind
        };

        if (offer.Manifest.Kind == ManifestDistributionKind.Inline && offer.Manifest.InlineData != null)
        {
            distProto.InlineManifestData = ByteString.CopyFrom(offer.Manifest.InlineData.Span);
        }
        else if (offer.Manifest.Kind == ManifestDistributionKind.RemoteBlob && offer.Manifest.BlobDescriptor != null)
        {
            var blobProto = new ManifestBlobDescriptorProto
            {
                BlobId = offer.Manifest.BlobDescriptor.BlobId.HexDigest,
                CiphertextSha256 = ByteString.CopyFrom(offer.Manifest.BlobDescriptor.CiphertextSha256.Span),
                PlaintextSizeBytes = offer.Manifest.BlobDescriptor.PlaintextSizeBytes.Bytes,
                RelayEndpointUri = offer.Manifest.BlobDescriptor.RelayEndpointUri.Value
            };
            if (offer.Manifest.BlobDescriptor.BlobEncryptionKey != null)
            {
                blobProto.BlobEncryptionKey = ByteString.CopyFrom(offer.Manifest.BlobDescriptor.BlobEncryptionKey);
            }
            if (offer.Manifest.BlobDescriptor.BlobBaseNonce != null)
            {
                blobProto.BlobBaseNonce = ByteString.CopyFrom(offer.Manifest.BlobDescriptor.BlobBaseNonce);
            }
            distProto.RemoteBlob = blobProto;
        }

        FileTransferOfferProto proto = new()
        {
            TransferSessionId = ByteString.CopyFrom(offer.TransferSessionId.ToByteArray()),
            Summary = new TransferBundleSummaryProto
            {
                RootName = offer.Summary.RootName.Value,
                TotalSizeBytes = offer.Summary.TotalSize.Bytes,
                TotalFiles = offer.Summary.TotalFiles.Count,
                ChunkSizeBytes = offer.Summary.ChunkSizeBytes.Bytes,
                TotalChunks = offer.Summary.TotalChunks.Count,
                MerkleRoot = ByteString.CopyFrom(offer.Summary.MerkleRoot.Span)
            },
            Manifest = distProto,
            SwarmRendezvousId = ByteString.CopyFrom(offer.SwarmRendezvousId.Span),
            StreamAuthToken = ByteString.CopyFrom(offer.StreamAuthToken.Span)
        };

        if (offer.RelayRendezvous != null)
        {
            proto.RelayRendezvous = new RelayRendezvousDescriptorProto
            {
                EndpointUri = offer.RelayRendezvous.EndpointUri.Value,
                Token = ByteString.CopyFrom(offer.RelayRendezvous.Token.Span)
            };
        }

        foreach (DirectEndpointCandidate candidate in offer.DirectCandidates)
        {
            proto.DirectCandidates.Add(new DirectEndpointCandidateProto
            {
                Host = candidate.Host.Value,
                Port = candidate.Port.Value,
                Kind = (uint)candidate.Kind
            });
        }

        if (offer.SenderCertSha256 != null)
        {
            proto.SenderCertSha256 = ByteString.CopyFrom(offer.SenderCertSha256.Span);
        }

        proto.IsGroupTransfer = offer.IsGroupTransfer;

        return proto;
    }

    private static FileTransferOfferPayload FromOfferProto(FileTransferOfferProto proto)
    {
        TransferSessionId sessionId = TransferSessionId.FromBytes(proto.TransferSessionId.Span);

        TransferBundleSummary summary = TransferBundleSummary.Create(
            RootBundleName.Parse(proto.Summary.RootName),
            TotalBundleBytes.FromBytes(proto.Summary.TotalSizeBytes),
            FileCount.FromInt(proto.Summary.TotalFiles),
            ChunkSizeBytes.FromBytes(proto.Summary.ChunkSizeBytes),
            ChunkCount.FromInt(proto.Summary.TotalChunks),
            MerkleRoot.FromSpan(proto.Summary.MerkleRoot.Span));

        ManifestDistributionKind kind = (ManifestDistributionKind)proto.Manifest.Kind;
        ManifestDistribution manifestDist = kind switch
        {
            ManifestDistributionKind.Inline => ManifestDistribution.FromInline(
                InlineManifestData.FromSpan(proto.Manifest.InlineManifestData.Span)),
            ManifestDistributionKind.RemoteBlob => ManifestDistribution.FromBlob(new ManifestBlobDescriptor(
                new BlobId(proto.Manifest.RemoteBlob.BlobId),
                ChunkHash.FromSpan(proto.Manifest.RemoteBlob.CiphertextSha256.Span),
                TotalBundleBytes.FromBytes(proto.Manifest.RemoteBlob.PlaintextSizeBytes),
                RelayPipeEndpointUri.Parse(proto.Manifest.RemoteBlob.RelayEndpointUri),
                proto.Manifest.RemoteBlob.HasBlobEncryptionKey ? proto.Manifest.RemoteBlob.BlobEncryptionKey.ToByteArray() : null,
                proto.Manifest.RemoteBlob.HasBlobBaseNonce ? proto.Manifest.RemoteBlob.BlobBaseNonce.ToByteArray() : null)),
            _ => throw new InvalidOperationException($"Unknown ManifestDistributionKind: {proto.Manifest.Kind}")
        };

        SwarmRendezvousId swarmRendezvousId = SwarmRendezvousId.FromSpan(proto.SwarmRendezvousId.Span);
        StreamAuthToken streamAuthToken = StreamAuthToken.FromSpan(proto.StreamAuthToken.Span);

        RelayRendezvousDescriptor? relay = proto.RelayRendezvous != null
            ? new RelayRendezvousDescriptor(
                RelayPipeEndpointUri.Parse(proto.RelayRendezvous.EndpointUri),
                RelayPipeToken.FromSpan(proto.RelayRendezvous.Token.Span))
            : null;

        List<DirectEndpointCandidate> candidates = new(proto.DirectCandidates.Count);
        foreach (DirectEndpointCandidateProto c in proto.DirectCandidates)
        {
            candidates.Add(new DirectEndpointCandidate(
                EndpointHost.Parse(c.Host),
                PortNumber.FromInt(c.Port),
                (DirectCandidateKind)c.Kind));
        }

        CertSha256Fingerprint? senderCertSha256 = proto.HasSenderCertSha256
            ? CertSha256Fingerprint.FromSpan(proto.SenderCertSha256.Span)
            : null;

        return new FileTransferOfferPayload(
            sessionId,
            summary,
            manifestDist,
            swarmRendezvousId,
            streamAuthToken,
            relay,
            candidates,
            senderCertSha256,
            proto.IsGroupTransfer);
    }

    private static FileTransferAcceptProto ToAcceptProto(FileTransferAcceptPayload accept)
    {
        FileTransferAcceptProto proto = new()
        {
            TransferSessionId = ByteString.CopyFrom(accept.TransferSessionId.ToByteArray()),
            RoutingPreference = (uint)accept.RoutingPreference,
            TotalChunks = accept.ResumptionBitfield.TotalChunks.Count
        };
        if (!accept.ResumptionBitfield.IsEmpty)
        {
            proto.ResumptionBitfield = ByteString.CopyFrom(accept.ResumptionBitfield.ToByteArray());
        }

        foreach (DirectEndpointCandidate candidate in accept.ReceiverCandidates)
        {
            proto.ReceiverCandidates.Add(new DirectEndpointCandidateProto
            {
                Host = candidate.Host.Value,
                Port = candidate.Port.Value,
                Kind = (uint)candidate.Kind
            });
        }

        if (accept.ReceiverCertSha256 != null)
        {
            proto.ReceiverCertSha256 = ByteString.CopyFrom(accept.ReceiverCertSha256.Span);
        }

        return proto;
    }

    private static FileTransferAcceptPayload FromAcceptProto(FileTransferAcceptProto proto)
    {
        TransferSessionId sessionId = TransferSessionId.FromBytes(proto.TransferSessionId.Span);
        TransportRoutingPreference routing = (TransportRoutingPreference)proto.RoutingPreference;

        List<DirectEndpointCandidate> candidates = new(proto.ReceiverCandidates.Count);
        foreach (DirectEndpointCandidateProto c in proto.ReceiverCandidates)
        {
            candidates.Add(new DirectEndpointCandidate(
                EndpointHost.Parse(c.Host),
                PortNumber.FromInt(c.Port),
                (DirectCandidateKind)c.Kind));
        }

        var chunkCount = ChunkCount.FromInt(proto.TotalChunks);
        Bitfield bitfield = proto.HasResumptionBitfield
            ? Bitfield.FromBytes(proto.ResumptionBitfield.Span, chunkCount)
            : Bitfield.Empty(chunkCount);
        CertSha256Fingerprint? receiverCertSha256 = proto.HasReceiverCertSha256
            ? CertSha256Fingerprint.FromSpan(proto.ReceiverCertSha256.Span)
            : null;

        return new FileTransferAcceptPayload(sessionId, candidates, routing, bitfield, receiverCertSha256);
    }

    private static FileTransferCancelProto ToCancelProto(FileTransferCancelPayload cancel)
    {
        FileTransferCancelProto proto = new()
        {
            TransferSessionId = ByteString.CopyFrom(cancel.TransferSessionId.ToByteArray())
        };

        if (!string.IsNullOrEmpty(cancel.Reason.Value))
        {
            proto.Reason = cancel.Reason.Value;
        }

        return proto;
    }

    private static FileTransferCancelPayload FromCancelProto(FileTransferCancelProto proto) =>
        new(
            TransferSessionId.FromBytes(proto.TransferSessionId.Span),
            TransferTerminationReason.FromText(proto.Reason));

    private static FileTransferPeerJoinProto ToPeerJoinProto(FileTransferPeerJoinPayload peerJoin) =>
        new()
        {
            TransferSessionId = ByteString.CopyFrom(peerJoin.TransferSessionId.ToByteArray()),
            EphemeralPeerId = ByteString.CopyFrom(peerJoin.EphemeralPeerId.Span),
            CertSha256 = ByteString.CopyFrom(peerJoin.CertSha256.Span)
        };

    private static FileTransferPeerJoinPayload FromPeerJoinProto(FileTransferPeerJoinProto proto) =>
        new(
            TransferSessionId.FromBytes(proto.TransferSessionId.Span),
            EphemeralSwarmPeerId.FromSpan(proto.EphemeralPeerId.Span),
            CertSha256Fingerprint.FromSpan(proto.CertSha256.Span));

    private static FileTransferIceSignalProto ToIceSignalProto(FileTransferIceSignalPayload signal)
    {
        FileTransferIceSignalProto proto = new()
        {
            TransferSessionId = ByteString.CopyFrom(signal.TransferSessionId.ToByteArray()),
            Kind = (uint)signal.Kind
        };

        if (signal.SdpOrCandidate != null)
        {
            proto.SdpOrCandidate = signal.SdpOrCandidate;
        }

        if (signal.CandidateMid != null)
        {
            proto.CandidateMid = signal.CandidateMid;
        }

        if (signal.DtlsFingerprintSha256 != null)
        {
            proto.DtlsFingerprintSha256 = ByteString.CopyFrom(signal.DtlsFingerprintSha256.Span);
        }

        if (signal.PipeToken != null)
        {
            proto.PipeToken = ByteString.CopyFrom(signal.PipeToken.Span);
        }

        if (signal.PipeEndpointUri != null)
        {
            proto.PipeEndpointUri = signal.PipeEndpointUri.Value;
        }

        if (signal.TargetPeerId.HasValue)
        {
            proto.TargetPeerId = ByteString.CopyFrom(signal.TargetPeerId.Value.ToByteArray());
        }

        return proto;
    }

    private static FileTransferIceSignalPayload FromIceSignalProto(FileTransferIceSignalProto proto) =>
        new(
            TransferSessionId.FromBytes(proto.TransferSessionId.Span),
            (IceSignalKind)proto.Kind,
            proto.SdpOrCandidate,
            proto.HasCandidateMid ? proto.CandidateMid : null,
            proto.HasDtlsFingerprintSha256 ? CertSha256Fingerprint.FromSpan(proto.DtlsFingerprintSha256.Span) : null,
            proto.HasPipeToken ? PipeRendezvousToken.FromSpan(proto.PipeToken.Span) : null,
            proto.HasPipeEndpointUri ? RelayPipeEndpointUri.Parse(proto.PipeEndpointUri) : null,
            proto.HasTargetPeerId ? PublicIdentityId.FromBytes(proto.TargetPeerId.Span) : null);

    // Chat DTO Serialization

    private static ChatPayloadEnvelopeProto ToEnvelopeProto(ChatPayloadEnvelopeDto dto)
    {
        ChatPayloadEnvelopeProto proto = new()
        {
            Type = (int)dto.Type,
            Data = ByteString.CopyFrom(dto.Data.Span)
        };

        if (!dto.Padding.IsEmpty)
        {
            proto.Padding = ByteString.CopyFrom(dto.Padding.Span);
        }

        return proto;
    }

    private static ChatPayloadEnvelopeDto FromEnvelopeProto(ChatPayloadEnvelopeProto proto)
    {
        if (!Enum.IsDefined((ChatPayloadType)proto.Type))
        {
            throw new InvalidDataException($"Unknown chat payload type {proto.Type}.");
        }

        return new(
            (ChatPayloadType)proto.Type,
            proto.Data.ToByteArray(),
            proto.Padding.ToByteArray());
    }

    private static ChatMessageProto ToChatMessageProto(ChatMessageDto dto)
    {
        ChatMessageProto proto = new()
        {
            Id = ByteString.CopyFrom(dto.Id.ToByteArray()),
            ChannelId = ByteString.CopyFrom(dto.ChannelId.ToByteArray()),
            TimestampUnixMs = dto.TimestampUnixMs,
            Content = dto.Content ?? string.Empty,
        };

        if (dto.EditedAtUnixMs.HasValue)
        {
            proto.EditedAtUnixMs = dto.EditedAtUnixMs.Value;
        }

        if (dto.ReplyContext != null)
        {
            proto.ReplyContext = new ReplyContextProto
            {
                ParentPayloadId = ByteString.CopyFrom(dto.ReplyContext.ParentPayloadId.ToByteArray()),
                ParentAuthorId = ByteString.CopyFrom(dto.ReplyContext.ParentAuthorId.ToByteArray())
            };
        }

        if (dto.Mentions != null)
        {
            foreach (MentionDto m in dto.Mentions)
            {
                proto.Mentions.Add(new MentionProto
                {
                    IdentityId = ByteString.CopyFrom(m.IdentityId.ToByteArray()),
                    StartOffset = m.StartOffset,
                    Length = m.Length
                });
            }
        }

        if (dto.LinkPreview != null)
        {
            proto.LinkPreview = new LinkPreviewProto
            {
                ThumbnailBlob = dto.LinkPreview.ThumbnailBlob != null ? ToBlobRefProto(dto.LinkPreview.ThumbnailBlob) : null
            };

            if (dto.LinkPreview.Title != null)
            {
                proto.LinkPreview.Title = dto.LinkPreview.Title;
            }

            if (dto.LinkPreview.Description != null)
            {
                proto.LinkPreview.Description = dto.LinkPreview.Description;
            }

            if (dto.LinkPreview.CanonicalUrl != null)
            {
                proto.LinkPreview.CanonicalUrl = dto.LinkPreview.CanonicalUrl;
            }
        }

        if (dto.Attachments != null)
        {
            foreach (MediaAttachmentDto a in dto.Attachments)
            {
                MediaAttachmentProto ap = new()
                {
                    BlobId = a.BlobId.HexDigest,
                    ByteSize = a.ByteSize,
                    OutOfBandReference = a.OutOfBandReference != null ? ToBlobRefProto(a.OutOfBandReference) : null
                };

                if (a.ContentType != null)
                {
                    ap.ContentType = a.ContentType;
                }

                if (a.FileName != null)
                {
                    ap.FileName = a.FileName;
                }

                if (a.Width.HasValue)
                {
                    ap.Width = a.Width.Value;
                }

                if (a.Height.HasValue)
                {
                    ap.Height = a.Height.Value;
                }

                if (a.Waveform != null)
                {
                    ap.Waveform = ByteString.CopyFrom(a.Waveform);
                }

                if (a.InlineBytes.HasValue)
                {
                    ap.InlineBytes = ByteString.CopyFrom(a.InlineBytes.Value.Span);
                }

                proto.Attachments.Add(ap);
            }
        }

        return proto;
    }

    private static ChatMessageDto FromChatMessageProto(ChatMessageProto proto)
    {
        PayloadId id = PayloadId.FromBytes(proto.Id.Span);
        ChannelId channelId = ChannelId.FromBytes(proto.ChannelId.Span);

        ReplyContextDto? replyContext = proto.ReplyContext != null
            ? new ReplyContextDto(
                PayloadId.FromBytes(proto.ReplyContext.ParentPayloadId.Span),
                Domain.Identities.PublicIdentityId.FromBytes(proto.ReplyContext.ParentAuthorId.Span))
            : null;

        List<MentionDto> mentions = new(proto.Mentions.Count);
        foreach (MentionProto m in proto.Mentions)
        {
            mentions.Add(new MentionDto(
                Domain.Identities.PublicIdentityId.FromBytes(m.IdentityId.Span),
                m.StartOffset,
                m.Length));
        }

        LinkPreviewDto? linkPreview = proto.LinkPreview != null
            ? new LinkPreviewDto(
                proto.LinkPreview.Title,
                proto.LinkPreview.Description,
                proto.LinkPreview.CanonicalUrl,
                proto.LinkPreview.ThumbnailBlob != null ? FromBlobRefProto(proto.LinkPreview.ThumbnailBlob) : null)
            : null;

        List<MediaAttachmentDto> attachments = new(proto.Attachments.Count);
        foreach (MediaAttachmentProto a in proto.Attachments)
        {
            attachments.Add(new MediaAttachmentDto(
                new BlobId(a.BlobId),
                a.HasFileName ? a.FileName : null,
                a.ContentType,
                a.ByteSize,
                a.HasWidth ? a.Width : null,
                a.HasHeight ? a.Height : null,
                a.HasWaveform ? a.Waveform.ToByteArray() : null,
                a.HasInlineBytes ? a.InlineBytes.ToByteArray() : null,
                a.OutOfBandReference != null ? FromBlobRefProto(a.OutOfBandReference) : null));
        }

        return new ChatMessageDto(
            id,
            channelId,
            proto.TimestampUnixMs,
            proto.Content,
            mentions,
            replyContext,
            linkPreview,
            attachments,
            proto.HasEditedAtUnixMs ? proto.EditedAtUnixMs : null);
    }

    private static MessageEditProto ToEditProto(MessageEditDto dto)
    {
        MessageEditProto proto = new()
        {
            TargetPayloadId = ByteString.CopyFrom(dto.TargetPayloadId.ToByteArray()),
            ChannelId = ByteString.CopyFrom(dto.ChannelId.ToByteArray()),
            NewContent = dto.NewContent ?? string.Empty,
            EditedAtUnixMs = dto.EditedAtUnixMs
        };

        if (dto.NewMentions != null)
        {
            foreach (MentionDto m in dto.NewMentions)
            {
                proto.NewMentions.Add(new MentionProto
                {
                    IdentityId = ByteString.CopyFrom(m.IdentityId.ToByteArray()),
                    StartOffset = m.StartOffset,
                    Length = m.Length
                });
            }
        }

        return proto;
    }

    private static MessageEditDto FromEditProto(MessageEditProto proto)
    {
        List<MentionDto> mentions = new(proto.NewMentions.Count);
        foreach (MentionProto m in proto.NewMentions)
        {
            mentions.Add(new MentionDto(
                Domain.Identities.PublicIdentityId.FromBytes(m.IdentityId.Span),
                m.StartOffset,
                m.Length));
        }

        return new MessageEditDto(
            PayloadId.FromBytes(proto.TargetPayloadId.Span),
            ChannelId.FromBytes(proto.ChannelId.Span),
            proto.NewContent,
            mentions,
            proto.EditedAtUnixMs);
    }

    private static MessageTombstoneProto ToTombstoneProto(MessageTombstoneDto dto) =>
        new()
        {
            TargetPayloadId = ByteString.CopyFrom(dto.TargetPayloadId.ToByteArray()),
            ChannelId = ByteString.CopyFrom(dto.ChannelId.ToByteArray()),
            DeletedAtUnixMs = dto.DeletedAtUnixMs
        };

    private static MessageTombstoneDto FromTombstoneProto(MessageTombstoneProto proto) =>
        new(
            PayloadId.FromBytes(proto.TargetPayloadId.Span),
            ChannelId.FromBytes(proto.ChannelId.Span),
            proto.DeletedAtUnixMs);

    private static ReactionUpdateProto ToReactionProto(ReactionUpdateDto dto) =>
        new()
        {
            TargetPayloadId = ByteString.CopyFrom(dto.TargetPayloadId.ToByteArray()),
            ChannelId = ByteString.CopyFrom(dto.ChannelId.ToByteArray()),
            Emoji = dto.Emoji ?? string.Empty,
            Action = (int)dto.Action,
            TimestampUnixMs = dto.TimestampUnixMs
        };

    private static ReactionUpdateDto FromReactionProto(ReactionUpdateProto proto) =>
        new(
            PayloadId.FromBytes(proto.TargetPayloadId.Span),
            ChannelId.FromBytes(proto.ChannelId.Span),
            proto.Emoji,
            (ReactionAction)proto.Action,
            proto.TimestampUnixMs);

    private static ReadReceiptProto ToReadReceiptProto(ReadReceiptDto dto) =>
        new()
        {
            ChannelId = ByteString.CopyFrom(dto.ChannelId.ToByteArray()),
            UpToPayloadId = ByteString.CopyFrom(dto.UpToPayloadId.ToByteArray()),
            ReadAtUnixMs = dto.ReadAtUnixMs
        };

    private static ReadReceiptDto FromReadReceiptProto(ReadReceiptProto proto) =>
        new(
            ChannelId.FromBytes(proto.ChannelId.Span),
            PayloadId.FromBytes(proto.UpToPayloadId.Span),
            proto.ReadAtUnixMs);

    private static DeliveryReceiptProto ToDeliveryReceiptProto(DeliveryReceiptDto dto) =>
        new()
        {
            ChannelId = ByteString.CopyFrom(dto.ChannelId.ToByteArray()),
            UpToPayloadId = ByteString.CopyFrom(dto.UpToPayloadId.ToByteArray()),
            DeliveredAtUnixMs = dto.DeliveredAtUnixMs
        };

    private static DeliveryReceiptDto FromDeliveryReceiptProto(DeliveryReceiptProto proto) =>
        new(
            ChannelId.FromBytes(proto.ChannelId.Span),
            PayloadId.FromBytes(proto.UpToPayloadId.Span),
            proto.DeliveredAtUnixMs);

    private static SystemNoticeProto ToNoticeProto(SystemNoticeDto dto)
    {
        SystemNoticeProto proto = new()
        {
            ChannelId = ByteString.CopyFrom(dto.ChannelId.ToByteArray()),
            NoticeType = (int)dto.NoticeType,
            TimestampUnixMs = dto.TimestampUnixMs
        };

        if (dto.AffectedIdentity.HasValue)
        {
            proto.AffectedIdentity = ByteString.CopyFrom(dto.AffectedIdentity.Value.ToByteArray());
        }

        return proto;
    }

    private static SystemNoticeDto FromNoticeProto(SystemNoticeProto proto) =>
        new(
            ChannelId.FromBytes(proto.ChannelId.Span),
            (SystemNoticeType)proto.NoticeType,
            proto.HasAffectedIdentity
                ? Domain.Identities.PublicIdentityId.FromBytes(proto.AffectedIdentity.Span)
                : null,
            proto.TimestampUnixMs);

    private static GroupInvitationProto ToInviteProto(GroupInvitationDto dto)
    {
        GroupInvitationProto proto = new()
        {
            InvitationId = dto.InvitationId.Value,
            TargetGroupChannelId = ByteString.CopyFrom(dto.TargetGroupChannelId.ToByteArray()),
            GroupName = dto.GroupName ?? string.Empty,
            ExpiresAtUnixMs = dto.ExpiresAtUnixMs
        };

        if (dto.RelayEndpoint != null)
        {
            proto.RelayEndpoint = dto.RelayEndpoint;
        }

        if (dto.Members != null)
        {
            foreach (var m in dto.Members)
            {
                proto.MemberIds.Add(ByteString.CopyFrom(m.ToByteArray()));
            }
        }

        if (dto.GroupMasterKey != null)
        {
            proto.GroupMasterKey = ByteString.CopyFrom(dto.GroupMasterKey);
        }

        if (dto.ZkGroupPublicParams != null)
        {
            proto.GroupPublicParams = ByteString.CopyFrom(dto.ZkGroupPublicParams);
        }

        proto.Revision = dto.Revision;
        proto.RelaySigningPublicKey = ByteString.CopyFrom(dto.RelaySigningPublicKey.Span);

        return proto;
    }

    private static GroupInvitationDto FromInviteProto(GroupInvitationProto proto)
    {
        List<PublicIdentityId>? members = null;
        if (proto.MemberIds.Count > 0)
        {
            members = proto.MemberIds.Select(m => Domain.Identities.PublicIdentityId.FromBytes(m.Span)).ToList();
        }

        return new(
            new InvitationId(proto.InvitationId),
            ChannelId.FromBytes(proto.TargetGroupChannelId.Span),
            proto.GroupName,
            proto.HasRelayEndpoint ? proto.RelayEndpoint : null,
            proto.ExpiresAtUnixMs,
            ParseRequiredRelaySigningPublicKey(proto.RelaySigningPublicKey),
            members,
            proto.HasGroupMasterKey ? proto.GroupMasterKey.ToByteArray() : null,
            proto.HasGroupPublicParams ? proto.GroupPublicParams.ToByteArray() : null,
            proto.Revision);
    }

    private static IdentityKey ParseRequiredRelaySigningPublicKey(ByteString value)
    {
        if (value.IsEmpty)
        {
            throw new InvalidDataException("relay_signing_public_key is required on group invitations.");
        }

        return ParseOptionalRelaySigningPublicKey(value)!;
    }

    private static IdentityKey? ParseOptionalRelaySigningPublicKey(ByteString value)
    {
        if (value.IsEmpty)
        {
            return null;
        }

        // Fail-closed: a present relay signing key must be a well-formed non-zero
        // 32-byte Ed25519 public key — IdentityKey.FromSpan rejects wrong lengths.
        var key = IdentityKey.FromSpan(value.Span);
        if (key.Span.IndexOfAnyExcept((byte)0) < 0)
        {
            throw new InvalidDataException("relay_signing_public_key is all-zero.");
        }

        return key;
    }

    private static GroupChangeNotificationProto ToGroupChangeNotificationProto(GroupChangeDto dto) =>
        new()
        {
            ChannelId = ByteString.CopyFrom(dto.ChannelId.ToByteArray()),
            SignedGroupChange = ByteString.CopyFrom(dto.SignedGroupChange)
        };

    private static GroupChangeDto FromGroupChangeNotificationProto(GroupChangeNotificationProto proto) =>
        new(
            ChannelId.FromBytes(proto.ChannelId.Span),
            proto.SignedGroupChange.ToByteArray());

    private static GroupInvitationResponseProto ToInviteResponseProto(GroupInvitationResponseDto dto) =>
        new()
        {
            InvitationId = dto.InvitationId.Value,
            TargetGroupChannelId = ByteString.CopyFrom(dto.TargetGroupChannelId.ToByteArray()),
            Accepted = dto.Accepted,
            RespondedAtUnixMs = dto.RespondedAtUnixMs
        };

    private static GroupInvitationResponseDto FromInviteResponseProto(GroupInvitationResponseProto proto) =>
        new(
            new InvitationId(proto.InvitationId),
            ChannelId.FromBytes(proto.TargetGroupChannelId.Span),
            proto.Accepted,
            proto.RespondedAtUnixMs);

    private static ProfileCapabilityProto ToProfileCapabilityProto(ProfileCapabilityDto dto)
    {
        ProfileCapabilityProto proto = new()
        {
            ChannelId = ByteString.CopyFrom(dto.ChannelId.ToByteArray()),
            AuthorId = ByteString.CopyFrom(dto.AuthorId.ToByteArray()),
            ProfileKeyBytes = ByteString.CopyFrom(dto.ProfileKeyBytes),
            BlindedLocatorBytes = ByteString.CopyFrom(dto.BlindedLocatorBytes),
            Revision = dto.Revision,
            TimestampUnixMs = dto.TimestampUnixMs,
            SourceType = (int)dto.SourceType
        };

        if (dto.AuthorPublicKeyBytes != null)
        {
            proto.AuthorPublicKeyBytes = ByteString.CopyFrom(dto.AuthorPublicKeyBytes);
        }

        if (dto.SourceEndpoint != null)
        {
            proto.SourceEndpoint = dto.SourceEndpoint;
        }

        return proto;
    }

    private static ProfileCapabilityDto FromProfileCapabilityProto(ProfileCapabilityProto proto) =>
        new(
            ChannelId.FromBytes(proto.ChannelId.Span),
            Domain.Identities.PublicIdentityId.FromBytes(proto.AuthorId.Span),
            proto.ProfileKeyBytes.ToByteArray(),
            proto.BlindedLocatorBytes.ToByteArray(),
            proto.Revision,
            proto.TimestampUnixMs,
            proto.HasAuthorPublicKeyBytes ? proto.AuthorPublicKeyBytes.ToByteArray() : null,
            proto.HasSourceEndpoint ? proto.SourceEndpoint : null,
            (ProfileSourceType)proto.SourceType);

    private static BlobReferenceProto ToBlobRefProto(BlobReference b)
    {
        BlobReferenceProto proto = new()
        {
            Id = b.Id.HexDigest,
            CiphertextSha256 = ByteString.CopyFrom(b.CiphertextSha256),
            EncryptionKey = ByteString.CopyFrom(b.EncryptionKey),
            BaseNonce = ByteString.CopyFrom(b.BaseNonce),
            PlaintextSizeBytes = b.PlaintextSizeBytes,
            CiphertextSizeBytes = b.CiphertextSizeBytes,
            MimeType = b.MimeType ?? string.Empty,
            ExpiresAtUnixSeconds = b.ExpiresAtUtc.ToUnixTimeSeconds(),
            StorageMode = (uint)b.StorageMode
        };

        if (b.RelayEndpointUri != null)
        {
            proto.RelayEndpointUri = b.RelayEndpointUri;
        }

        if (b.BlurHash != null)
        {
            proto.BlurHash = b.BlurHash;
        }

        if (b.InlineThumbnail != null)
        {
            proto.InlineThumbnail = ByteString.CopyFrom(b.InlineThumbnail);
        }

        if (b.Waveform != null)
        {
            proto.Waveform = ByteString.CopyFrom(b.Waveform);
        }

        if (b.Width.HasValue)
        {
            proto.Width = b.Width.Value;
        }

        if (b.Height.HasValue)
        {
            proto.Height = b.Height.Value;
        }

        if (b.DurationSeconds.HasValue)
        {
            proto.DurationSeconds = b.DurationSeconds.Value;
        }

        return proto;
    }

    private static BlobReference FromBlobRefProto(BlobReferenceProto p) =>
        new()
        {
            Id = new BlobId(p.Id),
            CiphertextSha256 = p.CiphertextSha256.ToByteArray(),
            EncryptionKey = p.EncryptionKey.ToByteArray(),
            BaseNonce = p.BaseNonce.ToByteArray(),
            PlaintextSizeBytes = p.PlaintextSizeBytes,
            CiphertextSizeBytes = p.CiphertextSizeBytes,
            MimeType = p.MimeType,
            ExpiresAtUtc = DateTimeOffset.FromUnixTimeSeconds(p.ExpiresAtUnixSeconds),
            StorageMode = (BlobStorageMode)p.StorageMode,
            RelayEndpointUri = p.HasRelayEndpointUri ? p.RelayEndpointUri : null,
            BlurHash = p.HasBlurHash ? p.BlurHash : null,
            InlineThumbnail = p.HasInlineThumbnail ? p.InlineThumbnail.ToByteArray() : null,
            Waveform = p.HasWaveform ? p.Waveform.ToByteArray() : null,
            Width = p.HasWidth ? p.Width : null,
            Height = p.HasHeight ? p.Height : null,
            DurationSeconds = p.HasDurationSeconds ? p.DurationSeconds : null
        };

    private static PeerInvitationProto ToPeerInvitationProto(PeerInvitationWireDto dto)
    {
        PeerInvitationProto proto = new()
        {
            InviterIdentityId = ByteString.CopyFrom(dto.InviterIdentityId.ToByteArray()),
            InviterIdentityKey = ByteString.CopyFrom(dto.InviterIdentityKey.ToArray()),
            RelayEndpoint = dto.RelayEndpoint.Value
        };

        if (dto.RelaySigningPublicKey is not null)
        {
            proto.RelaySigningPublicKey = ByteString.CopyFrom(dto.RelaySigningPublicKey.Span);
        }

        return proto;
    }

    private static PeerInvitationWireDto FromPeerInvitationProto(PeerInvitationProto proto) =>
        new(
            Domain.Identities.PublicIdentityId.FromBytes(proto.InviterIdentityId.Span),
            IdentityKey.FromSpan(proto.InviterIdentityKey.Span),
            RelayEndpoint.Create(proto.RelayEndpoint).Value!,
            proto.HasRelaySigningPublicKey ? ParseOptionalRelaySigningPublicKey(proto.RelaySigningPublicKey) : null);


    private static PeerIntroductionConsentRequestProto ToIntroductionConsentRequestProto(IntroductionConsentRequestDto dto)
    {
        PeerIntroductionConsentRequestProto proto = new()
        {
            RequestId = dto.RequestId.Value.ToString("N"),
            CandidatePeerId = ByteString.CopyFrom(dto.CandidatePeerId.ToByteArray()),
            CandidateDisplayName = dto.CandidateDisplayName,
            TimestampUnixMs = dto.TimestampUnixMs
        };

        if (dto.Note != null)
        {
            proto.Note = dto.Note;
        }

        return proto;
    }

    private static IntroductionConsentRequestDto FromIntroductionConsentRequestProto(PeerIntroductionConsentRequestProto proto) =>
        new(
            IntroductionConsentId.Parse(proto.RequestId, null),
            Domain.Identities.PublicIdentityId.FromBytes(proto.CandidatePeerId.Span),
            proto.CandidateDisplayName,
            proto.HasNote ? proto.Note : null,
            proto.TimestampUnixMs);

    private static PeerIntroductionConsentResponseProto ToIntroductionConsentResponseProto(IntroductionConsentResponseDto dto)
    {
        var proto = new PeerIntroductionConsentResponseProto
        {
            RequestId = dto.RequestId.Value.ToString("N"),
            Allowed = dto.Allowed,
            RespondedAtUnixMs = dto.RespondedAtUnixMs
        };

        if (dto.DeclineReason != null)
        {
            proto.DeclineReason = dto.DeclineReason;
        }

        if (dto.Invitation != null)
        {
            proto.Invitation = ToPeerInvitationProto(dto.Invitation);
        }

        return proto;
    }

    private static IntroductionConsentResponseDto FromIntroductionConsentResponseProto(PeerIntroductionConsentResponseProto proto) =>
        new(
            IntroductionConsentId.Parse(proto.RequestId, null),
            proto.Allowed,
            proto.Invitation != null ? FromPeerInvitationProto(proto.Invitation) : null,
            proto.HasDeclineReason ? proto.DeclineReason : null,
            proto.RespondedAtUnixMs);

    private static PeerIntroductionCardProto ToPeerIntroductionCardProto(PeerIntroductionCardDto dto)
    {
        PeerIntroductionCardProto proto = new()
        {
            RequestId = dto.RequestId.Value.ToString("N"),
            IntroducedPeerId = ByteString.CopyFrom(dto.IntroducedPeerId.ToByteArray()),
            IntroducedDisplayName = dto.IntroducedDisplayName,
            Invitation = ToPeerInvitationProto(dto.Invitation),
            TimestampUnixMs = dto.TimestampUnixMs
        };

        if (dto.Note != null)
        {
            proto.Note = dto.Note;
        }

        return proto;
    }

    private static PeerIntroductionCardDto FromPeerIntroductionCardProto(PeerIntroductionCardProto proto) =>
        new(
            IntroductionConsentId.Parse(proto.RequestId, null),
            Domain.Identities.PublicIdentityId.FromBytes(proto.IntroducedPeerId.Span),
            proto.IntroducedDisplayName,
            FromPeerInvitationProto(proto.Invitation),
            proto.HasNote ? proto.Note : null,
            proto.TimestampUnixMs);
}

