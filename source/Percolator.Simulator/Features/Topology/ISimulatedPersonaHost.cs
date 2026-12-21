using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Simulator.Features.RelayedChat;
using R3;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Simulator.Features.Topology;

internal interface ISimulatedPersonaHost : IAsyncDisposable
{
    SimulatedNodeId Id { get; }
    string DisplayName { get; }
    byte[] IdenticonPng { get; }
    IServiceProvider Services { get; }
    ISimulatedRelayHost? GetPrimaryLinkedRelay();

    PublicIdentityId PublicIdentityId { get; }
    IdentityKey IdentityPublicKey { get; }
    DhPublicKey SignedPreKeyPublic { get; }
    DeviceLinkProof SignedPreKeySignature { get; }

    EphemeralPrivateKey IdentityPrivateKey { get; }
    RegistrationId RegistrationId { get; }
    DeliveryToken MailboxDeliveryToken { get; }
    DrainToken MailboxDrainToken { get; }
    ISimulatedRelayHost? HomeRelay { get; }

    ProfileKey ProfileKey { get; }
    uint ProfileRevision { get; }
    bool AutoShareProfile { get; set; }
    bool AutoAcceptGroupInvites { get; set; }
    bool AllowFileTransfers { get; set; }
    bool RelayOnlyRouting { get; set; }
    bool AutoAcceptFileTransfers { get; set; }

    string NodeTempDirectory { get; }
    string NodeDownloadsDirectory { get; }

    void RotateProfileKey();
    void UpdateProfile(string newDisplayName, byte[] newIdenticonPng);
    Task<DomainResult> PublishProfileAsync(CancellationToken ct = default);
    Task<DomainResult> PublishProfileAsync(bool advanceRevision, CancellationToken ct = default);

    ReadOnlyReactiveProperty<bool> IsListening { get; }
    Task SetListeningAsync(bool isListening, CancellationToken ct = default);
    Task StopDrainAsync(CancellationToken ct = default);
    Task ResumeDrainAsync(CancellationToken ct = default);

    /// <summary>
    /// Assigns <see cref="HomeRelay"/> and records the binding in the relay directory
    /// (register-remote + link) so the drain scheduler sees it.
    /// </summary>
    Task AssignHomeRelayAsync(ISimulatedRelayHost relay, CancellationToken ct = default);
    void PinRelaySigningKey(RelayEndpoint endpoint, IdentityKey relaySigningPublicKey);

    PreKeyBundle CreatePreKeyBundle(uint? oneTimeKeyId = null);
    Task<int> DrainMailboxAsync(CancellationToken ct = default);
    ValueTask<DomainResult> IngestGroupBroadcastAsync(byte[] framedPayload, CancellationToken ct = default);

    ValueTask StartAsync(CancellationToken ct = default);
    ValueTask StopAsync(CancellationToken ct = default);
}
