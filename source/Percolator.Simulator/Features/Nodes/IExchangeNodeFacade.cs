using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Simulator.Features.RelayedChat;
using Percolator.Simulator.Features.Topology;
using R3;

namespace Percolator.Simulator.Features.Nodes;

public interface IExchangeNodeFacade
{
    SimulatedNodeId NodeId { get; }
    PublicIdentityId RelayIdentityId { get; }
    IdentityKey RelaySigningPublicKey { get; }
    string DisplayName { get; }
    int BoundPort { get; }
    RelayEndpoint Endpoint { get; }
    ReadOnlyReactiveProperty<bool> IsOnline { get; }
    ReadOnlyReactiveProperty<RelayHostingPolicy> CurrentPolicy { get; }
    Observable<ExchangeDomainEvent> Events { get; }

    Task SetOnlineAsync(bool online);
    Task ApplyPolicyAsync(RelayHostingPolicy policy);
    Task<IReadOnlyList<PendingRegistrationReadModel>> GetPendingRegistrationsAsync(CancellationToken ct = default);
    Task ApproveRegistrationAsync(PublicIdentityId applicantIdentityId, CancellationToken ct = default);
    Task RejectRegistrationAsync(PublicIdentityId applicantIdentityId, CancellationToken ct = default);
    Task BlockRegistrationAsync(PublicIdentityId applicantIdentityId, CancellationToken ct = default);

    Task<IReadOnlyList<ExchangeMailboxQueueReadModel>> GetMailboxQueuesAsync(CancellationToken ct = default);
    Task PurgeExpiredEnvelopesAsync(CancellationToken ct = default);
    Task<bool> FlipMailboxEnvelopeBitAsync(RelayDeviceAccountId? account = null, int byteOffset = 0);
    Task<bool> DuplicateMailboxEnvelopeAsync(RelayDeviceAccountId? account = null);
    Task<bool> ShuffleMailboxQueueAsync(RelayDeviceAccountId? account = null);

    Task<IReadOnlyList<HostedPreKeySummaryReadModel>> GetHostedPreKeySummariesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<HostedGroupLedgerReadModel>> GetHostedGroupLedgersAsync(CancellationToken ct = default);
}
