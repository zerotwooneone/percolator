// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Services;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Domain.Identities;

/// <summary>
/// Read-side facade over peer-introduction consents for the chat surface ([VM-003]) —
/// the vault repository stays behind per-call scope resolution.
/// </summary>
public interface IIntroductionQueryService
{
    /// <summary>Pending inbound introduction requests for the given persona.</summary>
    Task<IReadOnlyList<PeerIntroductionConsent>> GetPendingInboundRequestsAsync(
        PublicIdentityId localIdentityId, CancellationToken ct = default);
}
