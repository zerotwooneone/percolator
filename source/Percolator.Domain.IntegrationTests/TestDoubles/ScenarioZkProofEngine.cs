using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.IntegrationTests.TestDoubles;

/// <summary>
/// Scenario test double backing both the prover and verifier ports with a deterministic
/// pseudo-credential scheme. A presentation embeds the presenter's 16-byte ACI directly;
/// verification extracts it and maps it to the deterministic encrypted-UUID ciphertext the
/// real zkgroup pipeline would produce (<see cref="CiphertextFor"/>). This lets scenario tests
/// exercise the exact role-set authorization matrix of the production ledger without any
/// real cryptography.
/// </summary>
public sealed class ScenarioZkProofEngine : IZkProofEngine, IZkGroupVerifier
{
    public bool ShouldFailValidation { get; set; } = false;

    /// <summary>
    /// Deterministic scenario analogue of <c>EncryptAci</c>: 49 fixed prefix bytes followed
    /// by the 16 ACI bytes — 65 bytes total, matching the real zkgroup ciphertext length.
    /// Equality of ciphertexts is equality of members, exactly like production.
    /// </summary>
    public static UuidCiphertextBytes CiphertextFor(PublicIdentityId aci)
    {
        var bytes = new byte[65];
        for (var i = 0; i < 49; i++)
        {
            bytes[i] = 0x42;
        }

        aci.ToByteArray().CopyTo(bytes, 49);
        return UuidCiphertextBytes.FromBytesOwned(bytes);
    }

    /// <summary>
    /// Produces a scenario presentation embedding the presenter's ACI. This is a test-only
    /// shortcut: production clients go through <c>PresentAuthCredential</c> on a real
    /// relay-issued credential.
    /// </summary>
    public ZkPresentationBytes CreateScenarioPresentation(PublicIdentityId presenter)
    {
        var proof = new byte[32];
        presenter.ToByteArray().CopyTo(proof, 0);
        // Marker byte so all-zero presentations cannot be smuggled in accidentally.
        proof[16] = 0xA1;
        return ZkPresentationBytes.FromBytesOwned(proof);
    }

    public DomainResult<AuthCredentialBytes> ReceiveAuthCredential(
        AuthCredentialResponseBytes response,
        PublicIdentityId aci,
        ulong redemptionTimeEpochSeconds,
        ServerPublicParamsBytes serverPublicParams)
    {
        // Scenario tests do not exercise the real issuance ceremony; the response bytes are
        // passed through as the received credential.
        return DomainResult<AuthCredentialBytes>.Success(
            AuthCredentialBytes.FromSpan(response.Span));
    }

    public ZkPresentationBytes PresentAuthCredential(
        AuthCredentialBytes credential,
        ServerPublicParamsBytes serverPublicParams,
        GroupMasterKey groupMasterKey)
    {
        return ZkPresentationBytes.FromSpan(credential.Span);
    }

    public DomainResult<UuidCiphertextBytes> VerifyPresentation(
        ZkPresentationBytes presentation,
        ServerSecretParamsBytes serverSecretParams,
        ZkGroupPublicParams groupPublicParams,
        DateTimeOffset utcNow)
    {
        if (ShouldFailValidation)
        {
            return DomainResult<UuidCiphertextBytes>.Failure(new DomainError(
                "PRESENTATION_VERIFICATION_FAILED", "Scenario verifier failure flag is set."));
        }

        var span = presentation.Span;
        if (span.Length < 17 || span[16] != 0xA1)
        {
            return DomainResult<UuidCiphertextBytes>.Failure(new DomainError(
                "PRESENTATION_VERIFICATION_FAILED", "Malformed scenario presentation."));
        }

        var aciBytes = span[..16];
        var aci = PublicIdentityId.FromBytes(aciBytes);
        return DomainResult<UuidCiphertextBytes>.Success(CiphertextFor(aci));
    }

    public ulong GetDefaultGroupSendEndorsementExpiration(DateTimeOffset utcNow) =>
        (ulong)utcNow.AddDays(1).ToUnixTimeSeconds();

    public DomainResult<GroupSendEndorsementsResponseBytes> IssueGroupSendEndorsements(
        ServerSecretParamsBytes serverSecretParams,
        IReadOnlyList<UuidCiphertextBytes> memberCiphertexts,
        ulong expirationEpochSeconds) =>
        DomainResult<GroupSendEndorsementsResponseBytes>.Success(
            GroupSendEndorsementsResponseBytes.FromBytesOwned(new byte[] { 0x01 }));

    public DomainResult<IReadOnlyList<GroupSendEndorsementBytes>> ReceiveGroupSendEndorsements(
        GroupSendEndorsementsResponseBytes response,
        IReadOnlyList<PublicIdentityId> memberIds,
        DateTimeOffset utcNow,
        GroupMasterKey groupMasterKey,
        ServerPublicParamsBytes serverPublicParams) =>
        DomainResult<IReadOnlyList<GroupSendEndorsementBytes>>.Success(
            memberIds.Select(_ => GroupSendEndorsementBytes.FromBytesOwned(new byte[] { 0x01 })).ToArray());

    public DomainResult<GroupSendEndorsementBytes> CombineGroupSendEndorsements(
        IReadOnlyList<GroupSendEndorsementBytes> endorsements) =>
        DomainResult<GroupSendEndorsementBytes>.Success(
            GroupSendEndorsementBytes.FromBytesOwned(new byte[] { 0x01 }));

    public DomainResult<GroupSendEndorsementBytes> RemoveGroupSendEndorsement(
        GroupSendEndorsementBytes combined,
        GroupSendEndorsementBytes toRemove) =>
        DomainResult<GroupSendEndorsementBytes>.Success(
            GroupSendEndorsementBytes.FromBytesOwned(new byte[] { 0x01 }));

    public DomainResult<GroupSendFullTokenBytes> CreateGroupSendFullToken(
        GroupSendEndorsementBytes endorsement,
        GroupMasterKey groupMasterKey,
        ulong expirationEpochSeconds) =>
        DomainResult<GroupSendFullTokenBytes>.Success(
            GroupSendFullTokenBytes.FromBytesOwned(new byte[] { 0x01 }));

    public DomainResult<ulong> GetGroupSendEndorsementsExpiration(
        GroupSendEndorsementsResponseBytes response) =>
        DomainResult<ulong>.Success(1UL);

    public bool VerifyGroupSendFullToken(
        GroupSendFullTokenBytes token,
        IReadOnlyList<PublicIdentityId> recipientIds,
        DateTimeOffset utcNow,
        ServerSecretParamsBytes serverSecretParams) => !ShouldFailValidation;
}
