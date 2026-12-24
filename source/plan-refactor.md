# Percolator Integration Test Suite Refactor Plan (`plan-refactor.md`)

**Status**: `INT-REF-01` ✅ Complete; `INT-REF-02` 🟡 Harness Builders & 4 Replacement Journeys Authored (Journeys 3 & 4 Passing ✅; Journeys 1 & 2 Exposed 2 Production Bugs Scheduled in `INT-FIX-01..03`).

---

## 1. Goals, Anti-Brittleness Design & Testing Philosophy

`Percolator.ApplicationIntegrationTests` previously contained **12 scenario files (39 `[Test]` methods / 43 executed test cases, ~1m40s runtime)** that spun up full Kestrel TLS/gRPC relays, SQLite vaults, and `OutboxDispatchHost` workers to assert single negative guards while scattering `Services.CreateScope()` and raw command DTOs across test bodies.

This plan executes a **clean-slate replacement** of `Percolator.ApplicationIntegrationTests/Scenarios/` built on four principles:

1. **Complete Deletion of All 12 Existing Scenario Files (43 Test Cases)**: Every legacy file under `source/Percolator.ApplicationIntegrationTests/Scenarios/` has been deleted.
2. **Push Single-Component Negative Guards Down to Fast Unit / Endpoint Suites**: Per [`unit-testing.md`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Domain.Tests/unit-testing.md), pure protocol/endpoint rejections live in sub-second `Percolator.Domain.Tests`, `Percolator.Application.Tests`, `Percolator.Apps.*.Tests`, and `Percolator.Infrastructure.Tests` (`INT-REF-01` ✅).
3. **Encapsulate All DI, Command Construction & Async Convergence Behind Fluent Scenario Builders/Drivers**:
   - Scenario tests delegate orchestration and async state-convergence polling to four cohesive builders/drivers under `Harness/Builders/` (`PersonaSetupBuilder`, `DirectChatScenarioDriver`, `GroupScenarioDriver`, `FileTransferBundleBuilder`).
4. **Replace With 4 Cohesive, High-Signal E2E Journeys (~90% Test-Count Reduction)**:
   - **Journey 1 (`FullSystemGroupAndSwarmLifecycleIntegrationTests`)**: Flagship 5-peer full-system lifecycle (relay onboarding, PreKeys, encrypted avatars & profiles, 1:1 invite URL handshakes, zero-plaintext relay inspection, 6+ bidirectional messages, edits/reactions/tombstones, non-retroactive disappearing timers, declined & approved Peer Introductions, Group V2 creation, non-contact co-member profile/avatar sync, `ChangeMemberRoleAsync` admin grant, `InviteGroupMemberAsync` post-genesis invite, creator eviction, and `Peer5` late swarm file download).
   - **Journey 2 (`MultiDeviceAndAccountLifecycleIntegrationTests`)**: Secondary device (`DeviceId(2)`) provisioning, atomic `MismatchedDevices` 0-RTT `PreKey` self-healing across 1:1 and Group V2 MRM with zero counter gaps, device unlinking, and `DeleteAccount` (`uuids404`).
   - **Journey 3 (`StrictNatTransferPipeAndVaultLockIntegrationTests`)** ✅ **PASSING**: Blocked direct ICE forcing automatic zero-disk Relay `TransferPipe` TLS 1.3 mTLS streaming, followed by file-backed SQLite Vault Lock (`< 1s` socket teardown & tracker unregistration) and post-unlock transfer resume.
   - **Journey 4 (`MultiRelayIsolationAndOfflineRecoveryIntegrationTests`)** ✅ **PASSING**: Two distinct Sovereign Relays verifying Option 3A channel isolation (`DeterministicForDirect`), offline mailbox buffering, and outbox retry across a temporary relay outage.

---

## 2. Complete Deletion Manifest & Zero-Gap Coverage Audit

All **12 legacy files** in `source/Percolator.ApplicationIntegrationTests/Scenarios/` were audited (`INT-REF-01` ✅) and deleted (`INT-REF-02`):

