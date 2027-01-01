# Forget-Peer → Re-Handshake Integration Test & Remediation Plan

Scenario: A and B handshake + chat; A deletes B (`IPeerDeletionWorkflow.DeletePeerAsync`);
A re-handshakes with B. Currently broken: both sides complete the crypto handshake,
but A's channel/contact stay `PendingAcceptance`/`PendingOutbound` forever.

All paths below are relative to `source/`. Run commands from the worktree root
(`C:\Users\squir\source\repos\percolator\forget-integration`).

---

## Refinement Status Gate

- [x] Lens 1: Scope & Feature Slice Framing (Status: Approved)
- [x] Lens 2: Onion Architecture & Primitive Obsession (Status: Approved — `InvitationProvenance` enum, no flag args; change confined to `HandshakeResponder`; domain layer untouched)
- [x] Lens 3: Threat Modeling & Security Posture (Status: Approved — share-back is approval-gated; `DEC-GREETING-CONSENT-STAGING` and block indistinguishability preserved)
- [x] Lens 4: High-Value, Low-Brittle Unit Test Design (Status: Approved — observable outcomes only)
- [x] Lens 5: Cross-Layer Infrastructure Alignment (Status: Approved — no new ports or schema; reuses `IPayloadSender`/`IInitialHandshakePayloadProvider` bindings)
- [x] Implementation Gate: UNLOCKED — root cause and fix direction confirmed by the user with the libsignal `tahini.rs`/`session_management.rs` mapping.

---

## 1. Root cause (fixed facts — do not re-derive)

