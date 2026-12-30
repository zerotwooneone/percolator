using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.Infrastructure.Channels;

public sealed class ChannelRelayLookup : IChannelRelayLookup
{
    private readonly IChannelRepository _channelRepository;
    private readonly IRelayRegistrationRepository _relayRegistrationRepository;

    public ChannelRelayLookup(
        IChannelRepository channelRepository,
        IRelayRegistrationRepository relayRegistrationRepository)
    {
        _channelRepository = channelRepository ?? throw new ArgumentNullException(nameof(channelRepository));
        _relayRegistrationRepository = relayRegistrationRepository ?? throw new ArgumentNullException(nameof(relayRegistrationRepository));
    }

    public async ValueTask<DomainResult<RelayEndpoint>> ResolveRelayAsync(ChannelId channelId, CancellationToken ct = default)
    {
        var directChannel = await _channelRepository.GetDirectByIdAsync(channelId, ct).ConfigureAwait(false);

        var relayIdentityId = directChannel?.RelayIdentityId;
        var relayEndpointHint = directChannel?.RelayEndpoint;
        if (directChannel == null)
        {
            var groupChannel = await _channelRepository.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
            relayIdentityId = groupChannel?.RelayIdentityId;
            relayEndpointHint = groupChannel?.RelayEndpoint;
        }

        if (relayIdentityId is { } anchoredRelayId)
        {
            var registration = await _relayRegistrationRepository.GetByIdAsync(anchoredRelayId, ct).ConfigureAwait(false);
            if (registration != null)
            {
                return DomainResult<RelayEndpoint>.Success(registration.Endpoint);
            }
        }

        if (relayEndpointHint != null)
        {
            return DomainResult<RelayEndpoint>.Success(relayEndpointHint);
        }

        return DomainResult<RelayEndpoint>.Failure(new DomainError(
            "CHANNEL_RELAY_UNAVAILABLE",
            $"No relay is anchored to channel {channelId}."));
    }
}
