using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk.Events;
using R3;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Simulator.Features.Topology;

internal interface ISimulatedPersonaHost : IAsyncDisposable
{
    SimulatedNodeId Id { get; }
    string DisplayName { get; }
    byte[] IdenticonPng { get; }

    PublicIdentityId PublicIdentityId { get; }
    IdentityKey IdentityPublicKey { get; }

    uint ProfileRevision { get; }
    bool AutoAcceptGroupInvites { get; set; }
    bool AllowFileTransfers { get; set; }
    bool RelayOnlyRouting { get; set; }
    bool AutoAcceptFileTransfers { get; set; }

    string NodeTempDirectory { get; }
    string NodeDownloadsDirectory { get; }

    Task<DomainResult> RerollIdentityProfileAsync(string newDisplayName, byte[] newIdenticonPng, CancellationToken ct = default);
    Task<DomainResult> PublishProfileAsync(CancellationToken ct = default);
    Task<DomainResult> PublishProfileAsync(bool advanceRevision, CancellationToken ct = default);

    ReadOnlyReactiveProperty<bool> IsListening { get; }
    Task SetListeningAsync(bool isListening, CancellationToken ct = default);
    Task StopDrainAsync(CancellationToken ct = default);
    Task ResumeDrainAsync(CancellationToken ct = default);

    /// <summary>
    /// Registers event subscriptions against the persona's scoped <see cref="IEventSubscriber"/>
    /// without exposing the service provider itself.
    /// </summary>
    void RegisterEventSubscriptions(Action<IEventSubscriber> configure);

    /// <summary>
    /// Executes <paramref name="action"/> inside a scoped resolution of the persona's container,
    /// restricted to driving-port and query-port interfaces (<see cref="ISimulatorScopedPorts"/>).
    /// </summary>
    Task<TResult> ExecuteScopedAsync<TResult>(Func<ISimulatorScopedPorts, Task<TResult>> action);

    Task<int> DrainMailboxAsync(CancellationToken ct = default);

    ValueTask StartAsync(CancellationToken ct = default);
    ValueTask StopAsync(CancellationToken ct = default);
}
