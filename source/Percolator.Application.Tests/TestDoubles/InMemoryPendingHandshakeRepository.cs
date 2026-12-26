using Percolator.Application.Ingress;
using Percolator.Application.Ports;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class InMemoryPendingHandshakeRepository : IPendingHandshakeRepository
{
    private readonly Dictionary<(PublicIdentityId Recipient, PublicIdentityId Relay, PublicIdentityId Sender, uint SenderDevice), (InboundHandshakeEnvelope Envelope, DateTimeOffset CreatedAtUtc)> _pending = [];

    public Task SavePendingHandshakeAsync(PublicIdentityId recipientId, PublicIdentityId senderId, InboundHandshakeEnvelope envelope, CancellationToken ct = default)
    {
        var relayId = envelope.RelayIdentityId ?? throw new InvalidDataException("InboundHandshakeEnvelope.RelayIdentityId is required for quarantine persistence.");
        var key = (recipientId, relayId, senderId, envelope.SenderDeviceId.Value);
        if (!_pending.ContainsKey(key) && _pending.Count(e => e.Key.Recipient == recipientId && e.Key.Sender == senderId) >= IPendingHandshakeRepository.MaxPendingHandshakesPerSender)
        {
            var oldest = _pending
                .Where(e => e.Key.Recipient == recipientId && e.Key.Sender == senderId)
                .OrderBy(e => e.Value.CreatedAtUtc)
                .First().Key;
            _pending.Remove(oldest);
        }

        _pending[key] = (envelope, envelope.ReceivedAtUtc);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<InboundHandshakeEnvelope>> GetPendingHandshakesAsync(PublicIdentityId recipientId, PublicIdentityId senderId, CancellationToken ct = default)
    {
        IReadOnlyList<InboundHandshakeEnvelope> envelopes = _pending
            .Where(e => e.Key.Recipient == recipientId && e.Key.Sender == senderId)
            .OrderBy(e => e.Value.CreatedAtUtc)
            .Select(e => e.Value.Envelope)
            .ToList();
        return Task.FromResult(envelopes);
    }

    public Task DeletePendingHandshakesAsync(PublicIdentityId recipientId, PublicIdentityId senderId, CancellationToken ct = default)
    {
        foreach (var key in _pending.Keys.Where(k => k.Recipient == recipientId && k.Sender == senderId).ToList())
        {
            _pending.Remove(key);
        }

        return Task.CompletedTask;
    }
}
