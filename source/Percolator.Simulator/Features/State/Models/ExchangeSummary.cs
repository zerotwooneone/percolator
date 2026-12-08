namespace Percolator.Simulator.Features.State.Models;

using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Simulator.Features.Topology;

public sealed record ExchangeSummary(
    SimulatedNodeId NodeId,
    PublicIdentityId RelayIdentityId,
    string DisplayName,
    string EndpointText,
    RelayEndpoint Endpoint,
    int Port,
    bool IsOnline,
    RelayRegistrationStrategy Strategy,
    int HeldEnvelopeCount,
    int MailboxCount,
    int PendingModerationCount);
