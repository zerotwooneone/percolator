# Forget-Peer → Re-Handshake — Implementation Tickets

**Defect:** A forgets B (`IPeerDeletionWorkflow.DeletePeerAsync`) and re-handshakes; B's
`HandshakeResponder` installs the session `Active` but sends nothing back — so A's
`PendingAcceptance`/`PendingOutbound` never activate (the only activation turn is the
share-back in `InboundConnectionWorkflow.AcceptRequestAsync`, which only runs in the
quarantine→approval ceremony).

**Fix:** on a Case-2 fresh initiation (new `InitiatorBaseKey`, `placement == Active`,
non-quarantined direct contact), `HandshakeResponder` sends the same
`IInitialHandshakePayloadProvider` share-back — Signal `tahini` parity.

Worktree `C:\Users\squir\source\repos\percolator\forget-integration`; all paths relative
to `source/`; run all commands from `source/`.

---

## Refinement Status Gate

- [x] Lens 1: Scope & Feature Slice Framing (Status: Approved)
- [x] Lens 2: Onion Architecture & Primitive Obsession (Status: Approved — `InvitationProvenance` enum, no flag args; change confined to `HandshakeResponder`; domain layer untouched)
- [x] Lens 3: Threat Modeling & Security Posture (Status: Approved — share-back is approval-gated; `DEC-GREETING-CONSENT-STAGING` and block indistinguishability preserved)
- [x] Lens 4: High-Value, Low-Brittle Unit Test Design (Status: Approved — observable outcomes only)
- [x] Lens 5: Cross-Layer Infrastructure Alignment (Status: Approved — no new ports or schema; reuses `IPairwisePayloadSender`/`IInitialHandshakePayloadProvider` bindings)
- [x] Implementation Gate: UNLOCKED — root cause and fix direction confirmed by the user with the libsignal `tahini.rs`/`session_management.rs` mapping.

---

## Ticket order

| # | Ticket | RED/GREEN |
| :- | :--- | :--- |
| T1 | `TestPersonaNode` harness helpers | — |
| T2 | Scenario test `PeerForgetAndRehandshakeIntegrationTests` | **RED — must fail** |
| T3 | `FakeInitialHandshakePayloadProvider` test double | — |
| T4 | `HandshakeResponder` share-back (+ `Rejected` quarantine) | GREEN |
| T5 | Update `HandshakeResponder` construction sites in tests | GREEN |
| T6 | `HandshakeServiceTests` unit coverage | GREEN |
| T7 | Tahini placement — verify-only | — |
| T8 | `Design.md` `DEC-REHANDSHAKE-SHARE-BACK` entry | — |
| T9 | Commit + full verification | — |

---

## T1 — `Percolator.ApplicationIntegrationTests/Harness/TestPersonaNode.cs`: helpers

Add usings: `using FluentAssertions;`, `using Percolator.PluginSdk.Profiles;`,
`using Percolator.Domain.Security.Model;`. (Already present:
`Percolator.Application.Connections` for `IPeerDeletionWorkflow`/`IInboundConnectionWorkflow`;
`Percolator.Application.Ports` for `IRatchetSessionRepository`/`IPendingHandshakeRepository`/
`IPeerDeviceRegistrationStore`/`IPeerIdentityKeyPinStore`;
`Percolator.Domain.Channels.Ports` for `IChannelRepository`;
`Percolator.Domain.Identities.Ports` for `IPeerContactRepository`.)

Append these methods near `ApproveContactAsync` (~:417):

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

// Via IInboundConnectionWorkflow (not IContactRequestCoordinator): the workflow
// deletes quarantined pending-handshake envelopes before rejecting — otherwise a
// later approval's CompletePendingHandshakeAsync iterates the stale envelope too.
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
```

Append near `WaitForChannelStatusAsync` (~:714):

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

And `AssertPeerForgottenAsync` (FluentAssertions; pin-retention assert is load-bearing):

```csharp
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

**Verify:** `dotnet build Percolator.ApplicationIntegrationTests`

## T2 — RED: `Percolator.ApplicationIntegrationTests/Scenarios/PeerForgetAndRehandshakeIntegrationTests.cs` (new file)

