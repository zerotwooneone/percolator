using Percolator.Domain.Common;

namespace Percolator.PluginSdk;

/// <summary>
/// Narrow send port for relayed 1:1 (pairwise) payloads only. Exists so services that only
/// ever send pairwise control traffic (e.g. sender-key distribution) do not depend on the
/// full group-aware egress pipeline — breaking the circular dependency between group-key
/// distribution and group egress.
/// </summary>
public interface IPairwisePayloadSender
{
    ValueTask<DomainResult> SendPairwisePayloadAsync(OutboundPayloadContext context, CancellationToken ct = default);
}
