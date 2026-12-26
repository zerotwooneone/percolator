using Google.Protobuf;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Infrastructure.Serialization;

/// <summary>
/// Storage-only protobuf serializer for <see cref="DirectRatchetSessionRecord"/>s (REPO-011).
/// The (owner, owner-device, peer, peer-device, relay-identity) tuple is NOT serialized here —
/// it is the composite primary key on VaultRatchetSessionEntity, supplied by the repository.
/// Fail-closed: any malformed required field throws <see cref="InvalidDataException"/>.
/// </summary>
internal static class RatchetSessionRecordStorageSerializer
{
    public static byte[] Serialize(DirectRatchetSessionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.ArchivedSessions.Count > DirectRatchetSession.MaxArchivedSessions)
        {
            throw new InvalidDataException(
                $"DirectRatchetSessionRecord carries {record.ArchivedSessions.Count} archived sessions; max is {DirectRatchetSession.MaxArchivedSessions}.");
        }

        var proto = new RatchetSessionRecordProto
        {
            TahiniLastAct = (uint)record.LastAct,
            TahiniDirectionChangeCount = record.DirectionChangeCount
        };

        if (record.ActiveSession != null)
        {
            proto.CurrentSession = ToProto(record.ActiveSession);
        }

        foreach (var archived in record.ArchivedSessions)
        {
            proto.PreviousSessions.Add(ToProto(archived));
        }

