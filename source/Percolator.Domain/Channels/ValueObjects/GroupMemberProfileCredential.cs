using System.Buffers.Binary;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Domain.Channels.ValueObjects;

public sealed class GroupMemberProfileCredential
{
    private static ReadOnlySpan<byte> DomainSeparator => "PercolatorGroupProfileV1"u8;
    private readonly byte[] _profileKeyBytes;
    private readonly byte[] _signatureBytes;

    public IdentityKey IdentityPublicKey { get; }
    public uint ProfileRevision { get; }
    public ReadOnlySpan<byte> ProfileKeySpan => _profileKeyBytes;
    public ReadOnlySpan<byte> CredentialSignatureSpan => _signatureBytes;

    public GroupMemberProfileCredential(
        ReadOnlySpan<byte> profileKey32,
        IdentityKey identityPublicKey,
        uint profileRevision,
        ReadOnlySpan<byte> credentialSignature64)
    {
        ArgumentNullException.ThrowIfNull(identityPublicKey);
        if (profileKey32.Length != 32) throw new ArgumentException("Profile key must be 32 bytes.", nameof(profileKey32));
        if (credentialSignature64.Length != 64) throw new ArgumentException("Credential signature must be 64 bytes.", nameof(credentialSignature64));
        if (profileRevision < 1) throw new ArgumentOutOfRangeException(nameof(profileRevision));

        _profileKeyBytes = profileKey32.ToArray();
        IdentityPublicKey = identityPublicKey;
        ProfileRevision = profileRevision;
        _signatureBytes = credentialSignature64.ToArray();
    }

    public ProfileKey CopyProfileKey() => ProfileKey.FromSpan(_profileKeyBytes);

    public static byte[] BuildSigningPayload(
        ChannelId channelId,
        PublicIdentityId memberId,
        ReadOnlySpan<byte> profileKey32,
        uint profileRevision)
    {
        var buffer = new byte[DomainSeparator.Length + 16 + 16 + 32 + 4];
        var offset = 0;
        DomainSeparator.CopyTo(buffer.AsSpan(offset)); offset += DomainSeparator.Length;
        channelId.TryWriteBytes(buffer.AsSpan(offset, 16)); offset += 16;
        memberId.ToByteArray().CopyTo(buffer.AsSpan(offset, 16)); offset += 16;
        profileKey32.CopyTo(buffer.AsSpan(offset, 32)); offset += 32;
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset, 4), profileRevision);
        return buffer;
    }

    public static GroupMemberProfileCredential CreateSigned(
        ChannelId channelId,
        PublicIdentityId memberId,
        ReadOnlySpan<byte> profileKey32,
        IdentityKey identityPublicKey,
        ReadOnlySpan<byte> identityPrivateKey32,
        uint profileRevision,
        ICryptoEngine cryptoEngine)
    {
        ArgumentNullException.ThrowIfNull(cryptoEngine);
        var payload = BuildSigningPayload(channelId, memberId, profileKey32, profileRevision);
        var sig = cryptoEngine.SignEd25519(identityPrivateKey32, payload);
        return new GroupMemberProfileCredential(profileKey32, identityPublicKey, profileRevision, sig);
    }

    public bool VerifySignature(ChannelId channelId, PublicIdentityId memberId, ICryptoEngine cryptoEngine)
    {
        ArgumentNullException.ThrowIfNull(cryptoEngine);
        var payload = BuildSigningPayload(channelId, memberId, _profileKeyBytes, ProfileRevision);
        return cryptoEngine.VerifyEd25519Signature(IdentityPublicKey, payload, _signatureBytes);
    }
}
