using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Simulator.Features.RelayedChat;

public sealed record SimulatorHostedPreKeyReadModel(
    uint KeyId,
    byte[] PublicKey);

public sealed record HostedPreKeySummaryReadModel(
    string RoutingTokenHex,
    int DeviceId,
    bool HasSignedPreKey,
    int OneTimePreKeyCount);

public sealed record ExchangeMailboxQueueReadModel(
    string RoutingTokenHex,
    int HeldEnvelopeCount,
    long TotalBytes,
    string OpaqueSummary);

public sealed record HostedGroupLedgerReadModel(
    string GroupIdHex,
    ulong CurrentEpoch,
    int RosterSize,
    int CommitCount);

public interface ISimulatorRelayQueryService
{
    Task<int> GetHostedOpkCountAsync(
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        CancellationToken ct = default);

    Task<bool> HasActivePreKeyAsync(
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        CancellationToken ct = default);

    Task<IReadOnlyList<SimulatorHostedPreKeyReadModel>> GetHostedOneTimePreKeysAsync(
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        CancellationToken ct = default);

    Task<IReadOnlyList<HostedPreKeySummaryReadModel>> GetHostedPreKeySummariesAsync(
        CancellationToken ct = default);

    Task<IReadOnlyList<ExchangeMailboxQueueReadModel>> GetMailboxQueuesAsync(
        CancellationToken ct = default);

    Task<IReadOnlyList<HostedGroupLedgerReadModel>> GetHostedGroupLedgersAsync(
        CancellationToken ct = default);
}