| Deleted File (`Percolator.ApplicationIntegrationTests/Scenarios/`) | Deleted `[Test]` Methods (Count) | Replacement Destination |
| :--- | :--- | :--- |
| `SingleRelayOneToOneIntegrationTests.cs` | 2 | **Journey 1** (Phases 1–3). |
| `RelayedGroupChatIntegrationTests.cs` | 1 | **Journey 1** (Phases 5–7). |
| `ChatIntroductionIntegrationTests.cs` | 3 | **Journey 1** (Phase 4 Declined & Phase 8 Allowed); `ManualForwarding` in `Percolator.Apps.Chat.Tests`. |
| `MultiPeerInvitationIntegrationTests.cs` | 4 | **Journey 1** (`Peer1`, `Peer2`, `Peer4`, `Peer5`); unit guards in `HandshakeServiceTests` & `Percolator.Infrastructure.Tests`. |
| `MultiDeviceAndSelfHealingIntegrationTests.cs` | 3 | Disappearing timer + non-contact Group V2 `GroupSendFullToken` in **Journey 1**; multi-device + `DeleteAccount` in **Journey 2**. |
| `ProtocolSecurityRegressionTests.cs` | 4 (8 cases) | Zero-plaintext relay check + evicted-member `UNAUTHORIZED_GROUP` in **Journey 1**; token replay & SSRF `[TestCase]`s in `UnauthenticatedDeliveryEndpointTests` & `TrustedEndpointValidatorTests`. |
| `RelayPolicyEnforcementIntegrationTests.cs` | 5 | Verified in `AuthenticatedRelayEndpointTests` & `UnauthenticatedDeliveryEndpointTests` (`INT-REF-01` ✅). |
| `OfflineBufferingIntegrationTests.cs` | 1 | **Journey 4** ✅. |
| `MultiExchangeSameRelayReplyIntegrationTests.cs` | 1 | **Journey 4** ✅. |
| `FileTransferEndToEndIntegrationTests.cs` | 7 | Group V2 swarm & late join in **Journey 1** (Phase 8); `TransferPipe` + Vault Lock in **Journey 3** ✅; tampered-chunk / path-traversal / cert-mismatch in `Percolator.Infrastructure.Tests`. |
| `FileTransferTrackerAndPipeIntegrationTests.cs` | 5 | Live `SwarmTracker` + `TransferPipe` in **Journeys 1 & 3**; policy/quota unit guards in `Percolator.Infrastructure.Tests`. |
| `TransferPipeTls13FallbackIntegrationTests.cs` | 3 | Live TLS 1.3 mTLS zero-disk fallback in **Journey 3** ✅; cert-mismatch unit guards in `WebRtcPeerTransportTests` & `SdpSecurityValidatorAndCertStoreTests`. |

---

## 3. Implemented Builder & Scenario Driver Architecture (`Harness/`)

The following harness improvements and builders are already implemented in `Percolator.ApplicationIntegrationTests`:

1. **`TestPersonaNode` & `TestRelayServer` Fixes** ([TestPersonaNode.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.ApplicationIntegrationTests/Harness/TestPersonaNode.cs), [TestRelayServer.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.ApplicationIntegrationTests/Harness/TestRelayServer.cs)):
   - Isolated per-persona `LocalFileChunkStore` directory (`blobs_{personaId}` next to file-backed SQLite vaults; temp folder cleaned up on `DisposeAsync` for in-memory nodes) preventing false-positive shared `%LOCALAPPDATA%\Percolator\Blobs` cache hits.
   - Registered `IGroupWireCodec` (`ProtobufGroupWireCodec`) in `TestRelayServer` (required post-`FIX-02D` by `AnonymousGroupRelayEndpoint`).
   - Updated `SendChatAsync` to return `Task<PayloadId>` and added `ExpectedAvatarSha256` / `PublishedProfileRevision` tracking properties.
2. **`PersonaSetupBuilder`** ([PersonaSetupBuilder.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.ApplicationIntegrationTests/Harness/Builders/PersonaSetupBuilder.cs)):
   - Fluent `.WithFileBackedVault(...)`, `.WithBlockedDirectIce()`, `.WithFileTransfersEnabled()`, `.LinkedTo(...)`, `.WithPublishedProfile(bio, avatarSeed)` (generates valid IEEE-802.3 CRC-32 PNG chunks compatible with `StreamingAesGcmCryptoService.TryScrubPngAsync` and invokes `IProfileSyncWorkflow.PublishOwnProfileAsync`).