One long scenario test (repo convention — cf. `MultiDevice_...`): single bootstrap,
six ordered phases. Phase 3 is the RED assertion — pre-fix the activation wait times
out because nothing on B produces the share-back.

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
    // Phase 3 is THE REPRO: pre-fix it fails at WaitForChannelStatusAsync.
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
        // Inline steps — NOT ConnectViaInviteUrlAsync: its unconditional
        // ShareProfileOrCapabilityAsync (DirectChatScenarioDriver.cs:91) masks the defect.
        var inviteUri = await bob.CreateInvitationAsync(relay.Endpoint).ConfigureAwait(false);
        var aliceChannelId = await alice.ConnectWithInvitationAsync(inviteUri).ConfigureAwait(false);
        aliceChannelId.Should().Be(aliceBob.ChannelFor(alice));
        await alice.WaitForChannelStatusAsync(aliceChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        await alice.WaitForContactStateAsync(bob.IdentityId, ContactState.Active, TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        // Share-back's observable payload effects:
        (await alice.GetPeerRoutingCapabilityAsync(bob.IdentityId).ConfigureAwait(false))
            .Should().NotBeNull("B's share-back repopulates A's PeerMailboxRouting (UAK/delivery token)");
        var bobRecord = await bob.GetRatchetSessionRecordAsync(alice.IdentityId, relay.RelayIdentityId).ConfigureAwait(false);
        bobRecord!.ActiveSession.Should().NotBeNull();
        // >= 1: at-least-once relay delivery (Postgres leg) can drive legitimate
        // Resendable-receipt healing re-initiations, each archiving the prior session.
        bobRecord.ArchivedSessions.Should().HaveCountGreaterThanOrEqualTo(1, "the pre-forget session is archived");

        await aliceBob.SendAndAwaitAsync(alice, "a-after-rehandshake").ConfigureAwait(false);
        await aliceBob.SendAndAwaitAsync(bob, "b-after-rehandshake").ConfigureAwait(false);

        // === Phase 4: forgotten peer initiates inbound → quarantine ceremony ===
        await alice.ForgetPeerAsync(bob.IdentityId).ConfigureAwait(false);
        await bob.ForgetPeerAsync(alice.IdentityId).ConfigureAwait(false); // clean initiation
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

        Assert.ThrowsAsync<TimeoutException>(
            () => alice.WaitForInboundContactRequestAsync(TimeSpan.FromSeconds(3), bob.IdentityId));
        (await alice.GetPendingHandshakeCountAsync(bob.IdentityId).ConfigureAwait(false))
            .Should().Be(0, "a blocked sender stages no pending handshake");
        (await alice.GetPeerContactAsync(bob.IdentityId).ConfigureAwait(false))!.TrustLevel
            .Should().Be(PeerTrustLevel.Blocked);
        // Bob's channel state is deliberately not asserted: the consent invariant lives on
        // Alice's side (blocked sender → no staged handshake, no share-back). Ambient
        // protocol traffic — e.g. a duplicate relay delivery triggering a Resendable-receipt
        // healing re-initiation — can legitimately activate Bob's pending-outbound channel.

        // === Phase 6: Rejected contact re-initiation → restaged consent (T4 hunk 4) ===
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
        var aliceCarol = new DirectChatScenarioDriver(alice, carol, relay.Endpoint, relay.RelayIdentityId);
        await aliceCarol.SendAndAwaitAsync(alice, "a-to-carol-after-approve").ConfigureAwait(false);
        await aliceCarol.SendAndAwaitAsync(carol, "carol-to-a-after-approve").ConfigureAwait(false);
    }
}
```

Peer-side `ForgetPeerAsync` calls before each `ConnectWithInvitationAsync` guarantee a
clean initiation (a lingering Active/PendingOutbound contact may not re-send).

**Verify:** `dotnet test Percolator.ApplicationIntegrationTests --filter "FullyQualifiedName~PeerForgetAndRehandshakeIntegrationTests"`
**Expected: FAIL at Phase 3's `WaitForChannelStatusAsync`.** Commit T1+T2 (red) before T4.

## T3 — `Percolator.Application.Tests/TestDoubles/FakeInitialHandshakePayloadProvider.cs` (new file)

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

**Verify:** `dotnet build Percolator.Application.Tests`

## T4 — GREEN: `Percolator.Application/Handshake/HandshakeResponder.cs`

**H1** — add usings (top of file):
```csharp
using Microsoft.Extensions.Logging;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.PluginSdk.Profiles;
```

**H2** — add fields (with the other `private readonly` deps):
```csharp
private readonly IPairwisePayloadSender _payloadSender;
private readonly IInitialHandshakePayloadProvider _initialPayloadProvider;
private readonly ILogger<HandshakeResponder> _logger;
```

**H3** — ctor: append params after `ISessionWirePacker wirePacker` and assigns in the
existing `?? throw` style:
```csharp
IPairwisePayloadSender payloadSender,
IInitialHandshakePayloadProvider initialPayloadProvider,
ILogger<HandshakeResponder> logger,
```
```csharp
_payloadSender = payloadSender ?? throw new ArgumentNullException(nameof(payloadSender));
_initialPayloadProvider = initialPayloadProvider ?? throw new ArgumentNullException(nameof(initialPayloadProvider));
_logger = logger ?? throw new ArgumentNullException(nameof(logger));
```
DI: no registration changes — `AddScoped<IHandshakeResponder, HandshakeResponder>`
(`ApplicationServiceCollectionExtensions.cs:37`) auto-resolves;
`IPairwisePayloadSender` → `PairwisePayloadSender` (`:40` same file /
`InfrastructureServiceCollectionExtensions.cs:126`); `ILogger<T>` via logging.

**H4** — `ReceiveInvitationAsync` quarantine condition (~:105), `Rejected` → staged consent
(`ContactRequestCoordinator.HandleInboundRequestAsync` reopens it at :64-66):
```csharp
if (contact == null || contact.State is ContactState.PendingApproval or ContactState.Rejected)
```

**H5** — all three `ProcessActiveInvitationAsync` call sites get a provenance arg:
- group-co-member call (~:136): `ProcessActiveInvitationAsync(envelope, isGroupCoMemberOnly: true, InvitationProvenance.LiveDrain, ct)`
- live-drain call (~:184): `ProcessActiveInvitationAsync(envelope, isGroupCoMemberOnly: false, InvitationProvenance.LiveDrain, ct)`
- `CompletePendingHandshakeAsync` call (~:254): `ProcessActiveInvitationAsync(envelope, isGroupCoMemberOnly: false, InvitationProvenance.PendingApprovalCompletion, ct)`

**H6** — signature + private enum + flag:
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
Next to `byte[]? decryptedToDispatch = null;` (~:294):
```csharp
var committedFreshPeerInitiation = false;
```
Inside the Case-2 `else` branch, last statement after `await _sessionRepo.SaveRecordAsync(record, ct)`
and `_deviceRegistrationStore.UpsertAsync` (~:605-608; `placement` is in scope from :598):
```csharp
// Archived = simultaneous-initiation loss: B's in-flight initiation activates A — no share-back.
committedFreshPeerInitiation = placement == NewSessionPlacement.Active;
```

**H7** — immediately before `return DomainResult.Success();` at the end of
`ProcessActiveInvitationAsync` (~:765):
```csharp
if (committedFreshPeerInitiation &&
    provenance == InvitationProvenance.LiveDrain &&
    !isGroupCoMemberOnly &&
    !envelope.GroupChannelId.HasValue)
{
    await TryShareBackAsync(envelope, pairwiseScopedId, ct).ConfigureAwait(false);
}
```

**H8** — new private method after `ProcessActiveInvitationAsync`:
```csharp
/// <summary>
/// Sends the responder's initial-payload share-back (e.g. ProfileCapability carrying the
/// profile key + delivery token) on the just-installed session — the same payload
/// InboundConnectionWorkflow.AcceptRequestAsync sends after approval. Non-fatal: a lost
/// share-back degrades to the initiator staying pending, never a new failure mode.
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

