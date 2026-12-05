using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Ports;

/// <summary>
/// Driven port for persisting serialized native libsignal SenderKeyRecord state.
/// The channel identifier is intentionally used as libsignal's distribution identifier.
/// </summary>
public interface ISenderKeyRecordStore
{
    Task<SenderKeyRecordBytes?> LoadAsync(
        ChannelId distributionId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        CancellationToken ct = default);

    Task StoreAsync(
        ChannelId distributionId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        SenderKeyRecordBytes record,
        CancellationToken ct = default);

    Task DeleteAsync(
        ChannelId distributionId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        CancellationToken ct = default);
}
