// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Transports.Services;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Application.Delivery;
using Percolator.Desktop.Common.Threading;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

public sealed class PendingRequestActionService : IPendingRequestActionService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IConversationListQueryService _conversationQuery;

    public PendingRequestActionService(
        IServiceScopeFactory scopeFactory,
        IRelayDirectory relayDirectory,
        IConversationListQueryService conversationQuery)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _conversationQuery = conversationQuery ?? throw new ArgumentNullException(nameof(conversationQuery));
    }

    public async Task<bool> IsRelayLinkedForPersonaAsync(
        PublicIdentityId personaId, RelayEndpoint endpoint, CancellationToken ct = default)
    {
        var entries = await OffUiThread.RunAsync(t => _relayDirectory.ListAsync(t), ct)
            .ConfigureAwait(false);
        var entry = entries.FirstOrDefault(r => string.Equals(
            r.Endpoint.Value, endpoint.Value, StringComparison.OrdinalIgnoreCase));
        return entry != null && entry.LinkedOwnerIdentityIds.Contains(personaId);
    }

    public async Task<DomainResult<RelayDirectoryEntry>> LinkRemoteRelayAsync(
        PublicIdentityId personaId, RelayEndpoint endpoint, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        return await OffUiThread.RunAsync(
            t => scope.ServiceProvider.GetRequiredService<IRelayLinkWorkflow>()
                .LinkAndBootstrapRemoteRelayAsync(personaId, DeviceId.Primary, endpoint, ct: t),
            ct).ConfigureAwait(false);
    }

    public async Task<ConversationSummaryReadModel?> FindDirectChannelForPeerAsync(
        PublicIdentityId personaId, PublicIdentityId peerId, ulong timestampMs, CancellationToken ct = default)
    {
        var conversations = await OffUiThread.RunAsync(
            t => _conversationQuery.GetConversationsAsync(personaId, timestampMs, t), ct)
            .ConfigureAwait(false);
        return conversations.FirstOrDefault(c => c.RemotePeerId == peerId);
    }
}
