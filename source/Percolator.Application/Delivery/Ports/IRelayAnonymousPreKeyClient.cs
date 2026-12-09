using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Delivery.Ports;

/// <summary>
/// Unauthenticated pre-key bundle fetch against a relay. Authorization is either the
/// account-wide 16-byte delivery UAK (1:1 sealed-sender fetches) or a single-member
/// <see cref="GroupSendFullTokenBytes"/> (group-member fetches). Implemented by
/// Infrastructure in PROTO-INFRA-01.
/// </summary>
public interface IRelayAnonymousPreKeyClient
{
    Task<DomainResult<PreKeyBundle>> FetchPreKeyBundleAnonymousAsync(
        RelayEndpoint endpoint,
        PublicIdentityId targetId,
        DeviceId? deviceId,
        DeliveryToken? uak,
        GroupSendFullTokenBytes? singleMemberGroupSendToken,
        CancellationToken ct = default);
}
