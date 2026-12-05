using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Ports;

public sealed record CreatedSenderKeyDistribution(
    SenderKeyChainId ChainId,
    SenderKeyDistributionMessageBytes Message);

/// <summary>
/// Driven port wrapping native libsignal Sender Key distribution and GroupCipher operations.
/// The channel identifier is intentionally used as libsignal's distribution identifier.
/// </summary>
public interface ISignalGroupCipher
{
    Task<DomainResult<CreatedSenderKeyDistribution>> CreateDistributionMessageAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        CancellationToken ct = default);

    Task<DomainResult> ProcessDistributionMessageAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        SenderKeyDistributionMessageBytes distributionMessage,
        CancellationToken ct = default);

    Task<DomainResult<SenderKeyMessageBytes>> EncryptGroupMessageAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        ReadOnlyMemory<byte> plaintext,
        CancellationToken ct = default);

    Task<DomainResult<byte[]>> DecryptGroupMessageAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        SenderKeyMessageBytes ciphertext,
        CancellationToken ct = default);

    Task InvalidateSenderKeyAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        CancellationToken ct = default);
}
