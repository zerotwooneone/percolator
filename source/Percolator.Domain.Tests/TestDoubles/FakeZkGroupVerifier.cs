using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Security.ValueObjects;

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
}
