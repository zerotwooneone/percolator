# Retrospective code review — `4899f202..238349f5`

A 21-slice net-diff scan (448 files, +33k) of this range produced ~40 candidates;
fresh-context adversarial verification disproved ~20 and confirmed **30: 1
blocker and 29 high**. The blocker is an ungated fetch of a
remote-admin-controlled `BlobReference.RelayEndpointUri` in
`DesktopInspectorActionService` that auto-fires on roster sync (SSRF + IP
disclosure, `HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK`); the highs cluster around
consent/endpoint-trust bypasses (`ChannelRelayLookup`, `IsLinkedRelayUri`),
relay ingress integrity (MRM charge-then-abort quota drain, ACI-only approval
binding, cleartext caller→target rate-limit edges), chat persistence ordering
(transcript row committed before outbox, same-ms receipt sweeps, receipts that
publish no event), desktop threading and retention bugs (off-UI `Subscribe`,
history-clear residue, sidebar avatar cache, IME Enter), file-transfer
restart/orphan handling (RAM-only swarm peer key, persist-before-announce,
orphaned manifest blob), a broken Postgres migration chain, spec-register
defects (over-specified `SYS-*`, stale `DEC`/`INV` text, untraced ports), and
test/harness gaps (quota-ignoring fakes, unbounded socket waits, port TOCTOU,
harness step-list drift, untested port members). Full evidence: slices,
candidates, and disproof reasons are in git history (`e545be7e`, `c045da67`);
what follows is the executable remediation plan.

## Implementation plan

Tiers: **T1** = blocker, **T2** = high-severity production code, **T3** =
hygiene/QMS/test-harness. Execute batches in order; items within a batch are
independent unless noted. Every item is self-contained: location, why, exact
change, verification. Two items remain **human decisions** (marked `⛔
DECIDE`); all others are mechanical.

### Pre-flight decisions (resolved)

#### ✅ DECIDE-1 — Postgres migrations: **squash, no backward compat**

