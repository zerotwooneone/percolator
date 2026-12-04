namespace Percolator.Infrastructure.Tests.Security;

using System;
using System.Security.Cryptography;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Security;

[TestFixture]
public sealed class ZkgroupCryptographyServiceTests
{
    private readonly ZkgroupCryptographyService _service = new();

    private static readonly EncryptedEntriesBlob RosterBlob =
        EncryptedEntriesBlob.FromSpan(new byte[] { 1, 2, 3 });

    private static ZkGroupPublicParams PublicParams => ZkGroupPublicParams.FromSpan(new byte[32]);

    private static ZkPresentationBytes GeneratePresentation(
        ZkgroupCryptographyService service,
        uint epoch,
        byte[] challenge,
        ZkProofClass proofClass)
    {
        byte[] groupMasterSecret = new byte[32];
        RandomNumberGenerator.Fill(groupMasterSecret);
        byte[] authCredentialMac = new byte[32];
        RandomNumberGenerator.Fill(authCredentialMac);

        return service.GenerateGroupPresentation(epoch, challenge, groupMasterSecret, authCredentialMac, proofClass);
    }

    [Test]
    public void VerifyMemberPresentation_ValidProof_ReturnsTrue()
    {
        uint epoch = 42;
        byte[] challenge = "random-group-transcript-challenge-data"u8.ToArray();

        var presentation = GeneratePresentation(_service, epoch, challenge, ZkProofClass.ActiveMember);

        _service.VerifyMemberPresentation(
            new EpochNumber(epoch),
            presentation,
            challenge,
            PublicParams).Should().BeTrue();
    }

    [Test]
    public void VerifyMemberPresentation_WrongEpochOrTamperedChallenge_ReturnsFalse()
    {
        uint epoch = 10;
        byte[] challenge1 = "challenge-alpha"u8.ToArray();
        byte[] challenge2 = "challenge-beta"u8.ToArray();

        var presentation = GeneratePresentation(_service, epoch, challenge1, ZkProofClass.ActiveMember);

        // Wrong epoch
        _service.VerifyMemberPresentation(
            new EpochNumber(epoch + 1),
            presentation,
            challenge1,
            PublicParams).Should().BeFalse();

        // Tampered challenge
        _service.VerifyMemberPresentation(
            new EpochNumber(epoch),
            presentation,
            challenge2,
            PublicParams).Should().BeFalse();
    }

    [Test]
    public void VerifyMemberPresentation_ForgedSignature_ReturnsFalse()
    {
        uint epoch = 15;
        byte[] challenge = "challenge-integrity"u8.ToArray();

        var presentation = GeneratePresentation(_service, epoch, challenge, ZkProofClass.ActiveMember);

        // Mutate a signature byte (signature occupies [73..137))
        byte[] forged = presentation.Span.ToArray();
        forged[80] ^= 0xFF;

        _service.VerifyMemberPresentation(
            new EpochNumber(epoch),
            ZkPresentationBytes.FromSpan(forged),
            challenge,
            PublicParams).Should().BeFalse();
    }

    [Test]
    public void VerifyMemberPresentation_ZeroedPublicKeyAndSignature_ReturnsFalse()
    {
        uint epoch = 20;
        byte[] challenge = "challenge-zero-tag"u8.ToArray();

        var presentation = GeneratePresentation(_service, epoch, challenge, ZkProofClass.ActiveMember);

        // Zero out public key and signature region
        byte[] zeroed = presentation.Span.ToArray();
        Array.Clear(zeroed, 41, zeroed.Length - 41);

        _service.VerifyMemberPresentation(
            new EpochNumber(epoch),
            ZkPresentationBytes.FromSpan(zeroed),
            challenge,
            PublicParams).Should().BeFalse();
    }

    [Test]
    public void ZkGroupPublicParams_EmptyBytes_ThrowsArgumentException()
    {
        var act = () => ZkGroupPublicParams.FromSpan([]);
        act.Should().Throw<ArgumentException>()
            .WithMessage("*length in range*");
    }

