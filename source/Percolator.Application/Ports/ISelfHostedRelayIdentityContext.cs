namespace Percolator.Application.Ports;

using Percolator.Domain.Identities;

/// <summary>
/// Holds the identity of the self-hosted relay currently served by the session transport
/// (single shared listener). Set when a self-hosted exchange endpoint starts, so gRPC
/// endpoints can answer relay-identity probes with the right signing key.
/// </summary>
public interface ISelfHostedRelayIdentityContext
{
    PublicIdentityId? RelayIdentityId { get; }
    void SetRelayIdentity(PublicIdentityId relayIdentityId);
    void ClearRelayIdentity();
}

public sealed class SelfHostedRelayIdentityContext : ISelfHostedRelayIdentityContext
{
    public PublicIdentityId? RelayIdentityId { get; private set; }

    public void SetRelayIdentity(PublicIdentityId relayIdentityId)
    {
        RelayIdentityId = relayIdentityId;
    }

    public void ClearRelayIdentity()
    {
        RelayIdentityId = null;
    }
}