Human decision: *no users → no migration or backward compatibility needed.*
Steps: delete the two incremental migration triplets (`*.cs`, `*.Designer.cs`
for `AddMailboxCapabilityIdentityKey` and `AddRelayLedgerGroupProfileFields`);
fold their `migrationBuilder` operations into `InitialRelaySchema`; regenerate
`PercolatorRelayDbContextModelSnapshot`; run the Postgres integration fixture so
`EnsureCreated`→migrate parity is verified. DBs may be dropped/recreated freely.
**Corollary:** new columns (IMP-2b's `ApplicantIdentityKey`) are **non-nullable**
— no need to accommodate pre-existing rows.

#### ✅ DECIDE-2 — Swarm peer key: **rotate `EphemeralSwarmPeerId` on resume**

In `ResumeTransferAsync` (`FileTransferActionHandler.cs` ~:710), before
re-announce: assign `EphemeralSwarmPeerId.Generate()` to
`transportContext.EphemeralPeerId`, save it, announce under the new id. Old slot
orphans until the 5-min TTL — accepted; document it.

### Batch 1 — unambiguous security & relay (T1 + T2)

All five consent/endpoint items share one root: peer-supplied endpoint URIs must
be classified by `Percolator.PluginSdk.Security.TrustedEndpointValidator.Validate(rawUri,
channelRelayEndpoint, linkedRelays)` — a parsed-`Uri` Host+Port check
(`MatchesTrusted` at `TrustedEndpointValidator.cs:76`). **No ad-hoc substring
checks anywhere.**

- **IMP-1a [blocker]** `Percolator.Desktop/Features/Inspector/Services/DesktopInspectorActionService.cs:125`
  — ungated blob fetch (`SYS-UNTRUSTED-ENDPOINT-SSRF-DENIAL`).
  - **Why:** auto-fires on `GroupRosterSynchronizedApplicationEvent` with zero
    user interaction; dials a remote-admin-controlled URI.
  - **Change:** in `GetGroupAvatarBytesAsync` after deserializing `reference`:
    `channelRelayEndpoint` = `(await IChannelRepository.GetGroupByIdAsync(channelId, t))?.RelayEndpoint`
    (`GroupChannel` exposes `RelayEndpoint`/`RelayIdentityId`); owner id =
    `_currentPersonaService.CurrentPersona.IdentityId` (inject
    `ICurrentPersonaService`, `Percolator.Desktop.Common.Services`);
    `linkedRelays` = `_relayDirectory.ListAsync(t)` entries where
    `LinkedOwnerIdentityIds.Contains(ownerId)` → `.Endpoint` (same pattern as
    `ChatPayloadHandler.ValidatePeerEndpointAsync` ~:140-172). Call
    `TrustedEndpointValidator.Validate(reference.Value.RelayEndpointUri, ...)`;
    proceed **only** on `AllowedTrusted` — fail closed (`return null`) on
    `RequiresUserConsent`/`BlockedSsrf` (this is a background fetch; no consent
    prompt is possible). Replace the unbounded `stream.CopyToAsync(buffer)` with
    a bounded read loop capped at `GroupAvatarImageRules.MaxAvatarImageBytes`
    (5 MiB, `Percolator.Apps.Chat/Features/Groups/AvatarImageSanitizer.cs:12`).
  - **Verify:** `Percolator.Desktop.Tests` — new test: untrusted URI → null
    returned, no fetch; trusted URI → bytes; oversized stream → capped/aborted.
- **IMP-1b [high]** `Percolator.Apps.Chat/Ingress/ChatPayloadHandler.cs:307-316`
  — peer-supplied `sourceEndpoint` persisted to `Channel.RelayEndpoint`
  unconditionally (`SYS-UNTRUSTED-ENDPOINT-CONSENT`).
  - **Why:** `UpdateRelayEndpoint`/`Activate` write the peer's endpoint even when
    `capabilityRelayIdentityId` is null (no linked-relay match); dial sites then
    trust it.
  - **Change:** wrap the `if (directChannel != null) { … UpdateRelayEndpoint …
    Activate … SaveDirectAsync }` block in `if (capabilityRelayIdentityId.HasValue)`.
    Unmatched endpoints keep the existing authoritative anchor — add a
    `LogWarning` mirroring the sibling "Skipped mailbox routing capability" line.
  - **Verify:** `Percolator.Apps.Chat.Tests` ingress tests — unmatched endpoint →
    channel `RelayEndpoint` unchanged, `RelayIdentityId` not set.
- **IMP-1c [high]** `Percolator.Desktop/Features/Chats/ViewModels/ChatViewModel.cs:1361`
  — `IsLinkedRelayUri` substring-`Contains` bypass (`HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK`).
  - **Change:** delegate to `TrustedEndpointValidator` (scheme check included —
    a hand-rolled host/port compare would accept `http://`/non-TLS URIs that the
    validator correctly blocks):
    ```csharp
    private bool IsLinkedRelayUri(string relayEndpointUri)
    {
        try
        {
            var linked = _relayStateService.Relays.Select(r => r.Endpoint).ToArray();
            return TrustedEndpointValidator.Validate(
                relayEndpointUri, channelRelayEndpoint: null, linkedRelays: linked)
                == EndpointValidationResult.AllowedTrusted;
        }
        catch { return false; }
    }
    ```
    (`TrustedEndpointValidator` is in `Percolator.PluginSdk.Security`; add the
    `using`. `RelayChannelModel.Endpoint` is already a `RelayEndpoint`.)
  - **Verify:** `Percolator.Desktop.Tests` — crafted URI embedding a linked
    host:port in path/query → consent prompt still shown; `http://` URI on a
    linked host → prompt shown; exact `percolator://`/`https://` match → no prompt.
- **IMP-1d [high]** `Percolator.Relay/Adapters/Environment/PostgresEnvBinder.cs:122`
  — `SslMode.Allow`/`Prefer` accepted for non-loopback hosts.
  - **Change:** extend the existing `sslMode.Value == SslMode.Disable` non-loopback
    rejection block (~:117-128) to `SslMode.Disable or SslMode.Allow or SslMode.Prefer`
    (floor = `Require`); update the error message accordingly; set
    `allowInsecureLoopback` for all three.
  - **Verify:** `Percolator.Relay.Tests` env-binding tests — `Allow`/`Prefer` +
    non-loopback host → `CONFIG_INVALID`; loopback → allowed.
- **IMP-1e [high]** `Percolator.Infrastructure/Transport/Endpoints/UnauthenticatedDeliveryEndpoint.cs:337-356`
  — MRM charge-then-abort drains victim quota (`SYS-BOUNDED-RELAY-QUOTAS`).
  - **Why:** `_inboundBytesLimiter.TryConsumeAsync` is charged per-destination in
    a loop; first exhausted destination aborts, earlier ones stay charged for
    bytes never enqueued.
  - **Change:** make charging atomic. Add to
    `IAuthenticatedMemberRateLimiter` (`Percolator.Domain/Delivery/Ports/IAuthenticatedMemberRateLimiter.cs`):
    `Task<bool> TryConsumeBatchAsync(IReadOnlyDictionary<PublicIdentityId, long> costs, string operation, CancellationToken ct = default);`
    — checks **all** budgets before committing any; implement in
    `Percolator.Infrastructure/Transport/InMemoryAuthenticatedMemberRateLimiter.cs`
    under its existing lock. In `UnauthenticatedDeliveryEndpoint` keep the
    `inboundCost` dictionary build, then call `TryConsumeBatchAsync(inboundCost,
    "inbound.bytes", ct)` once.
  - **Ripples (required):** new port member must be added to the two
    `StubRateLimiter` test doubles (`Percolator.Infrastructure.Tests/Transport/Endpoints/AuthenticatedRelayEndpointTests.cs:63`
    and `Percolator.Infrastructure.Windows.Tests/Transport/LiveMailboxPushTests.cs:116`),
    and the new port member must be traced in the layer's `Design.md`/
    `Requirements.md` (interface-surface spec coverage).
  - **Verify:** limiter unit tests — one exhausted member → no member charged;
    endpoint test — second destination saturated → first destination's
    `inbound.bytes` unchanged.
- **IMP-1f [high]** `AuthenticatedRelayEndpoint.cs:744-746` — cleartext
  caller→target ACI edge in `_buckets` (RH-003).
  - **⚠️ Lifetime trap:** `AuthenticatedRelayEndpoint` is **Scoped** (fresh DI
    scope per RPC — `InfrastructureServiceCollectionExtensions.cs:175`,
    `RelayServerServiceCollectionExtensions.cs:65`). Any field on the endpoint
    resets per call — a blind seed there would also **regenerate per RPC and
    silently disable pair limiting**. The seed must live on the singleton
    `RelayEndpointRateLimiters` (`Percolator.Infrastructure/Transport/RelayEndpointRateLimiters.cs`,
    whose class doc explicitly warns about this pitfall).
  - **Change:**
    1. In `RelayEndpointRateLimiters` add
       `public byte[] PairKeyBlind { get; } = RandomNumberGenerator.GetBytes(32);`
    2. In `AuthenticatedRelayEndpoint` store the injected `rateLimiters` in a
       field (`_rateLimiters = rateLimiters;` in the ctor ~:100), then replace
       the pair key `targetOwnerId.Value:N` by
       `Convert.ToHexString(HMACSHA256.HashData(_rateLimiters.PairKeyBlind, targetOwnerId.ToByteArray()))`
       so only a blinded edge lives in the bucket dictionary.
  - **Verify:** existing pair-limit tests still pass (behavior identical);
    add a comment noting the blinding is deliberate (RH-003).
- **IMP-1g [high]** `Percolator.Relay/Adapters/Environment/SecretFileReader.cs` +
  `Percolator.Infrastructure/Security/RelaySecretsOptions.cs:181`
  — mode gate only at bind-time open (`INV-RELAY-SECRET-FILE-GATE`).
  - **Why:** `VerifySecretFile` opens+gates then disposes; the definitive load is
    `ReadFileBytes` → `File.ReadAllBytes` (ungated). TOCTOU on chmod/symlink
    swap; `AddConfigFileRelaySecrets` callers (e.g. `TestRelayServer`) bypass
    entirely.
  - **Change:** move the gate into the read path: in
    `RelaySecretsOptions.ReadFileBytes`, replace `File.ReadAllBytes(path)` with an
    open-then-gate equivalent — `new FileStream(path, FileMode.Open,
    FileAccess.Read, FileShare.Read)`, on Linux `File.GetUnixFileMode(stream.
    SafeFileHandle)` and throw `InvalidOperationException` when `(mode & 0o077)
    != 0` (reuse the same bits as `SecretFileReader.GroupOrOtherBits`), then read
    the stream to `byte[]`. `RelaySecretsOptions` is in `Percolator.Infrastructure`
    so the check cannot call back into `Percolator.Relay`'s `SecretFileReader` —
    replicate the ~20-line Linux gate there (documented duplication is fine) or
    extract the shared gate into `Percolator.Infrastructure`.
  - **Verify:** `Percolator.Relay.Tests`/`Infrastructure.Tests` — a mode-0644
    secret file fails at `AddConfigFileRelaySecrets` time, not just at bind.
- **IMP-1h [high]** `Percolator.Infrastructure/DependencyInjection/PrivacyClampedLoggingExtensions.cs:28`
  + `Percolator.Relay/Adapters/Hosting/RelayOpsSummaryLogger.cs:87`
  — clamp dead-letters the sole ops surface.
  - **Change:** after the `AddFilter("Percolator", LogLevel.Warning)` line, add
    `logging.AddFilter("Percolator.Relay.Adapters.Hosting.RelayOpsSummaryLogger",
    LogLevel.Information);` (longest-prefix wins in M.E.Logging; this restores
    exactly the documented carve-out without un-clamping other Percolator
    categories).
  - **Verify:** `Percolator.Relay.Tests` — assert the emitted summary reaches a
    test logger at `Information` under `AddPrivacyClampedLogging`.

### Batch 2 — migrations + ACI squat (T2, after DECIDE-1)

- **IMP-2a [high]** Migration chain repair — per DECIDE-1 branch above
  (squash to one `InitialRelaySchema` + regenerated snapshot, or fix
  `LastMigrationId` + Designer). Verify: `Percolator.Infrastructure.Postgres.Tests`
  fixture migrates cleanly; `has-pending-model-changes` reports none.
- **IMP-2b [high]** `AuthenticatedRelayEndpoint.cs:216-218` +
  `Percolator.Domain/Delivery/Hosting/PendingMailboxRegistration.cs`
  — approval bound to ACI only (`HAZ-RELAY-IDENTITY-SQUAT`).
  - **Change (all five places in one commit):**
    1. `PendingMailboxRegistration` record: add `IdentityKey ApplicantIdentityKey`
       (**non-nullable** — no users/backward-compat needed per DECIDE-1).
    2. `PendingMailboxRegistrationEntity` in **both**
       `Percolator.Infrastructure.Sqlite/Persistence/Entities/RelayEntities.cs:42`
       and `Percolator.Infrastructure.Postgres/Persistence/Entities/RelayEntities.cs:42`:
       add `byte[] ApplicantIdentityKey` — **non-nullable**, map with
       `IsRequired()` in both DbContext configurations to match the record
       (DECIDE-1: no backward compat); update both providers' repository
       mapping + upsert.
    3. Migration for the new column (per DECIDE-1 branch).
    4. `AuthenticatedRelayEndpoint`: the requester key is already parsed
       (`IdentityKey.FromSpan(request.IdentityKey.Span)` ~:175) — persist it onto
       the pending row at request time; in the `Approved` path (~:216) compare
       `pending.ApplicantIdentityKey` to `request.IdentityKey` via
       `CryptographicOperations.FixedTimeEquals` and reject on mismatch
       (`PermissionDenied`) before `ProvisionMailboxAsync`.
    5. `PendingMailboxRegistrationContractTests` (`Percolator.Infrastructure.Postgres.Tests/Contracts/`):
       add round-trip coverage for the new field **and** for
       `DeleteByApplicantAsync` (currently unexercised on both providers — the
       contract-parity gap; run against Sqlite + Postgres per
       `DEC-PG-CONTRACT-PARITY-VERIFICATION`).
    - Port reference: `IPendingMailboxRegistrationRepository`
      (`Percolator.Domain/Delivery/Ports/`) — the pending row is written via
      `SaveAsync(PendingMailboxRegistration)`; adding the field to the record
      flows through automatically once both entities map it.
  - **Verify:** contract suite on both providers; endpoint test — approved ACI +
    different `identity_key` + valid PoP → `PermissionDenied`.

### Batch 3 — desktop & chat correctness (T2)

- **IMP-3a [high]** Off-UI event subscriptions (`[R3-011]`/`[VM-017]`).
  `Percolator.Desktop/Features/Chats/ViewModels/ChatViewModel.cs`:
  - `:330` `PeerIdentityKeyChangedEvent` `SubscribeAwait` → add
    `.ObserveOnCurrentSynchronizationContext()` before `.SubscribeAwait`.
  - `:339` `PeerVerificationChangedEvent` — same.
  - `:350` `ChannelDisappearingTimerChangedEvent` `.Subscribe` — same.
  `Percolator.Desktop/Features/Inspector/ViewModels/ProfileInspectorViewModel.cs:155-172`
  — `PeerIdentityKeyChangedEvent` + `PeerVerificationChangedEvent`
  `SubscribeAwait` blocks — same fix.
  `Percolator.Desktop/Features/Chats/ViewModels/ChatComposerViewModel.cs:202-211`
  — `PeerVerificationChangedEvent` `SubscribeAwait` mutating
  `SafetyNumberNeedsApproval` — same fix; also serialize it with
  `RefreshSafetyNumberStateAsync` (the `PeerIdentityKeyChangedEvent` handler
  just above already shares the same channel check — ensure both run under the
  same marshal so no lost update).
  - **Verify:** existing `OffUiThreadTests`/`[VM-011]` harness — publish the
    event from a thread-pool thread; assert handlers ran on the dispatcher.
- **IMP-3b [high]** `ChatViewModel.cs:529-556` — below-window rows survive
  history clear.
  - **Why:** `OnMessagesLoaded` evicts only ids in `_headWindowIds`; rows merged
    by `LoadOlderMessagesAsync` are outside the window and linger in
    `_messagesList`/`_transcriptRows` after `ChannelHistoryClearedEvent`
    (`Percolator.Application/Connections/Events/ChannelHistoryClearedEvent.cs:11`).
  - **Change:** subscribe `eventSubscriber.ObserveEvent<ChannelHistoryClearedEvent>()`
    (`.ObserveOnCurrentSynchronizationContext()`, `.AddTo(ref Bag)`;
    `eventSubscriber` is already injected at ctor :241, the event is
    `IApplicationEvent`): when `evt.ChannelId == _channelId`, under `_lock`
    dispose + clear all `_messagesList` entries not in the fresh snapshot —
    simplest correct form: clear `_modelsById`/`_transcriptRows`/`_headWindowIds`
    entirely and let the next head-window load repopulate; also reset
    `HasOlderMessages`.
  - **Verify:** `Percolator.Desktop.Tests` — scroll up ≥1 page, publish
    `ChannelHistoryClearedEvent`, assert transcript rows empty.
- **IMP-3c [high]** `Percolator.Desktop/Features/Chats/ViewModels/ChatsSidebarViewModel.cs:52,543-570`
  — avatar permanently disappears after reload.
  - **Why:** `_groupAvatarFetches` (HashSet) suppresses every refetch after the
    first; each `ConversationStateService` rebuild hands new
    `ConversationSummaryModel`s with `AvatarBytes == null`.
  - **⚠️ Isolation/staleness traps:** `_groupAvatarFetches` is never cleared on
    persona switch, so a naive `Dictionary<channelId, byte[]>` cache would (a)
    leak avatar bytes across personas (`UISS-007`/`SYS-ISOLATED-PERSONAS`),
    (b) serve stale bytes forever after a mid-session avatar change,
    (c) grow unbounded. The cache must be capped, invalidated on avatar change,
    and cleared on persona switch.
  - **Change:**
    1. Replace `HashSet<Guid> _groupAvatarFetches` with
       `Dictionary<Guid, byte[]> _avatarCache` (drop entries for channels absent
       from the current `groups` list each reload — keeps it bounded and
       per-persona since the list itself is persona-scoped).
    2. In `RefreshGroupAvatarsAsync`: `group.AvatarBytes` empty +
       `_avatarCache.TryGetValue(channelId)` hit → assign cached bytes (no
       fetch); else fetch once, store on success. Don't cache nulls.
    3. Inject `IEventSubscriber` (`Percolator.PluginSdk.Events`) and subscribe
       `ObserveEvent<GroupAvatarChangedEvent>()` (`.ObserveOnCurrentSynchronizationContext()`,
       `.AddTo(ref Bag)`) → `_avatarCache.Remove(evt.ChannelId.Value)` so a
       mid-session avatar update refetches.
    4. Subscribe `_currentPersonaService.CurrentPersonaChanged`
       (`Observable<ActivePersonaModel?>`, same ObserveOn/AddTo pattern) →
       `_avatarCache.Clear()` — no avatar bytes survive a persona switch.
  - **Verify:** `Percolator.Desktop.Tests` — fetch once → reload → avatar still
    shown; publish `GroupAvatarChangedEvent` → refetch; `SelectPersona` → cache
    empty.
- **IMP-3d [high]** `ChatPayloadHandler.cs:961,1010` +
  `Percolator.Apps.Chat/Features/Messaging/ChatService.cs:511`
  — same-ms receipt sweeps.
  - **Change:** in all three sweep `foreach` loops, replace
    `msg.OrderingTimestampUnixMs <= targetMessage.OrderingTimestampUnixMs` with
    the composite ordering the `MessagePageCursor` was built for:
    `msg.OrderingTimestampUnixMs < targetMessage.OrderingTimestampUnixMs ||
    (msg.OrderingTimestampUnixMs == targetMessage.OrderingTimestampUnixMs &&
     msg.Id.CompareTo(targetMessage.Id) <= 0)`
    (`PayloadId` is a `SequentialTimeBased` GuidId implementing `IComparable`).
  - **Verify:** unit test — two outbound rows sharing `OrderingTimestampUnixMs`;
    receipt for the earlier id leaves the later unread.
- **IMP-3e [high]** `ChatPayloadHandler.cs:970,1019` — inbound receipts publish
  no event (`INV-APP-EVENT-BUS-DECOUPLING`).
  - **Change:** after each successful receipt mutation, publish
    `new ChannelMessagesReadEvent(context.ChannelId, dto.UpToPayloadId,
    _timeProvider.UtcNow, context.RecipientIdentityId /* owner */,
    context.SenderIdentityId /* reader */)` via `_eventPublisher` — already
    injected in `ChatPayloadHandler` (:48) and it's an `IApplicationEvent`.
    For the delivery receipt at :1019 use the same event (read/delivered both
    map to transcript refresh — the existing `ChannelMessagesReadEvent` already
    drives `_reloadCoordinator.TriggerReload()`; no new event type needed).
  - **Verify:** ingress test — inbound read receipt → event published with
    correct owner/reader; sidebar/VM refresh observed.
- **IMP-3f [high]** `ChatService.cs:169-196` (+`EditMessageAsync` ~:303,
  `DeleteMessageAsync` ~:388) — transcript row committed before outbox
  (`DEC-OUTBOX-FIRST`).
  - **Change — take option (b), pre-outbox validation:** the egress failure
    point is `OutboundEgressPipeline.cs:131`
    (`groupChannel?.RelayEndpoint == null → MISSING_RELAY_ENDPOINT`). In
    `SendMessageAsync`, `directChannel`/`groupChannel` are already resolved in
    scope before `_chatRepo.AddAsync(message)` (~:169) — fail there with
    `DomainError("MISSING_RELAY_ENDPOINT", …)` when the channel has neither
    `RelayEndpoint` nor `RelayIdentityId`; same guard in `EditMessageAsync` and
    `DeleteMessageAsync`. This removes the deterministic failure case; residual
    async distribution failures still produce a persisted outbox job —
    acceptable. Do **not** merely reorder `AddAsync` vs `SendPayloadAsync`.
  - **Verify:** send on a channel with no relay anchor → failure result, **no**
    transcript row persisted.

### Batch 4 — file transfer (T2, after DECIDE-2)

- **IMP-4a [high]** `GrpcSwarmTrackerClient.cs:47` — per DECIDE-2 (rotate):
  in `ResumeTransferAsync` (`FileTransferActionHandler.cs` ~:710), replace
  `transportContext.EphemeralPeerId` with `EphemeralSwarmPeerId.Generate()`
  (factory confirmed — `ApplicationValueObjects.cs`, used at :284) but persist
  it **only after `AnnounceAsync` succeeds** — together with `session` (see
  IMP-4b), so a failed announce leaves zero mutated state. The stale slot
  expires at the relay's 5-min TTL (accepted). Also fix `Unregister`'s swallowed
  `Removed=false` — surface it as a `LogWarning` at minimum.
  - **Verify:** transfer test — persist context, drop client (new seed), resume →
    announce succeeds under the fresh peer id.
- **IMP-4b [high]** `FileTransferActionHandler.cs:710-726` — Resumed persisted
  before fallible announce.
  - **Change:** persist **both** `session` and the rotated `transportContext`
    **after** `AnnounceAsync` succeeds: move
    `await _sessionRepository.SaveSessionAsync(session, ct)` and the
    `_transportStore.SaveTransportContextAsync(...)` write for the rotated peer
    id to after the `announceOutcome.IsFailure` check; on failure return without
    persisting — the previously saved Paused state stays intact, matching the
    adjacent comment.
  - **Verify:** announce-failure resume test → session remains Paused.
- **IMP-4c [high]** `FileTransferActionHandler.cs:326-359` — orphaned manifest
  blob on announce-fail.
  - **Change:** hoist `blobRef`/`manifestDist` outside the else block; in the
    `announceOutcome.IsFailure` branch, when the manifest was uploaded as a blob,
    best-effort remote delete. `_blobStorage` is `IBlobStorageService` (PluginSdk
    — no delete); the remote-delete port is `IRelayBlobClient.DeleteBlobAsync(Uri
    relayUri, BlobId blobId, ct)` (`Percolator.Application/Ports/IBlobStoragePorts.cs:25`,
    impl `Percolator.Infrastructure/Plugins/BlobStorage/RelayBlobClient.cs` —
    already DI-registered): add a ctor param + `_relayBlobClient` field, call
    `await _relayBlobClient.DeleteBlobAsync(new Uri(blobRef.RelayEndpointUri),
    blobRef.Id, ct)` wrapped in try/catch → `LogWarning`; never mask the original
    announce error.
  - **Verify:** announce-failure test → `DeleteBlobAsync` invoked with the blob id.

### Batch 5 — hygiene, QMS docs, test/harness (T3)

May run in parallel with batches 1–4 except where it touches batch-2 files.

- **IMP-5a** `Percolator.Relay/Adapters/Environment/ServeEnvBinder.cs:63-75` —
  document the five live `LIMITS__*` keys
  (`TLSHANDSHAKETIMEOUT`, `REQUESTHEADERSTIMEOUT`, `KEEPALIVETIMEOUT`,
  `MAXREQUESTHEADERCOUNT`, `MAXREQUESTHEADERSTOTALSIZE`) in
  `Percolator.Relay/Deploy/README.md` §7 table + `.env.example`.
- **IMP-5b** `Percolator.Relay/docker-compose.yml:61-62` + `Deploy/README.md` —
  document that `TRANSPORT__PORT`/`STUN__PORT` are container-internal and **fixed**
  (5100/3478); host-side remapping happens via `RELAY_TRANSPORT_PORT`/
  `RELAY_STUN_PORT` only. Add a comment in `.env.example` forbidding overrides
  of the internal keys under compose.
- **IMP-5c** `Percolator.Application/Hosting/RelayStartupWorkflow.cs:44,60` —
  exit-code contract.
  - Add `public const string OperationCancelled = "OPERATION_CANCELLED";` to
    `RelayLifecycleErrorCodes` (`Percolator.Application/Hosting/RelayLifecycleErrorCodes.cs`;
    `ExitCodeMapper` already maps the `RelayHostErrorCodes.OperationCancelled`
    literal → `HostExitCode.Cancelled`, so no mapper change needed).
  - In `RunAsync`, insert **before** the `catch (Exception ex)` (~:44):
    `catch (OperationCanceledException) when (ct.IsCancellationRequested)
    { stepResult = DomainResult.Failure(new DomainError(RelayLifecycleErrorCodes.OperationCancelled, "Startup cancelled.")); }`
  - `:60`: propagate `stepResult.Error.Code` instead of re-coding:
    `return DomainResult.Failure(new DomainError(stepResult.Error.Code,
    $"Startup step '{step.Name}' failed: {stepResult.Error.Description}"));` so
    `SecretParamsInvalid` reaches the `SecretLoadError(4)` mapper arm.
  - **Verify:** `Percolator.Application.Tests/Hosting/RelayLifecycleWorkflowTests`
    — OCE → `OPERATION_CANCELLED`; `SecretParamsInvalid` step failure → code
    preserved.
- **IMP-5d** `Percolator.Desktop/Features/Chats/Controls/ChatComposer.axaml.cs:111-124`
  — IME commit-Enter sends partial draft.
  - **⚠️ Trap:** `e.Key == Key.ImeProcessed` is a **mutually exclusive** enum
    value — the branch only runs when `e.Key` is `Enter`/`Return`, so that guard
    is a literal no-op. Avalonia 12 has no `TextBox.IsComposing`; the real state
    is `TextPresenter.PreeditText` on the TextBox's inner presenter
    (`PART_TextPresenter`).
  - **Change:** cache the presenter at load, then bail on non-empty preedit:
    in `ChatComposer()` or `OnLoaded`, get
    `_textPresenter = ComposerInput.GetVisualDescendants()
    .OfType<Avalonia.Controls.Presenters.TextPresenter>().FirstOrDefault();`
    (needs `using Avalonia.VisualTree;`). In `OnComposerKeyDown`, **before** the
    Enter branch: `if (!string.IsNullOrEmpty(_textPresenter?.PreeditText)) return;`
    — during an active IME composition the commit-Enter arrives while
    `PreeditText` is still set, so it no longer reaches `HandleEnterKey`.
  - **Verify:** manual/desktop test — CJK IME active preedit, Enter commits
    candidate without sending.
- **IMP-5e** `Percolator.Desktop/Features/Chats/Controls/ChatTranscriptView.axaml.cs:273-280`
  — prepend anchor consumed by unrelated extent growth.
  - **Change:** correlate the anchor to the prepend itself: record
    `_anchorOldExtent`/`_anchorOldOffset` and set `_prependAnchorPending` in the
    collection-changed handler when an `Add` lands at index 0 (the actual
    prepend), not at request time; on `ScrollChanged`, consume pending only for
    that prepend's growth; if the flush runs and extent didn't grow, still clear
    pending and call `_engine.NotifyPrependApplied()` so `_loadOlderArmed` is
    never stuck consumed.
  - **Verify:** `Percolator.Desktop.Tests` scroll-engine tests — tail append in
    the same flush as a prepend doesn't trigger the anchored offset.
- **IMP-5f** `VM-002` Avalonia-in-VM — `GroupCreationDialogViewModel.cs:308-341`,
  `ProfileInspectorViewModel.cs:872-905`, `CreatePersonaDialogViewModel.cs:259`,
  `PersonaProfileDrawerViewModel.cs:155`.
  - **Change:** introduce `IAvatarImageProcessor` in the Desktop composition root
    (Avalonia-facing service — Avalonia references are legal outside VMs):
    `Task<byte[]?> LoadDownscaledPngBytesAsync(string path, int maxDimension,
    CancellationToken ct)`. Move the `Bitmap`/`PixelSize` implementation there;
    inject the interface into the four VMs; delete the private
    `LoadDownscaledPngBytes` clones.
  - **Verify:** `Percolator.Desktop.Tests` — VMs no longer reference
    `Avalonia.Media.Imaging` (assert via `using` audit / existing VM-002 check).
- **IMP-5g** `source/SystemRequirements.md:52` — drop the `HMAC-SHA256(salt,
  remoteIp)` mechanism and the `DEC-SIGNAL-PARITY-RATE-LIMITING` citation from
  `SYS-PRE-CRYPTO-INGRESS-PROTECTION`; restate at outcome level
  (`system-requirements-spec.md:14-15,25`).
- **IMP-5h** `Percolator.Relay/Design.md:33` — fix `DEC-RELAY-PERVERB-ROOTS`
  text to match `AdminComposition.BuildProvider` (`Percolator.Relay/Composition/AdminComposition.cs`),
  which registers only: `AddPercolatorRelayPostgresPersistence`,
  `IExchangeRegistrationModerationService`, privacy-clamped logging, and
  `RemoveAll<IHostedService>` (no secrets, identity, or hosted lifecycle —
  consistent with `INV-RELAY-ADMIN-CONFINEMENT`). Replace the stale enumeration
  ("secrets, identity, pending-registration store") with that actual slice.
- **IMP-5i** `Percolator.Application/Design.md` — add the `Application.Hosting`
  subsystem and its public ports (`ILifecycleHandle`, `IStunResponderPort`,
  `IRelayOpsSnapshot`) + `IGroupWireCodec` to the traced scope.
- **IMP-5j** `Percolator.Relay/Design.md:22,23` — renumber §2 (…5,7,6,8 →
  sequential); fix the `INV-RELAY-PENDING-BOUND` anchor; resolve the dangling
  `SYS-METADATA-MINIMIZATION` reference (add the `SYS-*` entry or drop the cite;
  same cite exists in `DecisionRegister.md:131` — fix both together).
- **IMP-5k** `Percolator.Infrastructure.Tests/Fakes/FakeRelayMailboxCapabilityStore.cs:199,220,345,390`
  (+ `Percolator.Infrastructure.Windows.Tests` twin) — enforce `maxMailboxBytes`:
  track per-account cumulative bytes on `EnqueueRecord`; return
  `DomainResult.Failure(new DomainError("MAILBOX_QUOTA_EXCEEDED", …))` when the
  cumulative total would exceed the parameter — matching the real stores' 4
  sites. Then cover the endpoint mapping: `UnauthenticatedDeliveryEndpoint.cs:228,403`
  + `AuthenticatedRelayEndpoint.cs:840` `MAILBOX_QUOTA_EXCEEDED`→`ResourceExhausted`
  (assert in endpoint tests against the real store or an enforcing fake).
- **IMP-5l** `Percolator.Infrastructure.Windows.Tests/Transport/WindowsPeerGrpcTofuRoundTripTests.cs:131,155`
  + `Percolator.Infrastructure.Tests/Transport/PeerGrpcTofuRoundTripTests.cs:115,139`
  — bound the real-socket waits: `[Timeout(30_000)]` (or `[CancelAfter]`) on the
  test methods plus `.WaitAsync(TimeSpan.FromSeconds(30), ct)` on the
  round-trip calls.
- **IMP-5m** `LiveMailboxPushTests.cs:172-193` — replace
  `FindFreeCanonicalPort` probe-release-bind with retry-on-bind-failure (attempt
  up to N ports from `PortAllocator.AllocateAvailablePort()` — used by
  `TestRelayServer.cs:332`; relay `RelayEndpoint` validation requires the
  canonical 5100–5199 range, so `PortNumber(0)` is **not** usable here).
- **IMP-5n** `Percolator.ApplicationIntegrationTests/Harness/TestRelayServer.cs:320-333`
  — seam-contract-1 drift.
  - **Context:** both `StartHostedServicesStep` and `GenericHostLifetimeAdapter`
    are `internal` to `Percolator.Relay`, but `InternalsVisibleTo` already covers
    `Percolator.ApplicationIntegrationTests` (`Percolator.Relay.csproj:27`) —
    usable directly. The harness holds a `ServiceProvider`, not an `IHost`, so
    `GenericHostLifetimeAdapter` doesn't fit: write a tiny
    `HarnessLifetimePort : IHostLifetimePort` in the harness that runs
    `serviceProvider.GetServices<IHostedService>()` start/stop.
  - **Change:** mirror production ordering (`ServeComposition.PopulateStepList`):
    `ApplyMigrationsStep` (Postgres only, already present) →
    **`new StartHostedServicesStep(new HarnessLifetimePort(serviceProvider))` —
    ADD** → `ResolveRelayIdentityStep` → `StartStunResponderStep` — **gate on
    `RelayFeatureFlags.SwarmTracker`** via the harness's hosting policy →
    `StartTransportStep`. (Blob-root init already runs manually at :350 — keep
    as-is or fold into the step list; simplest is keeping it.) If lifecycle
    tests then double-run the pruner, remove their manual
    `RelayPendingRegistrationPruner` construction.
  - **Verify:** harness test asserting a hosted service (e.g. pruner) ran during
    boot.
- **IMP-5o** `Percolator.Relay.Tests/Composition/ServeCompositionTests.cs:72,83`
  — replace `NotContain(step)` with full ordered-name assertions per gated bundle
  (expected order from `PopulateStepList`: `InitializeBlobRoot`, `ApplyMigrations`,
  `StartHostedServices`, `ResolveRelayIdentity`, `StartStunResponder`,
  `StartTransport` minus gated exclusions).
- **IMP-5p** `Percolator.Relay.Tests/ProgramSmokeTests.cs:126-138` — replace the
  hard-coded `5178` with a port **outside** the canonical range obtained from a
  loopback `TcpListener` bound to port 0 (release before connect; a parallel
  relay test can never legitimately hold a non-canonical port, so the tiny
  probe-release race is benign here — unlike IMP-5m where the range is
  constrained).
- **IMP-5q** `Percolator.Infrastructure.Postgres.Tests/Contracts/PendingMailboxRegistrationContractTests.cs`
  — `DeleteByApplicantAsync` coverage lands inside IMP-2b step 5 (one commit).

### Execution rules

1. One IMP item (or the IMP-2b multi-file set) per commit; run the listed
   verification before moving on.
2. Batches are sequential: batch 2 edits `AuthenticatedRelayEndpoint` after
   batch 1's `AuthenticatedRelayEndpoint` change (IMP-1f) to avoid rebase churn.
3. Spec-named invariants touched by a fix get the spec text corrected in the
   same commit (IMP-5g..5j are pure-spec items; IMP-1a/1b may warrant a note in
   `HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK` if the fail-closed behavior needs
   documenting).
4. Batch 5 items are disjoint-file and may be parallelized freely; the sole
   overlap is IMP-2b step 5 owning `PendingMailboxRegistrationContractTests`.

### Status — complete

All IMP items implemented and committed on `code-review` (45 commits over
`main`). IMP-5q's `DeleteByApplicantAsync` coverage landed inside the IMP-2b
commit as planned. Deviations: `PendingMailboxRegistration.ApplicantIdentityKey`
is non-nullable on both providers (DECIDE-1); `StartHostedServicesStep` runs in
the harness via an internal `HarnessLifetimePort` since `TestRelayServer` has
no `IHost`; parity-test fixture moved to the canonical 5100-5199 lease range
(pre-existing breakage). Full suite: 3,326 passed / 0 failed; two flaky
parallel-run failures (Simulator port race, StrictNat accept timing) pass in
isolation.
