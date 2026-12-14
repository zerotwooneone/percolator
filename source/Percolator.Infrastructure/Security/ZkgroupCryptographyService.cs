namespace Percolator.Infrastructure.Security;

using System;
using System.Security.Cryptography;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Signal.Interop;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Real Signal Groups V2 (zkgroup) cryptography adapter backed by <c>Signal.Interop</c>
/// (libsignal). Implements the client-side prover port (<see cref="IZkProofEngine"/>), the
/// relay-side verifier port (<see cref="IZkGroupVerifier"/>), and the group key-material
/// operations port (<see cref="IZkGroupCryptoOperations"/>). All native <c>SafeHandle</c>s
/// are disposed via <c>using</c> on every path. Percolator does not use phone numbers: the
/// ACI bytes are passed for both <c>aciBytes16</c> and <c>pniBytes16</c> (PNI convention).
/// </summary>
public sealed class ZkgroupCryptographyService : IZkProofEngine, IZkGroupVerifier, IZkGroupCryptoOperations
{
    private const ulong SecondsPerDay = 86400;
    private const int AciByteLength = 16;

    // -----------------------------------------------------------------------
    // IZkGroupCryptoOperations — key material generation/derivation
    // -----------------------------------------------------------------------

    public ZkGroupKeyMaterial GenerateGroupMaterial()
    {
        Span<byte> randomness = stackalloc byte[32];
        RandomNumberGenerator.Fill(randomness);

        using var secretParams = SignalCrypto.GenerateGroupSecretParams(randomness);
        using var masterKeyHandle = SignalCrypto.GetGroupMasterKey(secretParams);
        using var publicParamsHandle = SignalCrypto.GetGroupPublicParams(secretParams);

        var masterKey = GroupMasterKey.FromSpan(SignalCrypto.SerializeGroupMasterKey(masterKeyHandle));
        var publicParams = ZkGroupPublicParams.FromSpan(SignalCrypto.SerializeGroupPublicParams(publicParamsHandle));

        Span<byte> blobKeyBytes = stackalloc byte[32];
        SignalCrypto.GetBlobKey(secretParams, blobKeyBytes);
        var blobKey = BlobKey.FromSpan(blobKeyBytes);

        return new ZkGroupKeyMaterial(masterKey, publicParams, blobKey);
    }

    public ZkGroupPublicParams DerivePublicParams(GroupMasterKey masterKey)
    {
        using var masterKeyHandle = SignalCrypto.DeserializeGroupMasterKey(masterKey.Span);
        using var secretParams = SignalCrypto.DeriveGroupSecretParams(masterKeyHandle);
        using var publicParamsHandle = SignalCrypto.GetGroupPublicParams(secretParams);
        return ZkGroupPublicParams.FromSpan(SignalCrypto.SerializeGroupPublicParams(publicParamsHandle));
    }

    public BlobKey DeriveBlobKey(GroupMasterKey masterKey)
    {
        using var masterKeyHandle = SignalCrypto.DeserializeGroupMasterKey(masterKey.Span);
        using var secretParams = SignalCrypto.DeriveGroupSecretParams(masterKeyHandle);
        Span<byte> blobKeyBytes = stackalloc byte[32];
        SignalCrypto.GetBlobKey(secretParams, blobKeyBytes);
        return BlobKey.FromSpan(blobKeyBytes);
    }

    public UuidCiphertextBytes EncryptAci(GroupMasterKey masterKey, PublicIdentityId aci)
    {
        ArgumentNullException.ThrowIfNull(masterKey);

        using var masterKeyHandle = SignalCrypto.DeserializeGroupMasterKey(masterKey.Span);
        using var secretParams = SignalCrypto.DeriveGroupSecretParams(masterKeyHandle);
        var ciphertext = SignalCrypto.EncryptAci(secretParams, aci.ToByteArray());
        return UuidCiphertextBytes.FromSpan(ciphertext);
    }

    public DomainResult<PublicIdentityId> DecryptAci(GroupMasterKey masterKey, UuidCiphertextBytes ciphertext)
    {
        ArgumentNullException.ThrowIfNull(masterKey);
        ArgumentNullException.ThrowIfNull(ciphertext);

        try
        {
            using var masterKeyHandle = SignalCrypto.DeserializeGroupMasterKey(masterKey.Span);
            using var secretParams = SignalCrypto.DeriveGroupSecretParams(masterKeyHandle);
            Span<byte> aciBytes = stackalloc byte[16];
            SignalCrypto.DecryptAci(secretParams, ciphertext.Span, aciBytes);
            return DomainResult<PublicIdentityId>.Success(PublicIdentityId.FromBytes(aciBytes));
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return DomainResult<PublicIdentityId>.Failure(new DomainError(
                "ACI_DECRYPT_FAILED", $"Failed to decrypt UUID ciphertext: {ex.Message}"));
        }
    }

