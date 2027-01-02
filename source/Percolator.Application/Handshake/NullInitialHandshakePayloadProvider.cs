using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Profiles;

namespace Percolator.Application.Handshake;

/// <summary>
/// Default <see cref="IInitialHandshakePayloadProvider"/> for compositions with no app
/// plugin contributing an initial payload. Returning null is contractual: the initiator
/// falls back to an <c>AppId.SessionGreeting</c> no-op control frame, and the responder's
/// share-back is suppressed for greeting-less initiations.
/// </summary>
public sealed class NullInitialHandshakePayloadProvider : IInitialHandshakePayloadProvider
{
    public ValueTask<(AppId AppId, ReadOnlyMemory<byte> Payload)?> CreateInitialPayloadAsync(
        PublicIdentityId localIdentityId,
        ChannelId channelId,
        CancellationToken ct = default)
    {
        return ValueTask.FromResult<(AppId, ReadOnlyMemory<byte>)?>(null);
    }
}
