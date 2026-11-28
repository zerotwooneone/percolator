namespace Percolator.Simulator.Features.State.Models;

using Percolator.Domain.Identities;
using Percolator.Simulator.Features.Topology;

public sealed record PersonaSummary(
    SimulatedNodeId NodeId,
    PublicIdentityId PublicIdentityId,
    string DisplayName,
    byte[] IdenticonPng,
    string ShortIdentityHex,
    bool IsDrainActive,
    int LinkedExchangeCount,
    int PendingRequestCount,
    int UnreadMessageCount);
