namespace Percolator.Application.Tests.TestDoubles;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Profiles;

public sealed class FakeInitialHandshakePayloadProvider : IInitialHandshakePayloadProvider
{
    public (AppId AppId, ReadOnlyMemory<byte> Payload)? PayloadToReturn { get; set; } =
        (AppId.Chat, new byte[] { 0x01 });

    public List<(PublicIdentityId Owner, ChannelId Channel)> Calls { get; } = [];

    public ValueTask<(AppId AppId, ReadOnlyMemory<byte> Payload)?> CreateInitialPayloadAsync(
        PublicIdentityId localIdentityId, ChannelId channelId, CancellationToken ct = default)
    {
        Calls.Add((localIdentityId, channelId));
        return ValueTask.FromResult(PayloadToReturn);
    }
}