        return proto.ToByteArray();
    }

    public static DirectRatchetSessionRecord Deserialize(
        byte[] data,
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId)
    {
        ArgumentNullException.ThrowIfNull(data);
        var proto = RatchetSessionRecordProto.Parser.ParseFrom(data);

        if (proto.PreviousSessions.Count > DirectRatchetSession.MaxArchivedSessions)
        {
            throw new InvalidDataException(
                $"RatchetSessionRecordProto carries {proto.PreviousSessions.Count} archived sessions; max is {DirectRatchetSession.MaxArchivedSessions}.");
        }

        var active = proto.CurrentSession != null
            ? FromProto(proto.CurrentSession, ownerId, ownerDeviceId, remotePeerId, remoteDeviceId)
            : null;
        var archived = proto.PreviousSessions
            .Select(p => FromProto(p, ownerId, ownerDeviceId, remotePeerId, remoteDeviceId))
            .ToList();

        if (!Enum.IsDefined(typeof(TahiniLastAct), (int)proto.TahiniLastAct))
        {
            throw new InvalidDataException($"RatchetSessionRecordProto carries unknown TahiniLastAct value {proto.TahiniLastAct}.");
        }

        return DirectRatchetSessionRecord.Rehydrate(
            ownerId,
            ownerDeviceId,
            remotePeerId,
            remoteDeviceId,
            relayIdentityId,
            active,
            archived,
            (TahiniLastAct)proto.TahiniLastAct,
            proto.TahiniDirectionChangeCount);
    }

    private static RatchetSessionStateProto ToProto(DirectRatchetSession session)
    {
        var snapshot = session.ExportSnapshot();
        var proto = new RatchetSessionStateProto
        {
            SessionId = session.Id.ToString(),
            LocalIdentityPublic = ByteString.CopyFrom(snapshot.LocalIdentityKey.Span),
            RemoteIdentityPublic = ByteString.CopyFrom(snapshot.RemoteIdentityKey.Span),
            RootKey = ByteString.CopyFrom(snapshot.RootKey),
            PreviousSendingChainLength = snapshot.PreviousSendingChainLength,
            InitiatorBaseKey = ByteString.CopyFrom(snapshot.InitiatorBaseKey.Span),
            Origin = (uint)snapshot.Origin
        };

        if (snapshot.SendingChain != null)
        {
            var senderChain = new SenderChainProto
            {
                RatchetPublicKey = ByteString.CopyFrom(snapshot.SendingChain.RatchetPublicKey.Span),
                NextCounter = snapshot.SendingChain.NextCounter
            };
            if (snapshot.SendingChain.EphemeralPrivateKeyBytes != null)
            {
                senderChain.RatchetPrivateKey = ByteString.CopyFrom(snapshot.SendingChain.EphemeralPrivateKeyBytes);
            }

            if (snapshot.SendingChain.ChainKeyBytes != null)
            {
                senderChain.ChainKey = ByteString.CopyFrom(snapshot.SendingChain.ChainKeyBytes);
            }

            proto.SenderChain = senderChain;
        }

        foreach (var receiver in snapshot.ReceiverChains)
        {
            var receiverChain = new ReceiverChainProto { NextCounter = receiver.NextCounter };
            if (receiver.SenderRatchetPublicKey != null)
            {
                receiverChain.SenderRatchetPublicKey = ByteString.CopyFrom(receiver.SenderRatchetPublicKey.Span);
            }

            if (receiver.ChainKeyBytes != null)
            {
                receiverChain.ChainKey = ByteString.CopyFrom(receiver.ChainKeyBytes);
            }

            foreach (var skipped in receiver.SkippedMessageKeys)
            {
                receiverChain.MessageKeys.Add(new SkippedMessageKeyProto
                {
                    Counter = skipped.Counter,
                    Seed = ByteString.CopyFrom(skipped.SeedBytes)
                });
            }

            proto.ReceiverChains.Add(receiverChain);
        }

        if (session.PendingPreKey != null)
        {
            var pending = session.PendingPreKey;
            var pendingProto = new PendingPreKeyStateProto
            {
                LocalIdentityKey = ByteString.CopyFrom(pending.LocalIdentityKey.Span),
                BaseKey = ByteString.CopyFrom(pending.BaseKey.Span),
                SignedPreKeyId = pending.SignedPreKeyId.Value,
                PqPreKeyId = pending.PqPreKeyId.Value,
                PqKemCiphertext = ByteString.CopyFrom(pending.PqKemCiphertext.Span),
                EstablishedAtUnixMs = pending.EstablishedAtUtc.ToUnixTimeMilliseconds(),
                SenderRegistrationId = pending.SenderRegistrationId.Value
            };
            if (pending.OneTimePreKeyId.HasValue)
            {
                pendingProto.OneTimePreKeyId = pending.OneTimePreKeyId.Value;
            }

            proto.PendingPreKey = pendingProto;
        }

        return proto;
    }

    private static DirectRatchetSession FromProto(
        RatchetSessionStateProto proto,
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId)
    {
        RequireLength(proto.LocalIdentityPublic, 32, nameof(proto.LocalIdentityPublic));
        RequireLength(proto.RemoteIdentityPublic, 32, nameof(proto.RemoteIdentityPublic));
        RequireLength(proto.InitiatorBaseKey, 32, nameof(proto.InitiatorBaseKey));
        if (proto.RootKey.Length != 0 && proto.RootKey.Length != 32)
        {
            throw new InvalidDataException("RatchetSessionStateProto.RootKey must be 32 bytes when present.");
        }

        var origin = proto.Origin switch
        {
            (uint)RatchetSessionOrigin.LocalNew => RatchetSessionOrigin.LocalNew,
            (uint)RatchetSessionOrigin.LocalAcked => RatchetSessionOrigin.LocalAcked,
            (uint)RatchetSessionOrigin.Remote => RatchetSessionOrigin.Remote,
            _ => throw new InvalidDataException($"RatchetSessionStateProto.Origin value {proto.Origin} is not a valid RatchetSessionOrigin.")
        };

        SenderChainSnapshot? senderChain = null;
        if (proto.SenderChain != null)
        {
            RequireLength(proto.SenderChain.RatchetPublicKey, 32, nameof(proto.SenderChain.RatchetPublicKey));
            senderChain = new SenderChainSnapshot(
                DhPublicKey.FromSpan(proto.SenderChain.RatchetPublicKey.Span),
                proto.SenderChain.HasRatchetPrivateKey ? proto.SenderChain.RatchetPrivateKey.ToByteArray() : null,
                proto.SenderChain.HasChainKey ? proto.SenderChain.ChainKey.ToByteArray() : null,
                proto.SenderChain.NextCounter);
        }

        var receiverChains = proto.ReceiverChains
            .Select(rc =>
            {
                if (rc.HasSenderRatchetPublicKey)
                {
                    RequireLength(rc.SenderRatchetPublicKey, 32, nameof(rc.SenderRatchetPublicKey));
                }

                return new ReceiverChainSnapshot(
                    rc.HasSenderRatchetPublicKey ? DhPublicKey.FromSpan(rc.SenderRatchetPublicKey.Span) : null,
                    rc.HasChainKey ? rc.ChainKey.ToByteArray() : null,
                    rc.NextCounter,
                    rc.MessageKeys
                        .Select(mk => new SkippedMessageKeySnapshot(mk.Counter, mk.Seed.ToByteArray()))
                        .ToList());
            })
            .ToList();

        var snapshot = new DirectRatchetSessionSnapshot(
            proto.RootKey.ToByteArray(),
            proto.PreviousSendingChainLength,
            senderChain,
            receiverChains,
            IdentityKey.FromSpan(proto.LocalIdentityPublic.Span),
            IdentityKey.FromSpan(proto.RemoteIdentityPublic.Span),
            DhPublicKey.FromSpan(proto.InitiatorBaseKey.Span),
            origin,
            proto.PendingPreKey != null ? FromPendingPreKeyProto(proto.PendingPreKey) : null);

        return DirectRatchetSession.Rehydrate(
            ownerId,
            ownerDeviceId,
            remotePeerId,
            remoteDeviceId,
            snapshot,
            string.IsNullOrEmpty(proto.SessionId) ? null : SessionId.Parse(proto.SessionId, null));
    }

    private static UnacknowledgedPreKeyState FromPendingPreKeyProto(PendingPreKeyStateProto proto)
    {
        RequireLength(proto.LocalIdentityKey, 32, nameof(proto.LocalIdentityKey));
        RequireLength(proto.BaseKey, 32, nameof(proto.BaseKey));
        RequireLength(proto.PqKemCiphertext, PqKemCiphertextBytesLength, nameof(proto.PqKemCiphertext));

        return new UnacknowledgedPreKeyState(
            IdentityKey.FromSpan(proto.LocalIdentityKey.Span),
            DhPublicKey.FromSpan(proto.BaseKey.Span),
            new SignedPreKeyId(proto.SignedPreKeyId),
            proto.HasOneTimePreKeyId ? proto.OneTimePreKeyId : null,
            new PqPreKeyId(proto.PqPreKeyId),
            PqKemCiphertextBytes.FromSpan(proto.PqKemCiphertext.Span),
            DateTimeOffset.FromUnixTimeMilliseconds(proto.EstablishedAtUnixMs),
            new RegistrationId(proto.SenderRegistrationId));
    }

    private const int PqKemCiphertextBytesLength = 1569;

    private static void RequireLength(ByteString value, int expected, string fieldName)
    {
        if (value.Length != expected)
        {
            throw new InvalidDataException($"{fieldName} must be exactly {expected} bytes (was {value.Length}).");
        }
    }
}

