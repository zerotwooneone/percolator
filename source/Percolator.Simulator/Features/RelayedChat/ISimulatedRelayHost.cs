using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Hosting;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.Topology;
using R3;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Simulator.Features.RelayedChat;

internal interface ISimulatedRelayHost : IAsyncDisposable
{
    SimulatedNodeId Id { get; }
    string DisplayName { get; }
    int BoundPort { get; }
    Uri BoundEndpoint { get; }
    RelayEndpoint Endpoint { get; }
    RelayHostingPolicy Policy { get; set; }
    IServiceProvider Services { get; }
    PublicIdentityId RelayIdentityId { get; }
    IdentityKey RelaySigningPublicKey { get; }
    ReadOnlyReactiveProperty<bool> IsOnline { get; }

    IRelayMailboxCapabilityStore MailboxStore { get; }
    ISimulatorRelayQueryService QueryService { get; }
    IRelayQueueChaosController ChaosController { get; }
    IExchangeRegistrationModerationService ModerationService { get; }

    int TotalHeldEnvelopeCount { get; }
    int TotalHostedOpkCount { get; }
    Observable<ExchangeDomainEvent> Events { get; }

    Task SetOnlineAsync(bool online, CancellationToken ct = default);
    Task StartAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);
}
