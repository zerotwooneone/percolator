using System.Buffers.Binary;
using System.Security.Cryptography;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Domain.Channels.ValueObjects;

public sealed class GroupMemberProfileCredential : ISensitiveSecret, IEquatable<GroupMemberProfileCredential>
{
    public const int SigningPayloadLength = 92;

    private static ReadOnlySpan<byte> DomainSeparator => "PercolatorGroupProfileV1"u8;
    private readonly byte[] _profileKeyBytes;
    private readonly byte[] _signatureBytes;
    private bool _disposed;

    public IdentityKey IdentityPublicKey { get; }
    public uint ProfileRevision { get; }
    public bool IsDisposed => _disposed;
    public ReadOnlySpan<byte> ProfileKeySpan
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _profileKeyBytes;
        }
    }

    public ReadOnlySpan<byte> CredentialSignatureSpan
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _signatureBytes;
        }
    }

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

    public ProfileKey CopyProfileKey()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return ProfileKey.FromSpan(_profileKeyBytes);
    }

    public static void WriteSigningPayload(
        ChannelId channelId,
        PublicIdentityId memberId,
        ReadOnlySpan<byte> profileKey32,
        uint profileRevision,
        Span<byte> destination92)
    {
        if (profileKey32.Length != 32) throw new ArgumentException("Profile key must be 32 bytes.", nameof(profileKey32));
        if (destination92.Length != SigningPayloadLength) throw new ArgumentException("Signing payload destination must be 92 bytes.", nameof(destination92));

        Span<byte> memberBytes = stackalloc byte[16];
        try
        {
            memberId.TryWriteBytes(memberBytes);

            var offset = 0;
            DomainSeparator.CopyTo(destination92.Slice(offset, DomainSeparator.Length)); offset += DomainSeparator.Length;
            channelId.TryWriteBytes(destination92.Slice(offset, 16)); offset += 16;
            memberBytes.CopyTo(destination92.Slice(offset, 16)); offset += 16;
            profileKey32.CopyTo(destination92.Slice(offset, 32)); offset += 32;
            BinaryPrimitives.WriteUInt32BigEndian(destination92.Slice(offset, 4), profileRevision);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(memberBytes);
        }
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
        Span<byte> payload = stackalloc byte[SigningPayloadLength];
        try
        {
            WriteSigningPayload(channelId, memberId, profileKey32, profileRevision, payload);
            var sig = cryptoEngine.SignEd25519(identityPrivateKey32, payload);
            return new GroupMemberProfileCredential(profileKey32, identityPublicKey, profileRevision, sig);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
        }
    }

    public bool VerifySignature(ChannelId channelId, PublicIdentityId memberId, ICryptoEngine cryptoEngine)
    {
        ArgumentNullException.ThrowIfNull(cryptoEngine);
        ObjectDisposedException.ThrowIf(_disposed, this);

        Span<byte> payload = stackalloc byte[SigningPayloadLength];
        try
        {
            WriteSigningPayload(channelId, memberId, _profileKeyBytes, ProfileRevision, payload);
            return cryptoEngine.VerifyEd25519Signature(IdentityPublicKey, payload, _signatureBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
        }
    }

    public void Zeroize()
    {
        if (_disposed)
        {
            return;
        }

        CryptographicOperations.ZeroMemory(_profileKeyBytes);
        CryptographicOperations.ZeroMemory(_signatureBytes);
        _disposed = true;
    }

    public void Dispose()
    {
        Zeroize();
    }

    public bool Equals(GroupMemberProfileCredential? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        return ProfileRevision == other.ProfileRevision
            && IdentityPublicKey.Equals(other.IdentityPublicKey)
            && CryptographicOperations.FixedTimeEquals(_profileKeyBytes, other._profileKeyBytes)
            && CryptographicOperations.FixedTimeEquals(_signatureBytes, other._signatureBytes);
    }

    public override bool Equals(object? obj)
    {
        return Equals(obj as GroupMemberProfileCredential);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(IdentityPublicKey, ProfileRevision);
    }
}
