using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Hosting;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Simulator.Features.RelayedChat;
using Percolator.Simulator.Features.Topology;
using R3;

namespace Percolator.Simulator.Features.Nodes;

internal sealed class ExchangeNodeFacade : IExchangeNodeFacade
{
    private readonly ISimulatedRelayHost _relayHost;
    private readonly ReactiveProperty<RelayHostingPolicy> _policy;
    private readonly Subject<ExchangeDomainEvent> _events = new();

    public SimulatedNodeId NodeId => _relayHost.Id;
    public PublicIdentityId RelayIdentityId => _relayHost.RelayIdentityId;
    public string DisplayName => _relayHost.DisplayName;
    public int BoundPort => _relayHost.BoundPort;
    public RelayEndpoint Endpoint => _relayHost.Endpoint;
    public ReadOnlyReactiveProperty<bool> IsOnline => _relayHost.IsOnline;
    public ReadOnlyReactiveProperty<RelayHostingPolicy> CurrentPolicy => _policy;
    public Observable<ExchangeDomainEvent> Events => _events;

    public ExchangeNodeFacade(ISimulatedRelayHost relayHost)
    {
        _relayHost = relayHost ?? throw new ArgumentNullException(nameof(relayHost));
        _policy = new ReactiveProperty<RelayHostingPolicy>(_relayHost.Policy);

        _relayHost.IsOnline.Subscribe(online =>
        {
            _events.OnNext(new ExchangeOnlineStateChangedEvent(RelayIdentityId, online, DateTimeOffset.UtcNow));
        });

        _relayHost.Events.Subscribe(evt =>
        {
            _events.OnNext(evt);
        });
    }

    public async Task SetOnlineAsync(bool online)
    {
        await _relayHost.SetOnlineAsync(online).ConfigureAwait(false);
    }

    public Task ApplyPolicyAsync(RelayHostingPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        _relayHost.Policy = policy;
        _policy.Value = policy;
        return Task.CompletedTask;
    }

    public async Task<IReadOnlyList<PendingRegistrationReadModel>> GetPendingRegistrationsAsync(CancellationToken ct = default)
    {
        if (!_relayHost.IsOnline.CurrentValue) return Array.Empty<PendingRegistrationReadModel>();
        var pending = await _relayHost.ModerationService.GetPendingRegistrationsAsync(RelayIdentityId, ct).ConfigureAwait(false);
        return pending.Select(p => new PendingRegistrationReadModel(
            Convert.ToHexString(p.ApplicantRoutingToken.ToByteArray()),
            p.RequestedAtUtc)).ToList();
    }

    public async Task ApproveRegistrationAsync(BlindedRoutingToken token, CancellationToken ct = default)
    {
        await _relayHost.ModerationService.ApproveAsync(RelayIdentityId, token, ct).ConfigureAwait(false);
        _events.OnNext(new ExchangeRegistrationModerationChangedEvent(RelayIdentityId, Convert.ToHexString(token.ToByteArray()), DateTimeOffset.UtcNow));
    }

    public async Task RejectRegistrationAsync(BlindedRoutingToken token, CancellationToken ct = default)
    {
        await _relayHost.ModerationService.RejectAsync(RelayIdentityId, token, ct).ConfigureAwait(false);
        _events.OnNext(new ExchangeRegistrationModerationChangedEvent(RelayIdentityId, Convert.ToHexString(token.ToByteArray()), DateTimeOffset.UtcNow));
    }

    public async Task BlockRegistrationAsync(BlindedRoutingToken token, CancellationToken ct = default)
    {
        await _relayHost.ModerationService.BlockAsync(RelayIdentityId, token, ct).ConfigureAwait(false);
        _events.OnNext(new ExchangeRegistrationModerationChangedEvent(RelayIdentityId, Convert.ToHexString(token.ToByteArray()), DateTimeOffset.UtcNow));
    }

    public async Task<IReadOnlyList<ExchangeMailboxQueueReadModel>> GetMailboxQueuesAsync(CancellationToken ct = default)
    {
        if (!_relayHost.IsOnline.CurrentValue) return Array.Empty<ExchangeMailboxQueueReadModel>();
        return await _relayHost.QueryService.GetMailboxQueuesAsync(ct).ConfigureAwait(false);
    }

    public async Task PurgeExpiredEnvelopesAsync(CancellationToken ct = default)
    {
        if (!_relayHost.IsOnline.CurrentValue) return;
        var queues = await _relayHost.QueryService.GetMailboxQueuesAsync(ct).ConfigureAwait(false);
        foreach (var q in queues)
        {
            try
            {
                var bytes = Convert.FromHexString(q.RoutingTokenHex);
                if (bytes.Length == 16)
                {
                    var token = new BlindedRoutingToken(new Guid(bytes));
                    await _relayHost.MailboxStore.PurgeMailboxAsync(token, ct).ConfigureAwait(false);
                }
            }
            catch (FormatException)
            {
                // Skip invalid tokens
            }
        }
    }

    public Task<bool> FlipMailboxEnvelopeBitAsync(BlindedRoutingToken? token = null, int byteOffset = 0)
    {
        if (!_relayHost.IsOnline.CurrentValue) return Task.FromResult(false);
        var tokenHex = token.HasValue ? Convert.ToHexString(token.Value.ToByteArray()) : null;
        var result = _relayHost.ChaosController.FlipBit(tokenHex, byteOffset);
        return Task.FromResult(result);
    }

    public Task<bool> DuplicateMailboxEnvelopeAsync(BlindedRoutingToken? token = null)
    {
        if (!_relayHost.IsOnline.CurrentValue) return Task.FromResult(false);
        var tokenHex = token.HasValue ? Convert.ToHexString(token.Value.ToByteArray()) : null;
        var result = _relayHost.ChaosController.DuplicateEnvelope(tokenHex);
        return Task.FromResult(result);
    }

    public Task<bool> ShuffleMailboxQueueAsync(BlindedRoutingToken? token = null)
    {
        if (!_relayHost.IsOnline.CurrentValue) return Task.FromResult(false);
        var result = _relayHost.ChaosController.ShuffleQueue();
        return Task.FromResult(result);
    }

    public async Task<IReadOnlyList<HostedPreKeySummaryReadModel>> GetHostedPreKeySummariesAsync(CancellationToken ct = default)
    {
        if (!_relayHost.IsOnline.CurrentValue) return Array.Empty<HostedPreKeySummaryReadModel>();
        return await _relayHost.QueryService.GetHostedPreKeySummariesAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<HostedGroupLedgerReadModel>> GetHostedGroupLedgersAsync(CancellationToken ct = default)
    {
        if (!_relayHost.IsOnline.CurrentValue) return Array.Empty<HostedGroupLedgerReadModel>();
        return await _relayHost.QueryService.GetHostedGroupLedgersAsync(ct).ConfigureAwait(false);
    }
}