    [Test]
    public void VerifyMemberPresentation_InvalidMagicOrLength_ReturnsFalse()
    {
        uint epoch = 7;
        byte[] challenge = "challenge-magic"u8.ToArray();

        var presentation = GeneratePresentation(_service, epoch, challenge, ZkProofClass.ActiveMember);

        // Corrupt magic
        byte[] corruptMagic = presentation.Span.ToArray();
        corruptMagic[0] ^= 0xAA;
        _service.VerifyMemberPresentation(
            new EpochNumber(epoch),
            ZkPresentationBytes.FromSpan(corruptMagic),
            challenge,
            PublicParams).Should().BeFalse();

        // Too short
        _service.VerifyMemberPresentation(
            new EpochNumber(epoch),
            ZkPresentationBytes.FromSpan(new byte[100]),
            challenge,
            PublicParams).Should().BeFalse();
    }

    [Test]
    public void VerifyMutationPresentation_AdminProofPassesAdminMutations()
    {
        uint epoch = 3;
        byte[] challenge = "mutation-challenge"u8.ToArray();

        var presentation = GeneratePresentation(_service, epoch, challenge, ZkProofClass.Admin);

        foreach (var kind in new[]
        {
            GroupLedgerMutationKind.AddPending,
            GroupLedgerMutationKind.DeleteMember,
            GroupLedgerMutationKind.ModifyTitle
        })
        {
            _service.VerifyMutationPresentation(
                new EpochNumber(epoch),
                presentation,
                challenge,
                PublicParams,
                RosterBlob,
                kind).Should().BeTrue($"{kind} requires the Admin proof class");
        }
    }

    [Test]
    public void VerifyMutationPresentation_PendingMemberProofPassesSelfServiceMutations()
    {
        uint epoch = 3;
        byte[] challenge = "mutation-challenge"u8.ToArray();

        var presentation = GeneratePresentation(_service, epoch, challenge, ZkProofClass.PendingMember);

        foreach (var kind in new[]
        {
            GroupLedgerMutationKind.PromotePending,
            GroupLedgerMutationKind.DeletePending
        })
        {
            _service.VerifyMutationPresentation(
                new EpochNumber(epoch),
                presentation,
                challenge,
                PublicParams,
                RosterBlob,
                kind).Should().BeTrue($"{kind} requires the PendingMember proof class");
        }
    }

    [Test]
    public void VerifyMutationPresentation_WrongProofClass_IsRejected()
    {
        uint epoch = 3;
        byte[] challenge = "mutation-challenge"u8.ToArray();

        // A pending member must never evict members or rename the group on the relay.
        var pendingPresentation = GeneratePresentation(_service, epoch, challenge, ZkProofClass.PendingMember);
        _service.VerifyMutationPresentation(
            new EpochNumber(epoch),
            pendingPresentation,
            challenge,
            PublicParams,
            RosterBlob,
            GroupLedgerMutationKind.DeleteMember).Should().BeFalse();

        // An active member cannot perform pending-member self-service mutations.
        var activePresentation = GeneratePresentation(_service, epoch, challenge, ZkProofClass.ActiveMember);
        _service.VerifyMutationPresentation(
            new EpochNumber(epoch),
            activePresentation,
            challenge,
            PublicParams,
            RosterBlob,
            GroupLedgerMutationKind.PromotePending).Should().BeFalse();
    }

    [Test]
    public void VerifyMemberPresentation_TamperedClassByte_ReturnsFalse()
    {
        uint epoch = 9;
        byte[] challenge = "class-binding-challenge"u8.ToArray();

        // Generate an admin proof, then flip the class byte to PendingMember.
        // The signature no longer matches because the class is inside the signed transcript.
        var presentation = GeneratePresentation(_service, epoch, challenge, ZkProofClass.Admin);
        byte[] tampered = presentation.Span.ToArray();
        tampered[40] = (byte)ZkProofClass.PendingMember;

        _service.VerifyMutationPresentation(
            new EpochNumber(epoch),
            ZkPresentationBytes.FromSpan(tampered),
            challenge,
            PublicParams,
            RosterBlob,
            GroupLedgerMutationKind.PromotePending).Should().BeFalse();
    }
}