3. **`DirectChatScenarioDriver`** ([DirectChatScenarioDriver.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.ApplicationIntegrationTests/Harness/Builders/DirectChatScenarioDriver.cs)):
   - `ConnectViaInviteUrlAsync` (handles both first-time TOFU contact approval and second-relay Option 3A channel activation), `SendAndAwaitAsync`, `EditAndAwaitAsync`, `ReactAndAwaitAsync`, `DeleteAndAwaitTombstoneAsync`, `SetDisappearingTimerAndAwaitSyncAsync`, `PurgeExpiredAndAssertAsync`, `WaitForPeerProfileWithAvatarAsync`, and `IntroduceAsync` (declined & approved branches).
4. **`GroupScenarioDriver`** ([GroupScenarioDriver.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.ApplicationIntegrationTests/Harness/Builders/GroupScenarioDriver.cs)):
   - `CreateAsync`, `PromoteToAdminAndConvergeAsync`, `InviteAndAcceptAsync`, `EvictAndConvergeAsync`, `BroadcastAndVerifyAsync`, `SetDisappearingTimerAndConvergeAsync`, `PurgeExpiredAndAssertAsync`, and `WaitForCoMemberProfilesAndAvatarsAsync`.
5. **`FileTransferBundleBuilder` & `SwarmTransferDriver`** ([FileTransferBundleBuilder.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.ApplicationIntegrationTests/Harness/Builders/FileTransferBundleBuilder.cs)):
   - Deterministic multi-file generator + SHA-256 tracking, `WaitForPendingOffersAsync`, `AcceptOnlyAsync`, `AcceptAndAwaitVerifiedSeedingAsync`, and `StopSeedingAndAssertCleanTeardownAsync`.

---

## 4. Root-Cause Diagnosis of Remaining Test Failures

Executing the 4 journeys immediately validated **Journeys 3 & 4 (Passing ✅)** and **Phases 1–4 of Journey 1 (Passing ✅)**, and uncovered **two real production bugs in `Percolator.Application`** that blocked Group V2 non-contact convergence and concurrent 1:1 ratchet stepping:

