using System;
using System.Collections.Generic;
using System.Linq;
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

internal sealed class ExchangeNodeFacade : IExchangeNodeFacade
{
    private readonly ISimulatedRelayHost _relayHost;
    private readonly ReactiveProperty<RelayHostingPolicy> _policy;
    private readonly Subject<ExchangeDomainEvent> _events = new();

    public SimulatedNodeId NodeId => _relayHost.Id;
    public PublicIdentityId RelayIdentityId => _relayHost.RelayIdentityId;
    public IdentityKey RelaySigningPublicKey => _relayHost.RelaySigningPublicKey;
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
            Convert.ToHexString(p.ApplicantIdentityId.ToByteArray()),
            p.RequestedAtUtc)).ToList();
    }

    public async Task ApproveRegistrationAsync(PublicIdentityId applicantIdentityId, CancellationToken ct = default)
    {
        await _relayHost.ModerationService.ApproveAsync(RelayIdentityId, applicantIdentityId, ct).ConfigureAwait(false);
        _events.OnNext(new ExchangeRegistrationModerationChangedEvent(RelayIdentityId, Convert.ToHexString(applicantIdentityId.ToByteArray()), DateTimeOffset.UtcNow));
    }

    public async Task RejectRegistrationAsync(PublicIdentityId applicantIdentityId, CancellationToken ct = default)
    {
        await _relayHost.ModerationService.RejectAsync(RelayIdentityId, applicantIdentityId, ct).ConfigureAwait(false);
        _events.OnNext(new ExchangeRegistrationModerationChangedEvent(RelayIdentityId, Convert.ToHexString(applicantIdentityId.ToByteArray()), DateTimeOffset.UtcNow));
    }

    public async Task BlockRegistrationAsync(PublicIdentityId applicantIdentityId, CancellationToken ct = default)
    {
        await _relayHost.ModerationService.BlockAsync(RelayIdentityId, applicantIdentityId, ct).ConfigureAwait(false);
        _events.OnNext(new ExchangeRegistrationModerationChangedEvent(RelayIdentityId, Convert.ToHexString(applicantIdentityId.ToByteArray()), DateTimeOffset.UtcNow));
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
                var parts = q.RoutingTokenHex.Split(':');
                var bytes = Convert.FromHexString(parts[0]);
                var deviceId = parts.Length > 1 && uint.TryParse(parts[1], out var devNum)
                    ? new DeviceId(devNum)
                    : DeviceId.Primary;
                if (bytes.Length == 16)
                {
                    var account = new RelayDeviceAccountId(new PublicIdentityId(new Guid(bytes)), deviceId);
                    await _relayHost.MailboxStore.PurgeMailboxAsync(account, ct).ConfigureAwait(false);
                }
            }
            catch (FormatException)
            {
                // Skip invalid tokens
            }
        }
    }

    public Task<bool> FlipMailboxEnvelopeBitAsync(RelayDeviceAccountId? account = null, int byteOffset = 0)
    {
        if (!_relayHost.IsOnline.CurrentValue) return Task.FromResult(false);
        var result = _relayHost.ChaosController.FlipBit(queueId: null, byteOffset);
        return Task.FromResult(result);
    }

    public Task<bool> DuplicateMailboxEnvelopeAsync(RelayDeviceAccountId? account = null)
    {
        if (!_relayHost.IsOnline.CurrentValue) return Task.FromResult(false);
        var result = _relayHost.ChaosController.DuplicateEnvelope(queueId: null);
        return Task.FromResult(result);
    }

    public Task<bool> ShuffleMailboxQueueAsync(RelayDeviceAccountId? account = null)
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