**Verify:** `dotnet build Percolator.Application`

## T5 — `HandshakeResponder` construction sites in tests

- `Percolator.Application.Tests/Handshake/HandshakeServiceTests.cs` — add fields
  `private FakePayloadSender _payloadSender = null!;` and
  `private FakeInitialHandshakePayloadProvider _initialPayloadProvider = null!;`;
  instantiate both in `SetUp`; append to the `_handshakeResponder` ctor call (~:140):
  `_payloadSender, _initialPayloadProvider, Microsoft.Extensions.Logging.Abstractions.NullLogger<HandshakeResponder>.Instance`.
- `Percolator.Application.Tests/Ingress/AppHostPipelineTests.cs` — append the same
  three args to `new HandshakeResponder(...)` (:111-128): `_payloadSender` (existing
  field :36 — `FakePayloadSender` implements `IPairwisePayloadSender`),
  `new FakeInitialHandshakePayloadProvider()`,
  `Microsoft.Extensions.Logging.Abstractions.NullLogger<HandshakeResponder>.Instance`.
  Its fresh-initiation scenarios now emit a share-back — confirm no test asserts on
  payload counts.

**Verify:** `dotnet build Percolator.Application.Tests`

## T6 — `HandshakeServiceTests.cs`: new tests

Fixture refs: `MakeAliceTrustedContactAsync` (~:809) = Active contact;
`BuildAliceEnvelope(bobBundle, payload, oneTimePreKeyId)` (~:765) = fresh
`InitiatorBaseKey` per call; second envelope needs `oneTimePreKeyId: null` (OPK consumed
by the first). Assert observable captures: `_payloadSender.SentPayloads`
(`List<OutboundPayloadContext>`), repos.

