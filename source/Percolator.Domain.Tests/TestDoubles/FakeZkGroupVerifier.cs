using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Tests.TestDoubles;

/// <summary>
/// Test double for <see cref="IZkGroupVerifier"/>. Presentations are registered up front against
/// the presenter ciphertext they should verify to, simulating real zkgroup verification where the
/// same presenter always yields the same deterministic <see cref="UuidCiphertextBytes"/>.
/// </summary>
public sealed class FakeZkGroupVerifier : IZkGroupVerifier
{
    private readonly Dictionary<string, UuidCiphertextBytes> _presenters = new();

    public bool AlwaysValid { get; set; } = true;

    public void Register(ZkPresentationBytes presentation, UuidCiphertextBytes presenterCiphertext)
    {
        _presenters[Convert.ToHexString(presentation.Span)] = presenterCiphertext;
    }

    public DomainResult<UuidCiphertextBytes> VerifyPresentation(
        ZkPresentationBytes presentation,
        ServerSecretParamsBytes serverSecretParams,
        ZkGroupPublicParams groupPublicParams,
        DateTimeOffset utcNow)
    {
        if (!AlwaysValid)
        {
            return DomainResult<UuidCiphertextBytes>.Failure(new DomainError("INVALID_ZK_PROOF", "Verification disabled."));
        }

        if (_presenters.TryGetValue(Convert.ToHexString(presentation.Span), out var ciphertext))
        {
            return DomainResult<UuidCiphertextBytes>.Success(ciphertext);
        }

        return DomainResult<UuidCiphertextBytes>.Failure(new DomainError("INVALID_ZK_PROOF", "Unregistered presentation."));
    }

    public ulong GetDefaultGroupSendEndorsementExpiration(DateTimeOffset utcNow)
    {
        // UTC-day-aligned: next midnight plus one full day, matching libsignal's default window.
        var nextMidnight = new DateTimeOffset(utcNow.Year, utcNow.Month, utcNow.Day, 0, 0, 0, TimeSpan.Zero).AddDays(1);
        return (ulong)(nextMidnight.AddDays(1).ToUnixTimeSeconds());
    }

    public DomainResult<GroupSendEndorsementsResponseBytes> IssueGroupSendEndorsements(
        ServerSecretParamsBytes serverSecretParams,
        IReadOnlyList<UuidCiphertextBytes> memberUuidCiphertexts,
        ulong expirationEpochSeconds)
    {
        if (memberUuidCiphertexts.Count == 0)
        {
            return DomainResult<GroupSendEndorsementsResponseBytes>.Failure(
                new DomainError("EMPTY_MEMBER_SET", "Cannot issue endorsements for an empty member set."));
        }

        // Deterministic fake payload: not a real zkgroup response; sufficient for domain tests
        // that only round-trip opaque bytes through the ledger.
        return DomainResult<GroupSendEndorsementsResponseBytes>.Success(
            GroupSendEndorsementsResponseBytes.FromBytesOwned(new byte[] { 0x01 }));
    }

    public bool VerifyGroupSendFullToken(
        GroupSendFullTokenBytes fullToken,
        IReadOnlyList<PublicIdentityId> recipientIds,
        DateTimeOffset utcNow,
        ServerSecretParamsBytes serverSecretParams)
    {
        return AlwaysValid && recipientIds.Count > 0;
    }
}