### Bug A — Non-Contact Pending-to-Active Group Co-Member Handshakes Quarantined in `HandshakeResponder` (Blocks Journeys 1 & 2)
- **Observed Failure**: In both Journey 1 (Phase 5) and Journey 2, `Peer1` (`Alice`) creates a Group V2 inviting `[Peer2, Peer3]` where `Peer2` and `Peer3` are **non-contacts**. `Peer2` accepts (Epoch `1`). When `Peer3` accepts (`PromotePending` → Epoch `2`), `Peer1` converges to Epoch `2`, **while `Peer2` stays permanently stuck at Epoch `1`**.
- **Exact Root Cause**:
  1. When `Peer3` promotes to `Active` at Epoch `2`, `GroupLifecycleService.FanOutGroupChangeAsync` sends `GroupChangeDto` via pairwise 0-RTT `PreKey` (`DeliveryRoute.RelayedOneToOne`, authorized on the relay by `Peer3`'s `GroupSendFullToken`) to non-contact `Peer2`.
  2. On `Peer2`, `InboundIngressPipeline` dispatches the 0-RTT `InboundHandshakeEnvelope` to `HandshakeResponder.ReceiveInvitationAsync` ([HandshakeResponder.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Handshake/HandshakeResponder.cs#L100-L152)).
  3. Because `Peer2` has no `PeerContact` for `Peer3`, `HandshakeResponder` calls `IsActiveGroupCoMemberAsync(envelope, ct)`.
  4. However, on `Peer2` (still at Epoch `1`), **`Peer3` is still in `group.PendingMembers` (`MembershipState.Invited`), NOT `group.ActiveMembers`** — because the Epoch-2 `GroupChange` is inside the very handshake envelope being evaluated!
  5. `IsActiveGroupCoMemberAsync` returns `false`, causing `HandshakeResponder` to **quarantine `Peer3`'s `GroupChange` envelope into `_pendingHandshakeRepo` as an unapproved stranger 1:1 contact request (`ContactState.PendingApproval`)**! Not only does `Peer2` never apply Epoch `2`, it also receives a spurious 1:1 contact request from non-contact co-member `Peer3`.
  6. Note that **FIX-09** ([InboundIngressPipeline.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Ingress/InboundIngressPipeline.cs#L616-L640)) already added coalesced relay reconciliation (`_groupReconcileGate.ExecuteCoalescedAsync` → `_groupStateSynchronizer.ReconcileFromRelayAsync`) for pending-author `InboundGroupEnvelope` (`SenderKey`) frames, **but `HandshakeResponder.IsActiveGroupCoMemberAsync` was missed**.

### Bug B — Mismatched Pairwise `DirectRatchetSession` Lock Keys Across Egress, Ingress & Handshake (Causes `DECRYPTION_FAILED` Under Concurrent 1:1 Traffic)
- **Observed Failure**: In Journey 1 Phase 4, rapid bidirectional 1:1 traffic (`IProfileSyncWorkflow.ShareProfileWithPeerAsync` overlapping with `RequestIntroductionConsentAsync`) triggered `DECRYPTION_FAILED: Associated Data or ciphertext authentication failed` on `Peer3`.
- **Exact Root Cause**:
  1. `IRatchetSessionRepository` keys `DirectRatchetSession` per account+device pair `(localIdentityId, localDeviceId, remoteIdentityId, remoteDeviceId)` (relay-independent, matching Signal's `ProtocolAddress`).
  2. However, the codebase acquires **different lock keys (or no lock at all)** when loading, stepping, and saving the same `DirectRatchetSession`:
     - **Egress** ([PairwiseDeviceEncryptor.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Egress/PairwiseDeviceEncryptor.cs#L94-L96)): locks `ChannelId.DeterministicForDirect(job.OwnerIdentityId, targetId)` (**2-argument** relay-agnostic pair ID).
     - **Direct Ingress** ([InboundIngressPipeline.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Ingress/InboundIngressPipeline.cs#L442)): locks `direct.ChannelId` (**3-argument** per-relay `ChannelId.DeterministicForDirect(owner, peer, relayEndpoint)` or `group.ChannelId` — a **different `Guid`**!).
     - **Handshake & Session Recovery** ([HandshakeInitiator.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Handshake/HandshakeInitiator.cs#L172), [HandshakeResponder.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Handshake/HandshakeResponder.cs#L336-L432), [InboundIngressPipeline.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Ingress/InboundIngressPipeline.cs#L345-L355)): mutate/save/delete `DirectRatchetSession` with **no `IChannelLockService` lock**, and `HandshakeResponder.ProcessActiveInvitationAsync` calls `_sessionRepo.SaveSessionAsync(session)` *after* invoking `HandleInboundAsync` instead of persisting the session before dispatching to app handlers.
  3. Whenever inbound decryption and background `OutboxWorker` encryption overlap for the same peer, they race without mutual exclusion and overwrite each other's `DirectRatchetSession` state in SQLite.

---

## 5. Remediation & Verification Execution Tickets

### `INT-REF-01` ✅ — Pre-Deletion Fast Unit/Endpoint Guard Audit (DONE)
- Added 5 single-endpoint policy & token-replay unit tests in [AuthenticatedRelayEndpointTests.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure.Tests/Transport/Endpoints/AuthenticatedRelayEndpointTests.cs) and [UnauthenticatedDeliveryEndpointTests.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure.Tests/Transport/Endpoints/UnauthenticatedDeliveryEndpointTests.cs) (`Passed 9/9`).

---

### `INT-FIX-01` ⬜ — Application: Coalesced Relay Reconciliation for Pending-to-Active Group Co-Member Handshakes
- **Allowed Projects**: `Percolator.Application`, `Percolator.Application.Tests` (plus compile-fix constructor call sites in test doubles/DI if needed).
- **Changes**:
  1. In [HandshakeResponder.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Handshake/HandshakeResponder.cs):
     - Constructor-inject `IGroupStateSynchronizer` and `IGroupReconcileGate` (already registered in `Percolator.Application.DependencyInjection` and already injected into `InboundIngressPipeline`).
     - Update `IsActiveGroupCoMemberAsync(InboundHandshakeEnvelope envelope, CancellationToken ct)`:
       - First check if `envelope.SenderIdentityId` is already in `ActiveMembers` of the target group (`envelope.GroupChannelId` when valid, otherwise `GetAllGroupsForOwnerAsync(envelope.RecipientIdentityId)`) where `envelope.RecipientIdentityId` is in `ActiveMembers`; if so, return `true`.
       - Otherwise, find any candidate `GroupChannel` where `ActiveMembers` contains `envelope.RecipientIdentityId` **and `PendingMembers` contains `envelope.SenderIdentityId`**.
       - For each such candidate group, run coalesced reconciliation (rate-limited by FIX-09's 5s cooldown):
         ```csharp
         var reconcileResult = await _groupReconcileGate.ExecuteCoalescedAsync(
             candidateGroup.Id,
             envelope.RecipientIdentityId,
             token => _groupStateSynchronizer.ReconcileFromRelayAsync(candidateGroup.Id, envelope.RecipientIdentityId, token),
             ct).ConfigureAwait(false);
         if (reconcileResult.IsSuccess)
         {
             var refreshed = await _channelRepo.GetGroupByIdAsync(candidateGroup.Id, ct).ConfigureAwait(false);
             if (refreshed != null &&
                 refreshed.ActiveMembers.Any(m => m.Id == envelope.RecipientIdentityId) &&
                 refreshed.ActiveMembers.Any(m => m.Id == envelope.SenderIdentityId))
             {
                 return true;
             }
         }
         ```
  2. Add a focused unit test in `Percolator.Application.Tests` (`HandshakeResponderTests`):
     - When `Recipient` has `Sender` in `GroupChannel.PendingMembers` (no `PeerContact`) and `IGroupStateSynchronizer.ReconcileFromRelayAsync` promotes `Sender` to `ActiveMembers`, `ReceiveInvitationAsync` processes the 0-RTT `PreKey` envelope as `isGroupCoMemberOnly: true` (zero `_pendingHandshakeRepo.SavePendingHandshakeAsync`, zero `_contactCoordinator.HandleInboundRequestAsync`).
     - When `ReconcileFromRelayAsync` leaves `Sender` in `PendingMembers` (not yet promoted on relay), `IsActiveGroupCoMemberAsync` returns `false` and does **not** establish a session.
- **Verify**: `dotnet test source/Percolator.Application.Tests --no-restore --verbosity minimal` passes.

---

### `INT-FIX-02` ⬜ — Application & Apps.Chat: Canonical Pairwise `DirectRatchetSession` Locking & `ShareProfileWithPeerAsync` Cleanup
- **Allowed Projects**: `Percolator.Application`, `Percolator.Application.Tests`, `Percolator.Apps.Chat`, `Percolator.Apps.Chat.Tests`.
- **Changes**:
  1. Standardize **all** `DirectRatchetSession` critical sections on the canonical 2-argument pair lock `var pairwiseLockId = ChannelId.DeterministicForDirect(localIdentityId, remoteIdentityId);` via `IChannelLockService`:
     - [InboundIngressPipeline.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Ingress/InboundIngressPipeline.cs#L442) (`ProcessDirectAsync`): change `_channelLockService.AcquireLockAsync(direct.ChannelId, ct)` to `_channelLockService.AcquireLockAsync(ChannelId.DeterministicForDirect(direct.RecipientIdentityId, direct.SenderIdentityId), ct)` (keeping the lock scoped strictly around `GetSessionAsync` → ratchet step → `DecryptAesGcm` → `SaveSessionAsync`, released before `TryActivatePendingOutboundChannelAndContactAsync` and `DispatchPlaintextAsync`).
     - [InboundIngressPipeline.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Ingress/InboundIngressPipeline.cs#L345-L355) (`RecoverResendableSessionAsync`): acquire `ChannelId.DeterministicForDirect(envelope.RecipientIdentityId, envelope.SenderIdentityId)` around `_sessionRepository.DeleteSessionAsync(...)` (release before network `FetchPreKeyBundleAnonymousAsync`).
     - [HandshakeInitiator.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Handshake/HandshakeInitiator.cs#L172): inject `IChannelLockService` into `HandshakeInitiator` and acquire `ChannelId.DeterministicForDirect(initiatorIdentityId, responderIdentityId)` around `_sessionRepo.SaveSessionAsync(session, ct)` + outbox enqueue.
     - [HandshakeResponder.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Handshake/HandshakeResponder.cs#L335-L433) (`ProcessActiveInvitationAsync`): inject `IChannelLockService` into `HandshakeResponder`, perform X3DH/PQXDH session derivation + optional `StepReceivingChain(0)` decryption + `_sessionRepo.SaveSessionAsync(session, ct)` + `_deviceRegistrationStore.UpsertIdentityKeyAsync(...)` inside `using (await _channelLockService.AcquireLockAsync(ChannelId.DeterministicForDirect(envelope.RecipientIdentityId, envelope.SenderIdentityId), ct))`, and **release the lock before invoking `appFilter` / `_groupKeyDistributionService` / `appRouter` handlers** (preventing lock-hold across downstream handlers while guaranteeing any reply triggered by a handler sees the saved session).
  2. In [ProfileSyncWorkflow.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Apps.Chat/Features/Profiles/ProfileSyncWorkflow.cs#L313-L325) (`ShareProfileWithPeerAsync`):
     - Pass `_localDeviceContext.LocalDeviceId` (or `DeviceId.Primary` fallback when unset) instead of `default(DeviceId)` on `ShareProfileCapabilityCommand` (and add an optional `RelayEndpoint? relayEndpoint = null` parameter or overload if multiple direct channels exist for the peer across relays, looking up `ChannelId.DeterministicForDirect(ownerId, peerId, relayEndpoint)` when provided).
- **Verify**:
  - `dotnet test source/Percolator.Application.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --verbosity minimal`

---

### `INT-FIX-03` ⬜ — Integration Suite: Re-Enable `IProfileSyncWorkflow.ShareProfileWithPeerAsync` & Stabilize Journeys 1–4 (`4/4` Green)
- **Allowed Projects**: `Percolator.ApplicationIntegrationTests` (and targeted production bugfixes only if Phases 6–8 of Journey 1 expose an additional post-`fix-implementation.md` defect).
- **Changes**:
  1. In [DirectChatScenarioDriver.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.ApplicationIntegrationTests/Harness/Builders/DirectChatScenarioDriver.cs#L358-L362) (`ShareProfileOrCapabilityAsync`): restore calling `IProfileSyncWorkflow.ShareProfileWithPeerAsync` when `sender.PublishedProfileRevision > 0` so Journey 1 exercises the real production 1:1 profile-sync workflow end-to-end under `INT-FIX-02`'s canonical session lock.
  2. Run all 4 E2E integration journeys (`FullSystemGroupAndSwarmLifecycleIntegrationTests`, `MultiDeviceAndAccountLifecycleIntegrationTests`, `StrictNatTransferPipeAndVaultLockIntegrationTests`, `MultiRelayIsolationAndOfflineRecoveryIntegrationTests`) and resolve any remaining timing/assertion issues through Phase 8 of Journey 1 and Step 6 of Journey 2.
- **Verify**: `dotnet test source/Percolator.ApplicationIntegrationTests/Percolator.ApplicationIntegrationTests.csproj --no-restore --verbosity minimal` passes **4/4** (`Failed: 0, Passed: 4, Skipped: 0`).

---

### `INT-REF-03` ⬜ — Full-Solution Verification & QMS Hygiene Gate
- Run `dotnet test source/Percolator.sln --no-restore --verbosity minimal` (`0` build errors, `0` failed tests, `0` skipped tests; `Percolator.ApplicationIntegrationTests` executes **4/4 E2E tests**).
- Run `source/.gemini/skills/qms-implementation-review-cycle/scripts/validate-qms-compliance.ps1`.