1. `ReceiveInvitationAsync_FreshPeerInitiationFromActiveContact_SendsShareBack`
   - Arrange: `await MakeAliceTrustedContactAsync()`; `bobBundle` + `StoreBobPreKeysAsync`; `_appRouter.RegisterHandler(new FakeAppPayloadHandler(AppId.Chat))`; `envelope = BuildAliceEnvelope(bobBundle, "hi"u8.ToArray())`.
   - Act: `await _handshakeResponder.ReceiveInvitationAsync(envelope)`.
   - Assert: `result.IsSuccess.Should().BeTrue()`; `_payloadSender.SentPayloads.Should().ContainSingle()` with `ctx.SenderIdentityId == _bobId && ctx.RecipientIdentityId == _aliceId && ctx.RecipientDeviceId == _aliceDeviceId && ctx.ChannelId == ChannelId.DeterministicForDirect(_bobId, _aliceId, TestRelayIdentityId) && ctx.AppId == AppId.Chat && ctx.Route == DeliveryRoute.RelayedOneToOne`.

2. `ReceiveInvitationAsync_RetransmittedInitiation_DoesNotSendShareBackTwice`
   - Arrange: as test 1. Act: `ReceiveInvitationAsync(envelope)` twice (same instance).
   - Assert: `_payloadSender.SentPayloads.Should().HaveCount(1)`.

3. `ReceiveInvitationAsync_SecondFreshInitiation_ReplacesSessionAndSendsShareBack`
   - Arrange: as test 1; `envelope1 = BuildAliceEnvelope(bobBundle, "first"u8.ToArray())`; `envelope2 = BuildAliceEnvelope(bobBundle, "second"u8.ToArray(), oneTimePreKeyId: null)`.
   - Act: receive `envelope1`, then `envelope2`.
   - Assert: both `IsSuccess`; `SentPayloads.Should().HaveCount(2)`; `var record = await _sessionRepo.GetRecordAsync(_bobId, _bobDeviceId, _aliceId, _aliceDeviceId, TestRelayIdentityId)` → `record!.ActiveSession.Should().NotBeNull()`, `record.ArchivedSessions.Should().HaveCount(1)`.

4. `ReceiveInvitationAsync_UnknownSender_NoShareBack`
   - Arrange: no contact; `bobBundle` + `StoreBobPreKeysAsync`; `envelope = BuildAliceEnvelope(bobBundle, "hi"u8.ToArray())`.
   - Assert: `SentPayloads.Should().BeEmpty()`; `(await _pendingHandshakeRepo.GetPendingHandshakesAsync(_bobId, _aliceId)).Should().NotBeEmpty()`.

5. `ReceiveInvitationAsync_RejectedContact_QuarantinesAndDoesNotShareBack` (pins T4-H4)
   - Arrange: `await MakeAliceTrustedContactAsync()`; `var contact = await _contactRepo.GetByPeerIdAsync(_bobId, _aliceId); contact!.Reject(block: false, _timeProvider).IsSuccess.Should().BeTrue(); await _contactRepo.SaveAsync(contact);`; `bobBundle` + `StoreBobPreKeysAsync`; `envelope = BuildAliceEnvelope(bobBundle, "hi"u8.ToArray())`.
   - Act: receive.
   - Assert: `SentPayloads.Should().BeEmpty()`; `GetPendingHandshakesAsync(...)` non-empty; `(await _contactRepo.GetByPeerIdAsync(_bobId, _aliceId))!.State.Should().Be(ContactState.PendingApproval)` (reopened, not silently accepted).