    // -----------------------------------------------------------------------
    // IZkProofEngine — client-side credential reception and presentation
    // -----------------------------------------------------------------------

    public DomainResult<AuthCredentialBytes> ReceiveAuthCredential(
        AuthCredentialResponseBytes response,
        PublicIdentityId aci,
        ulong redemptionTimeEpochSeconds,
        ServerPublicParamsBytes serverPublicParams)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(serverPublicParams);

        try
        {
            var aciBytes = aci.ToByteArray();
            using var responseHandle = SignalCrypto.DeserializeAuthCredentialWithPniResponse(response.Span);
            using var serverPublicHandle = SignalCrypto.DeserializeServerPublicParams(serverPublicParams.Span);
            using var credential = SignalCrypto.ReceiveAuthCredentialWithPni(
                responseHandle,
                aciBytes,
                aciBytes,
                redemptionTimeEpochSeconds,
                serverPublicHandle);

            return DomainResult<AuthCredentialBytes>.Success(
                AuthCredentialBytes.FromSpan(SignalCrypto.SerializeAuthCredentialWithPni(credential)));
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return DomainResult<AuthCredentialBytes>.Failure(new DomainError(
                "CREDENTIAL_RECEIVE_FAILED", $"Failed to receive auth credential: {ex.Message}"));
        }
    }

    public ZkPresentationBytes PresentAuthCredential(
        AuthCredentialBytes credential,
        ServerPublicParamsBytes serverPublicParams,
        GroupMasterKey groupMasterKey)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(serverPublicParams);
        ArgumentNullException.ThrowIfNull(groupMasterKey);

        using var credentialHandle = SignalCrypto.DeserializeAuthCredentialWithPni(credential.Span);
        using var serverPublicHandle = SignalCrypto.DeserializeServerPublicParams(serverPublicParams.Span);
        using var masterKeyHandle = SignalCrypto.DeserializeGroupMasterKey(groupMasterKey.Span);
        using var secretParams = SignalCrypto.DeriveGroupSecretParams(masterKeyHandle);

        Span<byte> randomness = stackalloc byte[32];
        RandomNumberGenerator.Fill(randomness);

        using var presentation = SignalCrypto.PresentAuthCredentialWithPni(
            credentialHandle,
            serverPublicHandle,
            secretParams,
            randomness);

        return ZkPresentationBytes.FromSpan(SignalCrypto.SerializeAuthCredentialWithPniPresentation(presentation));
    }

    // -----------------------------------------------------------------------
    // IZkGroupVerifier — relay-side presentation verification
    // -----------------------------------------------------------------------

    public DomainResult<UuidCiphertextBytes> VerifyPresentation(
        ZkPresentationBytes presentation,
        ServerSecretParamsBytes serverSecretParams,
        ZkGroupPublicParams groupPublicParams,
        DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(presentation);
        ArgumentNullException.ThrowIfNull(serverSecretParams);
        ArgumentNullException.ThrowIfNull(groupPublicParams);

        AuthCredentialWithPniPresentationSafeHandle? presentationHandle = null;
        ServerSecretParamsSafeHandle? serverSecretHandle = null;
        GroupPublicParamsSafeHandle? groupPublicHandle = null;
        try
        {
            presentationHandle = SignalCrypto.DeserializeAuthCredentialWithPniPresentation(presentation.Span);
            serverSecretHandle = SignalCrypto.DeserializeServerSecretParams(serverSecretParams.Span);
            groupPublicHandle = SignalCrypto.DeserializeGroupPublicParams(groupPublicParams.Span);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            presentationHandle?.Dispose();
            serverSecretHandle?.Dispose();
            groupPublicHandle?.Dispose();
            return DomainResult<UuidCiphertextBytes>.Failure(new DomainError(
                "PRESENTATION_MALFORMED", $"Failed to deserialize presentation or params: {ex.Message}"));
        }

        using (presentationHandle)
        using (serverSecretHandle)
        using (groupPublicHandle)
        {
            // 2-day redemption window: today's UTC midnight first, then yesterday's.
            var unixSeconds = (ulong)utcNow.ToUnixTimeSeconds();
            var todayMidnight = (unixSeconds / SecondsPerDay) * SecondsPerDay;

            var verified = TryVerify(presentationHandle, serverSecretHandle, groupPublicHandle, todayMidnight)
                || TryVerify(presentationHandle, serverSecretHandle, groupPublicHandle, todayMidnight - SecondsPerDay);

            if (!verified)
            {
                return DomainResult<UuidCiphertextBytes>.Failure(new DomainError(
                    "PRESENTATION_VERIFICATION_FAILED", "The zkgroup presentation failed cryptographic verification."));
            }

            var aciCiphertext = SignalCrypto.GetAciCiphertext(presentationHandle);
            return DomainResult<UuidCiphertextBytes>.Success(UuidCiphertextBytes.FromSpan(aciCiphertext));
        }
    }

    private static bool TryVerify(
        AuthCredentialWithPniPresentationSafeHandle presentation,
        ServerSecretParamsSafeHandle serverSecretParams,
        GroupPublicParamsSafeHandle groupPublicParams,
        ulong redemptionTimeEpochSeconds)
    {
        try
        {
            SignalCrypto.VerifyAuthCredentialWithPniPresentation(
                presentation,
                serverSecretParams,
                groupPublicParams,
                redemptionTimeEpochSeconds);
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    // -----------------------------------------------------------------------
    // IZkProofEngine — GroupSendEndorsement client operations
    // -----------------------------------------------------------------------

    public DomainResult<IReadOnlyList<GroupSendEndorsementBytes>> ReceiveGroupSendEndorsements(
        GroupSendEndorsementsResponseBytes response,
        IReadOnlyList<PublicIdentityId> memberIds,
        DateTimeOffset utcNow,
        GroupMasterKey groupMasterKey,
        ServerPublicParamsBytes serverPublicParams)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(memberIds);
        ArgumentNullException.ThrowIfNull(groupMasterKey);
        ArgumentNullException.ThrowIfNull(serverPublicParams);

        if (memberIds.Count == 0)
        {
            return DomainResult<IReadOnlyList<GroupSendEndorsementBytes>>.Failure(new DomainError(
                "EMPTY_GROUP_MEMBER_SET", "At least one group member is required to receive endorsements."));
        }

        try
        {
            var memberAciBytes = ConcatenateAciBytes(memberIds);
            using var masterKeyHandle = SignalCrypto.DeserializeGroupMasterKey(groupMasterKey.Span);
            using var groupSecretParams = SignalCrypto.DeriveGroupSecretParams(masterKeyHandle);
            using var serverPublicHandle = SignalCrypto.DeserializeServerPublicParams(serverPublicParams.Span);

            var endorsements = SignalCrypto.ReceiveGroupSendEndorsements(
                response.Span,
                memberAciBytes,
                (ulong)utcNow.ToUnixTimeSeconds(),
                groupSecretParams,
                serverPublicHandle);

            var result = new List<GroupSendEndorsementBytes>(endorsements.Length);
            foreach (var endorsement in endorsements)
            {
                result.Add(GroupSendEndorsementBytes.FromSpan(endorsement));
            }

            return DomainResult<IReadOnlyList<GroupSendEndorsementBytes>>.Success(result);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return DomainResult<IReadOnlyList<GroupSendEndorsementBytes>>.Failure(new DomainError(
                "GROUP_SEND_ENDORSEMENTS_RECEIVE_FAILED", $"Failed to receive group-send endorsements: {ex.Message}"));
        }
    }

    public DomainResult<GroupSendEndorsementBytes> CombineGroupSendEndorsements(
        IReadOnlyList<GroupSendEndorsementBytes> endorsements)
    {
        ArgumentNullException.ThrowIfNull(endorsements);

        if (endorsements.Count == 0)
        {
            return DomainResult<GroupSendEndorsementBytes>.Failure(new DomainError(
                "EMPTY_ENDORSEMENT_SET", "At least one endorsement is required."));
        }

        try
        {
            var rawEndorsements = endorsements.Select(e => e.Span.ToArray()).ToArray();
            var combined = SignalCrypto.CombineGroupSendEndorsements(rawEndorsements);
            return DomainResult<GroupSendEndorsementBytes>.Success(GroupSendEndorsementBytes.FromSpan(combined));
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return DomainResult<GroupSendEndorsementBytes>.Failure(new DomainError(
                "GROUP_SEND_ENDORSEMENTS_COMBINE_FAILED", $"Failed to combine group-send endorsements: {ex.Message}"));
        }
    }

    public DomainResult<GroupSendEndorsementBytes> RemoveGroupSendEndorsement(
        GroupSendEndorsementBytes combined,
        GroupSendEndorsementBytes toRemove)
    {
        ArgumentNullException.ThrowIfNull(combined);
        ArgumentNullException.ThrowIfNull(toRemove);

        try
        {
            var result = SignalCrypto.RemoveGroupSendEndorsement(combined.Span, toRemove.Span);
            return DomainResult<GroupSendEndorsementBytes>.Success(GroupSendEndorsementBytes.FromSpan(result));
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return DomainResult<GroupSendEndorsementBytes>.Failure(new DomainError(
                "GROUP_SEND_ENDORSEMENT_REMOVE_FAILED", $"Failed to remove group-send endorsement: {ex.Message}"));
        }
    }

    public DomainResult<GroupSendFullTokenBytes> CreateGroupSendFullToken(
        GroupSendEndorsementBytes endorsement,
        GroupMasterKey groupMasterKey,
        ulong expirationEpochSeconds)
    {
        ArgumentNullException.ThrowIfNull(endorsement);
        ArgumentNullException.ThrowIfNull(groupMasterKey);

        try
        {
            using var masterKeyHandle = SignalCrypto.DeserializeGroupMasterKey(groupMasterKey.Span);
            using var groupSecretParams = SignalCrypto.DeriveGroupSecretParams(masterKeyHandle);
            var token = SignalCrypto.CreateGroupSendFullToken(
                endorsement.Span,
                groupSecretParams,
                expirationEpochSeconds);
            return DomainResult<GroupSendFullTokenBytes>.Success(GroupSendFullTokenBytes.FromSpan(token));
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return DomainResult<GroupSendFullTokenBytes>.Failure(new DomainError(
                "GROUP_SEND_FULL_TOKEN_CREATE_FAILED", $"Failed to create group-send full token: {ex.Message}"));
        }
    }

    public DomainResult<ulong> GetGroupSendEndorsementsExpiration(GroupSendEndorsementsResponseBytes response)
    {
        ArgumentNullException.ThrowIfNull(response);

        try
        {
            return DomainResult<ulong>.Success(SignalCrypto.GetGroupSendEndorsementsResponseExpiration(response.Span));
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return DomainResult<ulong>.Failure(new DomainError(
                "GROUP_SEND_ENDORSEMENTS_RESPONSE_INVALID", $"Failed to read group-send endorsements expiration: {ex.Message}"));
        }
    }

    // -----------------------------------------------------------------------
    // IZkGroupVerifier — GroupSendEndorsement relay operations
    // -----------------------------------------------------------------------

    public ulong GetDefaultGroupSendEndorsementExpiration(DateTimeOffset utcNow)
    {
        return SignalCrypto.GroupSendEndorsementDefaultExpiration((ulong)utcNow.ToUnixTimeSeconds());
    }

    public DomainResult<GroupSendEndorsementsResponseBytes> IssueGroupSendEndorsements(
        ServerSecretParamsBytes serverSecretParams,
        IReadOnlyList<UuidCiphertextBytes> memberUuidCiphertexts,
        ulong expirationEpochSeconds)
    {
        ArgumentNullException.ThrowIfNull(serverSecretParams);
        ArgumentNullException.ThrowIfNull(memberUuidCiphertexts);

        if (memberUuidCiphertexts.Count == 0)
        {
            return DomainResult<GroupSendEndorsementsResponseBytes>.Failure(new DomainError(
                "EMPTY_GROUP_MEMBER_SET", "At least one member ciphertext is required to issue endorsements."));
        }

        try
        {
            var ciphertextsConcat = new byte[memberUuidCiphertexts.Count * SignalCrypto.UuidCiphertextLength];
            for (var i = 0; i < memberUuidCiphertexts.Count; i++)
            {
                ArgumentNullException.ThrowIfNull(memberUuidCiphertexts[i]);
                memberUuidCiphertexts[i].Span.CopyTo(ciphertextsConcat.AsSpan(i * SignalCrypto.UuidCiphertextLength, SignalCrypto.UuidCiphertextLength));
            }

            using var serverSecretHandle = SignalCrypto.DeserializeServerSecretParams(serverSecretParams.Span);
            Span<byte> randomness = stackalloc byte[32];
            RandomNumberGenerator.Fill(randomness);

            var response = SignalCrypto.IssueGroupSendEndorsements(
                serverSecretHandle,
                ciphertextsConcat,
                expirationEpochSeconds,
                randomness);

            return DomainResult<GroupSendEndorsementsResponseBytes>.Success(
                GroupSendEndorsementsResponseBytes.FromSpan(response));
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return DomainResult<GroupSendEndorsementsResponseBytes>.Failure(new DomainError(
                "GROUP_SEND_ENDORSEMENTS_ISSUE_FAILED", $"Failed to issue group-send endorsements: {ex.Message}"));
        }
    }

    public bool VerifyGroupSendFullToken(
        GroupSendFullTokenBytes fullToken,
        IReadOnlyList<PublicIdentityId> recipientIds,
        DateTimeOffset utcNow,
        ServerSecretParamsBytes serverSecretParams)
    {
        ArgumentNullException.ThrowIfNull(fullToken);
        ArgumentNullException.ThrowIfNull(recipientIds);
        ArgumentNullException.ThrowIfNull(serverSecretParams);

        if (recipientIds.Count == 0)
        {
            return false;
        }

        try
        {
            var recipientAciBytes = ConcatenateAciBytes(recipientIds);
            using var serverSecretHandle = SignalCrypto.DeserializeServerSecretParams(serverSecretParams.Span);
            return SignalCrypto.VerifyGroupSendFullToken(
                fullToken.Span,
                recipientAciBytes,
                (ulong)utcNow.ToUnixTimeSeconds(),
                serverSecretHandle);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    private static byte[] ConcatenateAciBytes(IReadOnlyList<PublicIdentityId> identityIds)
    {
        var result = new byte[identityIds.Count * AciByteLength];
        for (var i = 0; i < identityIds.Count; i++)
        {
            var bytes = identityIds[i].ToByteArray();
            if (bytes.Length != AciByteLength)
            {
                throw new ArgumentException("Identity identifier must serialize to exactly 16 bytes.", nameof(identityIds));
            }

            bytes.CopyTo(result.AsSpan(i * AciByteLength, AciByteLength));
        }

        return result;
    }

    // -----------------------------------------------------------------------
    // Relay server helpers — credential issuance behind the authenticated
    // IssueAuthCredential RPC. These never leave the relay host process.
    // -----------------------------------------------------------------------

    /// <summary>
    /// Generates fresh relay <c>ServerSecretParams</c>, serialized for encrypted persistence.
    /// Generated exactly once per relay identity.
    /// </summary>
    public ServerSecretParamsBytes GenerateServerSecretParams()
    {
        Span<byte> randomness = stackalloc byte[32];
        RandomNumberGenerator.Fill(randomness);

        using var secretParams = SignalCrypto.GenerateServerSecretParams(randomness);
        return ServerSecretParamsBytes.FromSpan(SignalCrypto.SerializeServerSecretParams(secretParams));
    }

    /// <summary>
    /// Derives the relay's public server parameters from persisted secret params.
    /// Transmitted to clients during credential issuance.
    /// </summary>
    public ServerPublicParamsBytes GetServerPublicParams(ServerSecretParamsBytes serverSecretParams)
    {
        ArgumentNullException.ThrowIfNull(serverSecretParams);

        using var secretHandle = SignalCrypto.DeserializeServerSecretParams(serverSecretParams.Span);
        using var publicHandle = SignalCrypto.GetServerPublicParams(secretHandle);
        return ServerPublicParamsBytes.FromSpan(SignalCrypto.SerializeServerPublicParams(publicHandle));
    }

    /// <summary>
    /// Server-side credential issuance: mints an <c>AuthCredentialWithPniResponse</c> for the
    /// given ACI at the given UTC-midnight redemption time. Percolator passes the ACI bytes
    /// for both ACI and PNI (PNI convention).
    /// </summary>
    public DomainResult<AuthCredentialResponseBytes> IssueAuthCredential(
        PublicIdentityId aci,
        ulong redemptionTimeEpochSeconds,
        ServerSecretParamsBytes serverSecretParams)
    {
        ArgumentNullException.ThrowIfNull(serverSecretParams);

        try
        {
            var aciBytes = aci.ToByteArray();
            using var secretHandle = SignalCrypto.DeserializeServerSecretParams(serverSecretParams.Span);

            Span<byte> randomness = stackalloc byte[32];
            RandomNumberGenerator.Fill(randomness);

            using var response = SignalCrypto.IssueAuthCredentialWithPni(
                aciBytes,
                aciBytes,
                redemptionTimeEpochSeconds,
                secretHandle,
                randomness);

            return DomainResult<AuthCredentialResponseBytes>.Success(
                AuthCredentialResponseBytes.FromSpan(SignalCrypto.SerializeAuthCredentialWithPniResponse(response)));
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return DomainResult<AuthCredentialResponseBytes>.Failure(new DomainError(
                "CREDENTIAL_ISSUANCE_FAILED", $"Failed to issue auth credential: {ex.Message}"));
        }
    }
}