- `SqlitePeerDeletionWorkflow.DeletePeerAsync` (`Percolator.Infrastructure.Sqlite/Persistence/Workflows/SqlitePeerDeletionWorkflow.cs:81-145`) deletes A's contacts, channels, messages, sessions, pending handshakes, outbox jobs, `PeerMailboxRouting`, device registrations, profiles — but **retains `PeerIdentityKeyPins`**.
- A's re-handshake succeeds: `PersistOutboundIntentAsync` recreates `PeerContact(PendingOutbound)` + `DirectChannel(PendingAcceptance)`; `HandshakeInitiator` sends a PreKey handshake with the `ProfileCapability` 0-RTT payload. Pin check → `MatchedExisting`.
- B's `HandshakeResponder.ProcessActiveInvitationAsync` (`Percolator.Application/Handshake/HandshakeResponder.cs:~273`) Case-2 fresh initiation installs A's new session `Active` (`DecidePeerInitiationPlacement` short-circuits on `IsKnownByPeer`, always true for B's `Remote`-origin session). **B's crypto layer is already correct.**
- **Gap:** A's pending side activates only via `InboundIngressPipeline.TryActivatePendingOutboundChannelAndContactAsync` (`Percolator.Application/Ingress/InboundIngressPipeline.cs:590-650`), which fires only on an authenticated ratchet message *from B*. The only producer of that turn is the share-back inside `InboundConnectionWorkflow.AcceptRequestAsync` (`Percolator.Application/Connections/InboundConnectionWorkflow.cs:171-197`), which runs only in the quarantine→approval ceremony. B's contact for A is already `Active` → no ceremony → no share-back → A stuck. A's `PeerMailboxRouting` for B is also only repopulated by that share-back.
- Fix (Signal `tahini` parity, user-approved): on a Case-2 fresh initiation over a non-quarantined contact on the direct path, B sends the same `ProfileCapability` share-back — delivering B's profile key/UAK, triggering A's turn-activation, clearing A's `pending_pre_key`.

## 2. File touch-list

| File | Change |
| :--- | :--- |
| `Percolator.ApplicationIntegrationTests/Harness/TestPersonaNode.cs` | Add `ForgetPeerAsync`, `BlockPeerAsync`, `RejectContactRequestAsync`, `GetPeerContactAsync`, `GetDirectChannelStatusAsync`, `GetPeerRoutingCapabilityAsync`, `GetRatchetSessionRecordAsync`, `GetPendingHandshakeCountAsync`, `AssertPeerForgottenAsync`, `WaitForContactStateAsync` |
| `Percolator.ApplicationIntegrationTests/Scenarios/PeerForgetAndRehandshakeIntegrationTests.cs` | **New file** — one long lifecycle test (6 phases), `[TestCase(Sqlite)]`/`[TestCase(Postgres)]` |
| `Percolator.Application/Handshake/HandshakeResponder.cs` | IMP-2a share-back + `InvitationProvenance` param; IMP-2c `Rejected` quarantine |
| `Percolator.Application.Tests/TestDoubles/FakeInitialHandshakePayloadProvider.cs` | **New file** — fake for `IInitialHandshakePayloadProvider` |
| `Percolator.Application.Tests/Handshake/HandshakeServiceTests.cs` | Inject new ctor deps; 6 new tests; 1 assert added to existing co-member test |
| `Percolator.Application.Tests/Ingress/AppHostPipelineTests.cs` | Update `new HandshakeResponder(...)` ctor call (:111-128) — append `_payloadSender`, `new FakeInitialHandshakePayloadProvider()`, `NullLogger<HandshakeResponder>.Instance`. No `SentPayloads` asserts exist there today; fresh-initiation scenarios in this suite will now also emit a share-back — verify no test counts payloads |
| `Percolator.Application/Design.md` | Append decision entry `DEC-REHANDSHAKE-SHARE-BACK` (item 6) |

No DI changes: `AddScoped<IHandshakeResponder, HandshakeResponder>` (`ApplicationServiceCollectionExtensions.cs:37`) auto-resolves; `IPairwisePayloadSender` → `PairwisePayloadSender` (`InfrastructureServiceCollectionExtensions.cs:126`, `ApplicationServiceCollectionExtensions.cs:40`) — the narrow port for `RelayedOneToOne` sends, so the responder doesn't pull in the group-aware `OutboundEgressPipeline` (`IPayloadSender`); `IInitialHandshakePayloadProvider` already injected by `InboundConnectionWorkflow`; `ILogger<T>` via logging.

---

## 3. Implementation steps (execute in order)

### IMP-1a — `Harness/TestPersonaNode.cs`: helpers

Add usings (top of file): `using FluentAssertions;`, `using Percolator.PluginSdk.Profiles;`, `using Percolator.Domain.Security.Model;` (for `DirectRatchetSessionRecord`).
(`Percolator.Application.Connections` — `IPeerDeletionWorkflow`, `IInboundConnectionWorkflow`; `Percolator.Application.Ports` — `IRatchetSessionRepository`, `IPendingHandshakeRepository`, `IPeerDeviceRegistrationStore`, `IPeerIdentityKeyPinStore`; `Percolator.Domain.Channels.Ports` — `IChannelRepository`; `Percolator.Domain.Identities.Ports` — `IPeerContactRepository` are already imported.)

Add these methods (place near `ApproveContactAsync` ~:417):

```csharp
public async Task ForgetPeerAsync(PublicIdentityId peerId)
{
    using var scope = Services.CreateScope();
    var workflow = scope.ServiceProvider.GetRequiredService<IPeerDeletionWorkflow>();
    var result = await workflow.DeletePeerAsync(IdentityId, peerId).ConfigureAwait(false);
    if (result.IsFailure)
    {
        throw new InvalidOperationException($"DeletePeerAsync failed: {result.Error.Code} {result.Error.Description}");
    }
}

public async Task BlockPeerAsync(PublicIdentityId peerId)
{
    using var scope = Services.CreateScope();
    var workflow = scope.ServiceProvider.GetRequiredService<IPeerDeletionWorkflow>();
    var result = await workflow.BlockPeerAsync(IdentityId, peerId).ConfigureAwait(false);
    if (result.IsFailure)
    {
        throw new InvalidOperationException($"BlockPeerAsync failed: {result.Error.Code} {result.Error.Description}");
    }
}

// Route through IInboundConnectionWorkflow (same port ApproveContactAsync uses):
// the workflow deletes quarantined pending-handshake envelopes before rejecting —
// calling IContactRequestCoordinator directly would leak the stale envelope, and a
// later approval's CompletePendingHandshakeAsync would then iterate both the stale
// rejected envelope and the new one.
public async Task RejectContactRequestAsync(PublicIdentityId peerId, bool block = false)
{
    using var scope = Services.CreateScope();
    var workflow = scope.ServiceProvider.GetRequiredService<IInboundConnectionWorkflow>();
    var result = block
        ? await workflow.BlockRequestAsync(IdentityId, peerId).ConfigureAwait(false)
        : await workflow.RejectRequestAsync(IdentityId, peerId).ConfigureAwait(false);
    if (result.IsFailure)
    {
        throw new InvalidOperationException($"{(block ? "Block" : "Reject")}RequestAsync failed: {result.Error.Code} {result.Error.Description}");
    }
}

public async Task<PeerContact?> GetPeerContactAsync(PublicIdentityId peerId)
{
    using var scope = Services.CreateScope();
    var contactRepo = scope.ServiceProvider.GetRequiredService<IPeerContactRepository>();
    return await contactRepo.GetByPeerIdAsync(IdentityId, peerId).ConfigureAwait(false);
}

public async Task<DirectChannelStatus?> GetDirectChannelStatusAsync(ChannelId channelId)
{
    using var scope = Services.CreateScope();
    var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
    var channel = await channelRepo.GetDirectByIdAsync(channelId).ConfigureAwait(false);
    return channel?.Status;
}

public async Task<PeerMailboxRoutingCapability?> GetPeerRoutingCapabilityAsync(PublicIdentityId peerId)
{
    using var scope = Services.CreateScope();
    var routingRepo = scope.ServiceProvider.GetRequiredService<IPeerMailboxRoutingRepository>();
    return await routingRepo.GetByPeerIdAsync(IdentityId, peerId).ConfigureAwait(false);
}

public async Task<DirectRatchetSessionRecord?> GetRatchetSessionRecordAsync(PublicIdentityId peerId, PublicIdentityId relayIdentityId)
{
    using var scope = Services.CreateScope();
    var sessionRepo = scope.ServiceProvider.GetRequiredService<IRatchetSessionRepository>();
    return await sessionRepo.GetRecordAsync(IdentityId, DeviceId, peerId, DeviceId.Primary, relayIdentityId).ConfigureAwait(false);
}

public async Task<int> GetPendingHandshakeCountAsync(PublicIdentityId peerId)
{
    using var scope = Services.CreateScope();
    var pendingRepo = scope.ServiceProvider.GetRequiredService<IPendingHandshakeRepository>();
    return (await pendingRepo.GetPendingHandshakesAsync(IdentityId, peerId).ConfigureAwait(false)).Count;
}

public async Task AssertPeerForgottenAsync(PublicIdentityId peerId, PublicIdentityId relayIdentityId)
{
    using var scope = Services.CreateScope();
    var contactRepo = scope.ServiceProvider.GetRequiredService<IPeerContactRepository>();
    var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
    var sessionRepo = scope.ServiceProvider.GetRequiredService<IRatchetSessionRepository>();
    var routingRepo = scope.ServiceProvider.GetRequiredService<IPeerMailboxRoutingRepository>();
    var deviceStore = scope.ServiceProvider.GetRequiredService<IPeerDeviceRegistrationStore>();
    var pinStore = scope.ServiceProvider.GetRequiredService<IPeerIdentityKeyPinStore>();

    (await contactRepo.GetByPeerIdAsync(IdentityId, peerId).ConfigureAwait(false))
        .Should().BeNull("forget deletes the PeerContact row");
    (await channelRepo.GetDirectByPeerAsync(IdentityId, peerId).ConfigureAwait(false))
        .Should().BeNull("forget deletes the DirectChannel row");
    (await sessionRepo.GetRecordAsync(IdentityId, DeviceId, peerId, DeviceId.Primary, relayIdentityId).ConfigureAwait(false))
        .Should().BeNull("forget deletes the ratchet session record");
    (await routingRepo.GetByPeerIdAsync(IdentityId, peerId).ConfigureAwait(false))
        .Should().BeNull("forget deletes the peer mailbox routing capability");
    (await deviceStore.GetDeviceMapAsync(IdentityId, peerId, relayIdentityId).ConfigureAwait(false))
        .Should().BeEmpty("forget deletes peer device registrations");
    (await pinStore.GetPinnedKeyAsync(IdentityId, peerId).ConfigureAwait(false))
        .Should().NotBeNull("identity key pins are retained so a re-added contact cannot silently swap keys");
}
```

### IMP-1b — `Harness/TestPersonaNode.cs`: `WaitForContactStateAsync`

Add (place near `WaitForChannelStatusAsync` ~:714; same poll+timer shape):

```csharp
public async Task<ContactState> WaitForContactStateAsync(PublicIdentityId peerId, ContactState target, TimeSpan timeout)
{
    using var cts = new CancellationTokenSource(timeout);
    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
    while (!cts.IsCancellationRequested)
    {
        using var scope = Services.CreateScope();
        var contactRepo = scope.ServiceProvider.GetRequiredService<IPeerContactRepository>();
        var contact = await contactRepo.GetByPeerIdAsync(IdentityId, peerId).ConfigureAwait(false);
        if (contact != null && contact.State == target)
        {
            return contact.State;
        }

        try
        {
            if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
        }
        catch (OperationCanceledException)
        {
            break;
        }
    }

    throw new TimeoutException($"Timed out waiting for contact {peerId.Value} to reach {target}.");
}
```

### IMP-1c — `Scenarios/PeerForgetAndRehandshakeIntegrationTests.cs` (new file)

One long scenario test matching the repo convention (cf. `MultiDevice_...` /
`MultiRelay_...`): single persona bootstrap, six ordered phases, labeled assertion
messages for diagnosability. Phase 3 is the RED assertion — pre-fix the test must
fail there (nothing on B produces the activation turn). `[TestCase(Sqlite)]` +
`[TestCase(Postgres)]` covers both relay legs in one method.

```csharp
namespace Percolator.ApplicationIntegrationTests.Scenarios;

using System;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.ApplicationIntegrationTests.Harness;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities.Model;

[TestFixture]
public sealed class PeerForgetAndRehandshakeIntegrationTests
{
    // Phases: baseline chat → forget → re-handshake (THE REPRO) → forget →
    // forgotten-peer-initiates quarantine → block silence → reject restage.
    // PRE-FIX this must fail at Phase 3's WaitForChannelStatusAsync.
    [TestCase(RelayPersistenceProvider.Sqlite)]
    [TestCase(RelayPersistenceProvider.Postgres)]
    public async Task PeerLifecycle_Forget_Rehandshake_Quarantine_Blocked_And_RejectRestage(
        RelayPersistenceProvider provider)
    {
        var postgresOptions = await TestRelayServerBootstrap.ResolvePostgresOptionsAsync(provider).ConfigureAwait(false);
        await using var topology = new TestNetworkTopology();
        var relay = await topology.CreateRelayAsync(postgresOptions: postgresOptions).ConfigureAwait(false);
        var alice = await topology.Persona("Alice").LinkedTo(relay).BuildAsync().ConfigureAwait(false);
        var bob = await topology.Persona("Bob").LinkedTo(relay).BuildAsync().ConfigureAwait(false);
        var carol = await topology.Persona("Carol").LinkedTo(relay).BuildAsync().ConfigureAwait(false);

        // === Phase 1: baseline connect + chat ===
        var aliceBob = await topology.ConnectViaInviteUrlAsync(alice, bob, relay, syncProfiles: false).ConfigureAwait(false);
        await aliceBob.SendAndAwaitAsync(alice, "before-forget").ConfigureAwait(false);
        await aliceBob.SendAndAwaitAsync(bob, "ack").ConfigureAwait(false);

        // === Phase 2: Alice forgets Bob — A purged, B untouched ===
        await alice.ForgetPeerAsync(bob.IdentityId).ConfigureAwait(false);
        await alice.AssertPeerForgottenAsync(bob.IdentityId, relay.RelayIdentityId).ConfigureAwait(false);
        (await bob.GetDirectChannelStatusAsync(aliceBob.ChannelFor(bob)).ConfigureAwait(false))
            .Should().Be(DirectChannelStatus.Active, "B's channel is untouched by A's forget");
        (await bob.GetPeerContactAsync(alice.IdentityId).ConfigureAwait(false))!.State
            .Should().Be(ContactState.Active, "B's contact is untouched by A's forget");

        // === Phase 3: A re-handshakes — THE REPRO ===
        // Inline steps — NOT ConnectViaInviteUrlAsync, whose unconditional
        // ShareProfileOrCapabilityAsync (DirectChatScenarioDriver.cs:91) masks the defect.
        var inviteUri = await bob.CreateInvitationAsync(relay.Endpoint).ConfigureAwait(false);
        var aliceChannelId = await alice.ConnectWithInvitationAsync(inviteUri).ConfigureAwait(false);
        aliceChannelId.Should().Be(aliceBob.ChannelFor(alice));
        await alice.WaitForChannelStatusAsync(aliceChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        await alice.WaitForContactStateAsync(bob.IdentityId, ContactState.Active, TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        // The share-back's observable payload effects: A's routing capability is
        // repopulated; B's pre-forget session is archived (in-flight decrypts still work).
        (await alice.GetPeerRoutingCapabilityAsync(bob.IdentityId).ConfigureAwait(false))
            .Should().NotBeNull("B's share-back repopulates A's PeerMailboxRouting (UAK/delivery token)");
        var bobRecord = await bob.GetRatchetSessionRecordAsync(alice.IdentityId, relay.RelayIdentityId).ConfigureAwait(false);
        bobRecord!.ActiveSession.Should().NotBeNull();
        bobRecord.ArchivedSessions.Should().HaveCount(1, "the pre-forget session is archived");

        await aliceBob.SendAndAwaitAsync(alice, "a-after-rehandshake").ConfigureAwait(false);
        await aliceBob.SendAndAwaitAsync(bob, "b-after-rehandshake").ConfigureAwait(false);

        // === Phase 4: forgotten peer initiates inbound → quarantine ceremony ===
        await alice.ForgetPeerAsync(bob.IdentityId).ConfigureAwait(false);
        await bob.ForgetPeerAsync(alice.IdentityId).ConfigureAwait(false); // clean initiation from Bob
        var inviteUri2 = await alice.CreateInvitationAsync(relay.Endpoint).ConfigureAwait(false);
        var bobChannelId = await bob.ConnectWithInvitationAsync(inviteUri2).ConfigureAwait(false);
        await alice.WaitForInboundContactRequestAsync(TimeSpan.FromSeconds(10), bob.IdentityId).ConfigureAwait(false);
        await alice.ApproveContactAsync(bob.IdentityId).ConfigureAwait(false);
        var aliceBobChannelId = ChannelId.DeterministicForDirect(alice.IdentityId, bob.IdentityId, relay.RelayIdentityId);
        await alice.WaitForChannelStatusAsync(aliceBobChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        await bob.WaitForChannelStatusAsync(bobChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        await aliceBob.SendAndAwaitAsync(alice, "a-after-approval").ConfigureAwait(false);
        await aliceBob.SendAndAwaitAsync(bob, "b-after-approval").ConfigureAwait(false);

        // === Phase 5: blocked initiator → CONTACT_BLOCKED, zero share-back ===
        await alice.BlockPeerAsync(bob.IdentityId).ConfigureAwait(false); // contact → TrustLevel.Blocked
        await bob.ForgetPeerAsync(alice.IdentityId).ConfigureAwait(false);
        var inviteUri3 = await alice.CreateInvitationAsync(relay.Endpoint).ConfigureAwait(false);
        var bobBlockedChannelId = await bob.ConnectWithInvitationAsync(inviteUri3).ConfigureAwait(false);

        // One short negative wait (any staged request would fire the event), then
        // assert observable state directly — keeps each provider leg to ~3s of settling.
        Assert.ThrowsAsync<TimeoutException>(
            () => alice.WaitForInboundContactRequestAsync(TimeSpan.FromSeconds(3), bob.IdentityId));
        (await alice.GetPendingHandshakeCountAsync(bob.IdentityId).ConfigureAwait(false))
            .Should().Be(0, "a blocked sender stages no pending handshake");
        (await alice.GetPeerContactAsync(bob.IdentityId).ConfigureAwait(false))!.TrustLevel
            .Should().Be(PeerTrustLevel.Blocked);
        (await bob.GetDirectChannelStatusAsync(bobBlockedChannelId).ConfigureAwait(false))
            .Should().Be(DirectChannelStatus.PendingAcceptance);

        // === Phase 6: Rejected contact re-initiation → restaged consent (IMP-2c) ===
        var carolInvite = await alice.CreateInvitationAsync(relay.Endpoint).ConfigureAwait(false);
        await carol.ConnectWithInvitationAsync(carolInvite).ConfigureAwait(false);
        await alice.WaitForInboundContactRequestAsync(TimeSpan.FromSeconds(10), carol.IdentityId).ConfigureAwait(false);
        await alice.RejectContactRequestAsync(carol.IdentityId).ConfigureAwait(false);

        await carol.ForgetPeerAsync(alice.IdentityId).ConfigureAwait(false); // clean re-initiation
        var carolInvite2 = await alice.CreateInvitationAsync(relay.Endpoint).ConfigureAwait(false);
        var carolChannelId = await carol.ConnectWithInvitationAsync(carolInvite2).ConfigureAwait(false);
        await alice.WaitForInboundContactRequestAsync(TimeSpan.FromSeconds(10), carol.IdentityId).ConfigureAwait(false); // reopened
        await alice.ApproveContactAsync(carol.IdentityId).ConfigureAwait(false);
        var carolPairChannelId = ChannelId.DeterministicForDirect(alice.IdentityId, carol.IdentityId, relay.RelayIdentityId);
        await alice.WaitForChannelStatusAsync(carolPairChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        await carol.WaitForChannelStatusAsync(carolChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
    }
}
```

Notes for the implementer:

- `bob.ForgetPeerAsync(alice)` / `carol.ForgetPeerAsync(alice)` precede every peer-side
  `ConnectWithInvitationAsync` — an initiator with a lingering Active/PendingOutbound
  contact may not re-send a handshake; forget guarantees a clean initiation.
- Verify: `dotnet test Percolator.ApplicationIntegrationTests --filter "FullyQualifiedName~PeerForgetAndRehandshakeIntegrationTests"`.
  **Pre-fix expected result:** Phase 3's `WaitForChannelStatusAsync` throws
  (`TaskCanceledException`/timeout) — that failure IS the defect's proof. Commit the
  failing test first 
### IMP-2a — `Percolator.Application/Handshake/HandshakeResponder.cs`: responder share-back

**Hunk 1** — add usings (top of file):
```csharp
using Microsoft.Extensions.Logging;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.PluginSdk.Profiles;
```

**Hunk 2** — add fields (with the other `private readonly` deps ~:39-50):
```csharp
private readonly IPairwisePayloadSender _payloadSender;
private readonly IInitialHandshakePayloadProvider _initialPayloadProvider;
private readonly ILogger<HandshakeResponder> _logger;
```

**Hunk 3** — ctor: append params after `ISessionWirePacker wirePacker`:
`IPairwisePayloadSender payloadSender, IInitialHandshakePayloadProvider initialPayloadProvider, ILogger<HandshakeResponder> logger`
and assigns matching existing style:
```csharp
_payloadSender = payloadSender ?? throw new ArgumentNullException(nameof(payloadSender));
_initialPayloadProvider = initialPayloadProvider ?? throw new ArgumentNullException(nameof(initialPayloadProvider));
_logger = logger ?? throw new ArgumentNullException(nameof(logger));
```

**Hunk 4** — `ReceiveInvitationAsync` (~:100), change the quarantine condition (this is also IMP-2c):
```csharp
if (contact == null || contact.State is ContactState.PendingApproval or ContactState.Rejected)
```

**Hunk 5** — update all three `ProcessActiveInvitationAsync` call sites:
- group-co-member call (~:136): `ProcessActiveInvitationAsync(envelope, isGroupCoMemberOnly: true, InvitationProvenance.LiveDrain, ct)`
- live-drain call (~:184): `ProcessActiveInvitationAsync(envelope, isGroupCoMemberOnly: false, InvitationProvenance.LiveDrain, ct)`
- `CompletePendingHandshakeAsync` call (~:254): `ProcessActiveInvitationAsync(envelope, isGroupCoMemberOnly: false, InvitationProvenance.PendingApprovalCompletion, ct)`

**Hunk 6** — signature + flag + enum:
```csharp
private enum InvitationProvenance
{
    LiveDrain,
    PendingApprovalCompletion,
}

private async ValueTask<DomainResult> ProcessActiveInvitationAsync(
    InboundHandshakeEnvelope envelope,
    bool isGroupCoMemberOnly,
    InvitationProvenance provenance,
    CancellationToken ct)
```
Next to `byte[]? decryptedToDispatch = null;` (~:294) add:
```csharp
var committedFreshPeerInitiation = false;
```
Inside the Case-2 `else` branch (fresh `InitiatorBaseKey`, ~:598-609), as the last statement after `await _sessionRepo.SaveRecordAsync(record, ct)` and the `_deviceRegistrationStore.UpsertAsync` call — the `placement` local is already in scope there (:598):
```csharp
committedFreshPeerInitiation = placement == NewSessionPlacement.Active;
```
The `Active` gate matters: when `DecidePeerInitiationPlacement` returns `Archived` (simultaneous initiation — B's own in-flight `LocalNew` won the lexicographic base-key tie-break), A's session landed in the archive and B's own initiation will activate A's side on arrival — a share-back on B's session would emit a redundant `PreKey` message.

**Hunk 7** — immediately before `return DomainResult.Success();` at the end of `ProcessActiveInvitationAsync` (~:765):
```csharp
if (committedFreshPeerInitiation &&
    provenance == InvitationProvenance.LiveDrain &&
    !isGroupCoMemberOnly &&
    !envelope.GroupChannelId.HasValue)
{
    await TryShareBackAsync(envelope, pairwiseScopedId, ct).ConfigureAwait(false);
}
```
(`pairwiseScopedId` is already declared at ~:291 — the direct channel id. Placement after the payload-dispatch block ensures A's `PeerMailboxRoutingCapability` — stored during dispatch of A's inner `ProfileCapability` — is persisted before B's reply sends. Share-back on dispatch failure is not attempted: the method returns early, same pending state as today, no regression.)

**Hunk 8** — add private method after `ProcessActiveInvitationAsync` (mirrors `InboundConnectionWorkflow.cs:171-197`):
```csharp
/// <summary>
/// Sends the responder's initial-payload share-back (e.g. ProfileCapability carrying the
/// profile key + delivery token) on the just-installed session. Same payload and gating as
/// <see cref="InboundConnectionWorkflow.AcceptRequestAsync"/>'s approval-ceremony share-back;
/// non-fatal — a lost share-back degrades to the initiator staying pending, never a new failure.
/// </summary>
private async Task TryShareBackAsync(
    InboundHandshakeEnvelope envelope,
    ChannelId channelId,
    CancellationToken ct)
{
    try
    {
        var initialPayload = await _initialPayloadProvider
            .CreateInitialPayloadAsync(envelope.RecipientIdentityId, channelId, ct).ConfigureAwait(false);
        if (!initialPayload.HasValue)
        {
            return;
        }

        var sendRes = await _payloadSender.SendPairwisePayloadAsync(
            new OutboundPayloadContext(
                channelId,
                envelope.RecipientIdentityId,
                envelope.SenderIdentityId,
                envelope.SenderDeviceId,
                initialPayload.Value.AppId,
                initialPayload.Value.Payload,
                DeliveryRoute.RelayedOneToOne),
            ct).ConfigureAwait(false);
        if (sendRes.IsFailure)
        {
            _logger.LogWarning(
                "Share-back after fresh peer initiation from {SenderId} failed: {Code} - {Description}",
                envelope.SenderIdentityId, sendRes.Error.Code, sendRes.Error.Description);
        }
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        _logger.LogWarning(ex,
            "Non-fatal error sending share-back after fresh peer initiation from {SenderId}.",
            envelope.SenderIdentityId);
    }
}
```

**Hunk 9** — `Percolator.Application.Tests/Handshake/HandshakeServiceTests.cs` SetUp: add fields
`private FakePayloadSender _payloadSender = null!;` and
`private FakeInitialHandshakePayloadProvider _initialPayloadProvider = null!;`,
instantiate both, and append `_payloadSender, _initialPayloadProvider, Microsoft.Extensions.Logging.Abstractions.NullLogger<HandshakeResponder>.Instance` to the `_handshakeResponder` ctor args (~:140).

DI note: no registration changes — see §2 table.

### IMP-2b — `Percolator.Application.Tests`: unit coverage

**New file** `Percolator.Application.Tests/TestDoubles/FakeInitialHandshakePayloadProvider.cs`:
```csharp
namespace Percolator.Application.Tests.TestDoubles;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Profiles;

public sealed class FakeInitialHandshakePayloadProvider : IInitialHandshakePayloadProvider
{
    public (AppId AppId, ReadOnlyMemory<byte> Payload)? PayloadToReturn { get; set; } =
        (AppId.Chat, new byte[] { 0x01 });

    public List<(PublicIdentityId Owner, ChannelId Channel)> Calls { get; } = [];

    public ValueTask<(AppId AppId, ReadOnlyMemory<byte> Payload)?> CreateInitialPayloadAsync(
        PublicIdentityId localIdentityId, ChannelId channelId, CancellationToken ct = default)
    {
        Calls.Add((localIdentityId, channelId));
        return ValueTask.FromResult(PayloadToReturn);
    }
}
```

New tests in `HandshakeServiceTests` (fixtures already exist: `MakeAliceTrustedContactAsync` ~:809 creates an `Active` verified contact; `CreateBobPreKeyBundle` + `StoreBobPreKeysAsync`; `BuildAliceEnvelope(bobBundle, payload, oneTimePreKeyId)` ~:765 builds a signed `InboundHandshakeEnvelope`; a second `BuildAliceEnvelope` call produces a fresh `InitiatorBaseKey` — pass `oneTimePreKeyId: null` because the OPK is consumed by the first envelope):

1. `ReceiveInvitationAsync_FreshPeerInitiationFromActiveContact_SendsShareBack`
   - Arrange: `await MakeAliceTrustedContactAsync()`; `bobBundle` + `StoreBobPreKeysAsync`; `_appRouter.RegisterHandler(new FakeAppPayloadHandler(AppId.Chat))`; `envelope = BuildAliceEnvelope(bobBundle, "hi"u8.ToArray())`.
   - Act: `await _handshakeResponder.ReceiveInvitationAsync(envelope)`.
   - Assert: `result.IsSuccess.Should().BeTrue()`; `_payloadSender.SentPayloads.Should().ContainSingle()` where `ctx.SenderIdentityId == _bobId && ctx.RecipientIdentityId == _aliceId && ctx.RecipientDeviceId == _aliceDeviceId && ctx.ChannelId == ChannelId.DeterministicForDirect(_bobId, _aliceId, TestRelayIdentityId) && ctx.AppId == AppId.Chat && ctx.Route == DeliveryRoute.RelayedOneToOne`.

2. `ReceiveInvitationAsync_RetransmittedInitiation_DoesNotSendShareBackTwice`
   - Arrange: same as test 1.
   - Act: `ReceiveInvitationAsync(envelope)`; then `ReceiveInvitationAsync(envelope)` again (same instance — replayed base key takes Case 1).
   - Assert: `_payloadSender.SentPayloads.Should().HaveCount(1)`.

3. `ReceiveInvitationAsync_SecondFreshInitiation_ReplacesSessionAndSendsShareBack`
   - Arrange: same as test 1; `envelope1 = BuildAliceEnvelope(bobBundle, "first"u8.ToArray())`; `envelope2 = BuildAliceEnvelope(bobBundle, "second"u8.ToArray(), oneTimePreKeyId: null)`.
   - Act: receive `envelope1`, then `envelope2`.
   - Assert: both results success; `_payloadSender.SentPayloads.Should().HaveCount(2)`; `var record = await _sessionRepo.GetRecordAsync(_bobId, _bobDeviceId, _aliceId, _aliceDeviceId, TestRelayIdentityId)` → `record!.ActiveSession.Should().NotBeNull()` and `record.ArchivedSessions.Should().HaveCount(1)`.

4. `ReceiveInvitationAsync_UnknownSender_NoShareBack`
   - Arrange: no contact; `bobBundle` + `StoreBobPreKeysAsync`; `envelope = BuildAliceEnvelope(bobBundle, "hi"u8.ToArray())`.
   - Act: receive.
   - Assert: `_payloadSender.SentPayloads.Should().BeEmpty()`; `(await _pendingHandshakeRepo.GetPendingHandshakesAsync(_bobId, _aliceId)).Should().NotBeEmpty()`.

5. `ReceiveInvitationAsync_RejectedContact_QuarantinesAndDoesNotShareBack` (pins IMP-2c)
   - Arrange: `await MakeAliceTrustedContactAsync()`, then reject — `var contact = await _contactRepo.GetByPeerIdAsync(_bobId, _aliceId); contact!.Reject(block: false, _timeProvider).IsSuccess.Should().BeTrue(); await _contactRepo.SaveAsync(contact);` (State → `Rejected`); `bobBundle` + `StoreBobPreKeysAsync`; `envelope = BuildAliceEnvelope(bobBundle, "hi"u8.ToArray())`.
   - Act: `await _handshakeResponder.ReceiveInvitationAsync(envelope)`.
   - Assert: `_payloadSender.SentPayloads.Should().BeEmpty()`; `(await _pendingHandshakeRepo.GetPendingHandshakesAsync(_bobId, _aliceId)).Should().NotBeEmpty()`; `(await _contactRepo.GetByPeerIdAsync(_bobId, _aliceId))!.State.Should().Be(ContactState.PendingApproval)` (reopened, not silently re-accepted).

6. `ReceiveInvitationAsync_ShareBackSendFailure_StillReturnsSuccess`
   - Arrange: same as test 1 plus `_payloadSender.ResultToReturn = DomainResult.Failure(new DomainError("SEND_FAILED", "boom"))`.
   - Act + Assert: `result.IsSuccess.Should().BeTrue()`; `(await _sessionRepo.HasActiveSessionAsync(_bobId, _bobDeviceId, _aliceId, _aliceDeviceId, TestRelayIdentityId)).Should().BeTrue()`.

7. Existing co-member test (`ReceiveInvitationAsync_...` with `GroupChannelId = groupId`, ~:960): append `_payloadSender.SentPayloads.Should().BeEmpty();` to its asserts.

8. `AppHostPipelineTests.cs` (:111-128): append the same three args to the `new HandshakeResponder(...)` call — `_payloadSender` (existing `FakePayloadSender` field at :36, implements `IPairwisePayloadSender`), `new FakeInitialHandshakePayloadProvider()`, `Microsoft.Extensions.Logging.Abstractions.NullLogger<HandshakeResponder>.Instance`. Run the suite — its fresh-initiation scenarios now emit a share-back; confirm nothing asserts on payload counts.

Verify: `dotnet test Percolator.Application.Tests --filter "FullyQualifiedName~HandshakeServiceTests|FullyQualifiedName~AppHostPipelineTests"`.

### IMP-2c — `Rejected`-state quarantine (decided: quarantine)

Done via Hunk 4 above: `contact.State is ContactState.PendingApproval or ContactState.Rejected`.
Rationale: `ContactRequestCoordinator.HandleInboundRequestAsync` already reopens
`Rejected` → `PendingApproval` via `ReopenInboundRequest`
(`ContactRequestCoordinator.cs:64-66`); routing `Rejected` to the quarantine path
restages consent instead of silently re-establishing. `PendingOutbound` stays on the
live path (`MarkOutboundAccepted`). `Blocked` is already rejected earlier
(`TrustLevel == PeerTrustLevel.Blocked → CONTACT_BLOCKED` at ~:101).
Covered by Phase 6 in IMP-1c.

### IMP-3a — Tahini placement edge: verify-only, coverage already exists

`Percolator.Domain.Tests/Security/DirectRatchetSessionRecordTests.cs` already contains:
`DecidePeerInitiationPlacement_ActiveKnownByPeer_PlacesActive` (:78),
`DecidePeerInitiationPlacement_SimultaneousInitiation_LexicographicallyHigherBaseKeyWins` (:99),
`CommitPeerInitiation_Active_ArchivesPriorActive_AndStampsRemote` (:114),
`CommitPeerInitiation_Archived_InsertsNewestFirst_AndKeepsActive` (:131).
Confirm they pass: `dotnet test Percolator.Domain.Tests --filter "FullyQualifiedName~DirectRatchetSessionRecordTests"`. No new code.

### IMP-3b — Follow-ups (not this change)

- Initiator retry while `PendingAcceptance` (`UnacknowledgedPreKeyState`,
  `HandshakeInitiator.cs:208-216`): a lost share-back leaves A pending until B next
  sends. File as follow-up; do not build now.
- Reverse-direction mid-gap: B messages A *after* A forgets B but *before* A
  re-handshakes → `SessionNotFound` at A → decryption-error receipt → B's
  `RecoverResendableSessionAsync` (`InboundIngressPipeline.cs:357-420`) archives and
  re-initiates — the Signal `session-reset` analog. Already implemented; verify
  coverage exists or file a follow-up test issue.

### IMP-4a — `Percolator.Application/Design.md`

Append to §"Key Technical Design Choices" (after item 5 `DEC-GENESIS-BLOB-TENANCY`, ~:36):

```markdown
6. **`DEC-REHANDSHAKE-SHARE-BACK` (Responder Share-Back on Fresh Peer Initiations):**
   - *Design Choice:* When a verified fresh peer initiation (new `InitiatorBaseKey`) commits on the direct pairwise path for a non-quarantined contact, the responder sends the same `IInitialHandshakePayloadProvider` share-back `AcceptRequestAsync` sends after approval, closing the initiator's cryptographic-turn activation loop (libsignal `tahini` parity: the responder holds a fully functional session and can send immediately).
   - *Rejected Alternative:* Initiator-side optimistic activation — abandons the `PendingAcceptance`/`PendingOutbound` consent semantics of `DEC-GREETING-CONSENT-STAGING`. Share-back stays approval-gated: `PendingApproval`/`Rejected`/blocked senders and group-co-member-only envelopes receive nothing.
```

---

## 4. Invariants

- Share-back fires **only** on Case-2 commits (fresh `InitiatorBaseKey`), live-drain provenance, direct pairwise channel — never to `PendingApproval`/`Rejected`/blocked senders, never on group-co-member-only envelopes, never on Case-1 retransmissions, never from `CompletePendingHandshakeAsync` (`AcceptRequestAsync` owns that share-back).
- Share-back send failure is non-fatal (try/catch + `LogWarning`, `OperationCanceledException` not swallowed).
- No `Task.Delay` in tests — event subscriptions + `PeriodicTimer` polling only.
- Assert observable outcomes (repo state, `SentPayloads` capture, channel/contact status), not invocation counts or internals.
- `PeerIdentityKeyPins` retention is load-bearing — `AssertPeerForgottenAsync` must assert the pin survives.
- No new ports, schema, wire types, or public API surface (`InvitationProvenance` is a private nested enum).

## 5. Verification commands

```powershell
dotnet build Percolator.Application
dotnet test Percolator.ApplicationIntegrationTests --filter "FullyQualifiedName~PeerForgetAndRehandshakeIntegrationTests"
dotnet test Percolator.Application.Tests --filter "FullyQualifiedName~HandshakeServiceTests"
dotnet test Percolator.Domain.Tests --filter "FullyQualifiedName~DirectRatchetSessionRecordTests"
# before merge: full suites
dotnet test Percolator.ApplicationIntegrationTests
dotnet test Percolator.Application.Tests
```

## 6. Execution order / commit gates

1. IMP-1a + IMP-1b + IMP-1c → run the scenario test → **must fail at Phase 3 on the activation wait** (the defect's proof) → commit failing repro.
2. IMP-2a + IMP-2b + IMP-2c together → rerun all → green → commit fix + coverage.
3. IMP-3a verify + IMP-4a spec entry → commit.

## 7. Resolved decisions (no open questions)

- **Share-back timing:** Case-2 fresh initiations only; Case-1 retransmissions produced their share-back at first commit.
- **Rejected contacts:** quarantine (IMP-2c) — `ReopenInboundRequest` restages consent.
- **Reconnect in tests:** inline `CreateInvitationAsync` + `ConnectWithInvitationAsync` — the driver's unconditional `ShareProfileOrCapabilityAsync` (`DirectChatScenarioDriver.cs:91,:108`) masks the defect.
- **Group co-members:** share-back suppressed via `isGroupCoMemberOnly`/`GroupChannelId` gates; regression covered by existing group scenario tests.