6. `ReceiveInvitationAsync_ShareBackSendFailure_StillReturnsSuccess`
   - Arrange: as test 1 plus `_payloadSender.ResultToReturn = DomainResult.Failure(new DomainError("SEND_FAILED", "boom"))`.
   - Assert: `result.IsSuccess.Should().BeTrue()`; `(await _sessionRepo.HasActiveSessionAsync(_bobId, _bobDeviceId, _aliceId, _aliceDeviceId, TestRelayIdentityId)).Should().BeTrue()`.

7. Existing co-member test (`ReceiveInvitationAsync_...` with `GroupChannelId = groupId`, ~:960): append `_payloadSender.SentPayloads.Should().BeEmpty();`.

8. Existing `CompletePendingHandshakeAsync_MultiDeviceStranger_CompletesAllQuarantinedEnvelopes` (~:674): append `_payloadSender.SentPayloads.Should().BeEmpty();` — pins `InvitationProvenance.PendingApprovalCompletion` (the approval ceremony's share-back is owned by `InboundConnectionWorkflow.AcceptRequestAsync`; the responder must not double-send).

**Verify:** `dotnet test Percolator.Application.Tests --filter "FullyQualifiedName~HandshakeServiceTests|FullyQualifiedName~AppHostPipelineTests"` — all green.

## T7 — Tahini placement: verify-only

`Percolator.Domain.Tests/Security/DirectRatchetSessionRecordTests.cs` already covers it:
`:78` (active known-by-peer → `Active`), `:99` (simultaneous lexicographic tie-break),
`:114`/`:131` (commit archives prior / newest-first). **No new code.**

**Verify:** `dotnet test Percolator.Domain.Tests --filter "FullyQualifiedName~DirectRatchetSessionRecordTests"` — green.

## T8 — `Percolator.Application/Design.md`: append item 6 to §"Key Technical Design Choices" (after `DEC-GENESIS-BLOB-TENANCY`, ~:36)

```markdown
6. **`DEC-REHANDSHAKE-SHARE-BACK` (Responder Share-Back on Fresh Peer Initiations):**
   - *Design Choice:* When a verified fresh peer initiation (new `InitiatorBaseKey`) commits on the direct pairwise path for a non-quarantined contact, the responder sends the same `IInitialHandshakePayloadProvider` share-back `AcceptRequestAsync` sends after approval, closing the initiator's cryptographic-turn activation loop (libsignal `tahini` parity: the responder holds a fully functional session and can send immediately).
   - *Rejected Alternative:* Initiator-side optimistic activation — abandons the `PendingAcceptance`/`PendingOutbound` consent semantics of `DEC-GREETING-CONSENT-STAGING`. Share-back stays approval-gated: `PendingApproval`/`Rejected`/blocked senders and group-co-member-only envelopes receive nothing.
```

## T9 — Commits + full verification

1. `T1+T2` → run test → **Phase 3 MUST fail** → commit failing repro (RED).
2. `T3+T4+T5+T6` → run T6 filters → green → commit fix (GREEN).
3. `T7` verify + `T8` → commit.
4. Full suites before merge:
   `dotnet test Percolator.ApplicationIntegrationTests` +
   `dotnet test Percolator.Application.Tests`.

---

## Invariants (hard rules for implementation)

- Share-back **only**: Case-2 commit AND `placement == Active` AND `LiveDrain` AND direct channel (`!isGroupCoMemberOnly`, `!envelope.GroupChannelId.HasValue`). Never from `CompletePendingHandshakeAsync`, never to `PendingApproval`/`Rejected`/blocked senders, never on Case-1 retransmissions.
- Share-back send failure is non-fatal (`LogWarning`; `OperationCanceledException` not swallowed).
- No `Task.Delay` in tests — event subscriptions / `PeriodicTimer` polling only.
- Assert observable state (repos, `SentPayloads`, channel/contact status) — not invocation counts or internals.
- `PeerIdentityKeyPins` must survive `AssertPeerForgottenAsync`.
- No new ports, schema, wire types, or public API (`InvitationProvenance` is a private nested enum).

## Follow-ups (out of scope — file issues, do not build)

- Initiator retry while `PendingAcceptance` (`UnacknowledgedPreKeyState`, `HandshakeInitiator.cs:208-216`): a lost share-back leaves A pending until B next sends.
- Reverse-direction mid-gap: B→A message after A's forget, before re-handshake → `SessionNotFound` → decryption-error receipt → `RecoverResendableSessionAsync` (`InboundIngressPipeline.cs:357-420`) heals. Already implemented; verify coverage or file a test issue.
