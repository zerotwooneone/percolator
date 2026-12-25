namespace Percolator.Application.Invitations;

using System;
using System.Buffers.Binary;
using System.Text;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

public sealed class PeerInvitationCodec : IPeerInvitationCodec
{
    private const string Scheme = "percolator://";
    private const string InvitePathPrefix = "invite/";
    private const string SchemePrefix = Scheme + InvitePathPrefix;
    // Version 3 pins the relay's Ed25519 signing public key: recipients derive the
    // canonical RelayIdentityId and match linked relays by identity, not endpoint URL —
    // so LAN and WAN peers on the same relay agree and relay substitution fails closed.
    private const byte BinaryVersion = 3;
    private const int VersionOffset = 0;
    private const int IdentityIdOffset = 1;
    private const int IdentityKeyOffset = 17;
    private const int RelaySigningKeyOffset = 49;
    private const int EndpointLengthOffset = 81;
    private const int EndpointOffset = 83;

    public string Encode(PeerInvitationPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (!payload.IdentityId.IsValid) throw new ArgumentException("IdentityId is invalid.", nameof(payload));
        if (payload.IdentityKey == null || payload.IdentityKey.Span.Length != 32) throw new ArgumentException("IdentityKey must be 32 bytes.", nameof(payload));
        if (payload.RelayEndpoint == null || string.IsNullOrWhiteSpace(payload.RelayEndpoint.Value)) throw new ArgumentException("RelayEndpoint is required.", nameof(payload));
        if (payload.RelaySigningPublicKey == null || payload.RelaySigningPublicKey.Span.Length != 32) throw new ArgumentException("RelaySigningPublicKey must be 32 bytes.", nameof(payload));

        var endpointBytes = Encoding.UTF8.GetBytes(payload.RelayEndpoint.Value);
        if (endpointBytes.Length > ushort.MaxValue) throw new ArgumentException("RelayEndpoint is too long.", nameof(payload));

        var totalLen = EndpointOffset + endpointBytes.Length;
        var buffer = new byte[totalLen];

        buffer[VersionOffset] = BinaryVersion;
        payload.IdentityId.ToByteArray().CopyTo(buffer.AsSpan(IdentityIdOffset, 16));
        payload.IdentityKey.Span.CopyTo(buffer.AsSpan(IdentityKeyOffset, 32));
        payload.RelaySigningPublicKey.Span.CopyTo(buffer.AsSpan(RelaySigningKeyOffset, 32));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(EndpointLengthOffset, 2), (ushort)endpointBytes.Length);
        endpointBytes.CopyTo(buffer.AsSpan(EndpointOffset, endpointBytes.Length));

        return $"{SchemePrefix}{EncodeBase64Url(buffer)}";
    }

    public DomainResult<PeerInvitationPayload> Decode(string invitationString)
    {
        if (string.IsNullOrWhiteSpace(invitationString))
        {
            return DomainResult<PeerInvitationPayload>.Failure(
                new DomainError("INVALID_INVITATION", "Invitation string cannot be empty."));
        }

        var input = invitationString.Trim().Trim('"', '\'');
        if (input.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            input = input.Substring(Scheme.Length);
        }

        if (!input.StartsWith(InvitePathPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return DomainResult<PeerInvitationPayload>.Failure(
                new DomainError("INVALID_INVITATION_URI", $"Invitation URI must begin with '{SchemePrefix}' or '{InvitePathPrefix}'."));
        }

        var rawBase64Url = input.Substring(InvitePathPrefix.Length);
        if (string.IsNullOrWhiteSpace(rawBase64Url))
        {
            return DomainResult<PeerInvitationPayload>.Failure(
                new DomainError("INVALID_INVITATION_PAYLOAD", "Invitation contains no payload."));
        }

        var bytes = DecodeBase64Url(rawBase64Url);
        if (bytes == null || bytes.Length < EndpointOffset)
        {
            return DomainResult<PeerInvitationPayload>.Failure(
                new DomainError("INVALID_INVITATION_PAYLOAD", "Binary invitation payload is malformed or too short."));
        }

        if (bytes[VersionOffset] != BinaryVersion)
        {
            return DomainResult<PeerInvitationPayload>.Failure(
                new DomainError("UNSUPPORTED_VERSION", $"Unsupported invitation format byte: 0x{bytes[0]:X2}."));
        }

        var idBytes = bytes.AsSpan(IdentityIdOffset, 16);
        if (IsAllZero(idBytes))
        {
            return DomainResult<PeerInvitationPayload>.Failure(
                new DomainError("INVALID_IDENTITY_ID", "IdentityId cannot be all zeroes."));
        }
        var identityId = PublicIdentityId.FromBytes(idBytes);
        if (!identityId.IsValid)
        {
            return DomainResult<PeerInvitationPayload>.Failure(
                new DomainError("INVALID_IDENTITY_ID", "IdentityId is invalid."));
        }

        var ikBytes = bytes.AsSpan(IdentityKeyOffset, 32);
        if (IsAllZero(ikBytes))
        {
            return DomainResult<PeerInvitationPayload>.Failure(
                new DomainError("INVALID_IDENTITY_KEY", "IdentityKey cannot be all zeroes."));
        }
        var identityKey = IdentityKey.FromSpan(ikBytes);

        var rskBytes = bytes.AsSpan(RelaySigningKeyOffset, 32);
        if (IsAllZero(rskBytes))
        {
            return DomainResult<PeerInvitationPayload>.Failure(
                new DomainError("INVALID_RELAY_SIGNING_KEY", "RelaySigningPublicKey cannot be all zeroes."));
        }
        var relaySigningPublicKey = IdentityKey.FromSpan(rskBytes);

        var endpointLen = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(EndpointLengthOffset, 2));
        if (endpointLen == 0 || bytes.Length != EndpointOffset + endpointLen)
        {
            return DomainResult<PeerInvitationPayload>.Failure(
                new DomainError("INVALID_INVITATION_PAYLOAD", "RelayEndpoint length is invalid or does not match payload size."));
        }

        var endpointString = Encoding.UTF8.GetString(bytes.AsSpan(EndpointOffset, endpointLen));
        var relayResult = RelayEndpoint.Create(endpointString);
        if (relayResult.IsFailure)
        {
            return DomainResult<PeerInvitationPayload>.Failure(
                new DomainError("INVALID_RELAY_ENDPOINT", $"Relay endpoint in invitation is invalid: {relayResult.Error.Description}"));
        }

        return DomainResult<PeerInvitationPayload>.Success(
            new PeerInvitationPayload(identityId, identityKey, relayResult.Value, relaySigningPublicKey));
    }

    private static string EncodeBase64Url(ReadOnlySpan<byte> bytes)
    {
        var base64 = Convert.ToBase64String(bytes);
        return base64.Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    private static byte[]? DecodeBase64Url(string base64Url)
    {
        var base64 = base64Url.Replace('-', '+').Replace('_', '/');
        switch (base64.Length % 4)
        {
            case 2: base64 += "=="; break;
            case 3: base64 += "="; break;
        }
        try
        {
            return Convert.FromBase64String(base64);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsAllZero(ReadOnlySpan<byte> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i] != 0) return false;
        }
        return true;
    }
}
