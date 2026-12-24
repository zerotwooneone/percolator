# Percolator Integration Test Suite Refactor Plan (`plan-refactor.md`)

**Status**: `INT-REF-01` ✅ Complete; `INT-REF-02` 🟡 Harness Builders & 4 Replacement Journeys Authored (Journeys 3 & 4 Passing ✅; Journeys 1 & 2 Exposed Production Protocol/Concurrency Gaps Scheduled in `INT-FIX-01..03` with Full Signal-Protocol Parity).

---

## 1. Goals, Signal-Protocol Parity & Anti-Brittleness Design

`Percolator.ApplicationIntegrationTests` previously contained **12 scenario files (39 `[Test]` methods / 43 executed test cases, ~1m40s runtime)** that spun up full Kestrel TLS/gRPC relays, SQLite vaults, and `OutboxDispatchHost` workers to assert single negative guards while scattering `Services.CreateScope()` and raw command DTOs across test bodies.

This plan executes a **clean-slate replacement** of `Percolator.ApplicationIntegrationTests/Scenarios/` governed by four principles:

1. **Never Do Worse Than Signal's Protocol (Prove Any Stricter Defense)**:
   - Every group catch-up, identity-key pin, and Double Ratchet session lock must match `Signal-Server` + `libsignal` (`GroupsV2StateProcessor`, `SignalIdentityKeyStore`, `SignalSessionLock`). Where Percolator adds a stricter defense for untrusted relays (such as pre-decrypt OPK protection via `SYS-CONTACT-CONSENT-GATE` and anchoring non-contact co-member `IdentityKey`s to `GroupMasterKey`-authenticated `GroupMemberProfileCredential`s), it must compose cleanly without breaking legitimate Group V2 flows.
2. **Complete Deletion of All 12 Existing Scenario Files (43 Test Cases)** & **Migration of Single-Component Negative Guards to Fast Unit/Endpoint Suites** (`INT-REF-01` ✅, per [`unit-testing.md`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Domain.Tests/unit-testing.md)).
3. **Encapsulate All DI, Command Construction & Async Convergence Behind Fluent Scenario Builders/Drivers** (`Harness/Builders/`).
4. **Replace With 4 Cohesive, High-Signal E2E Journeys (~90% Test-Count Reduction)**:
   - **Journey 1 (`FullSystemGroupAndSwarmLifecycleIntegrationTests`)**: Flagship 5-peer full-system lifecycle.
   - **Journey 2 (`MultiDeviceAndAccountLifecycleIntegrationTests`)**: Secondary device (`DeviceId(2)`) provisioning, atomic `MismatchedDevices` 0-RTT `PreKey` self-healing across 1:1 and Group V2 MRM with zero counter gaps, device unlinking, and `DeleteAccount` (`uuids404`).
   - **Journey 3 (`StrictNatTransferPipeAndVaultLockIntegrationTests`)** ✅ **PASSING**: Blocked direct ICE forcing automatic zero-disk Relay `TransferPipe` TLS 1.3 mTLS streaming, followed by file-backed SQLite Vault Lock (`< 1s` teardown) and post-unlock transfer resume.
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

The following harness improvements and builders are implemented in `Percolator.ApplicationIntegrationTests`:

1. **`TestPersonaNode` & `TestRelayServer` Fixes** ([TestPersonaNode.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.ApplicationIntegrationTests/Harness/TestPersonaNode.cs), [TestRelayServer.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.ApplicationIntegrationTests/Harness/TestRelayServer.cs)):
   - Isolated per-persona `LocalFileChunkStore` directory (`blobs_{personaId}` next to file-backed SQLite vaults; temp folder cleaned up on `DisposeAsync` for in-memory nodes).
   - Registered `IGroupWireCodec` (`ProtobufGroupWireCodec`) in `TestRelayServer` (required post-`FIX-02D` by `AnonymousGroupRelayEndpoint`).
   - Updated `SendChatAsync` to return `Task<PayloadId>` and added `ExpectedAvatarSha256` / `PublishedProfileRevision` tracking properties.
2. **`PersonaSetupBuilder`** ([PersonaSetupBuilder.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.ApplicationIntegrationTests/Harness/Builders/PersonaSetupBuilder.cs)):
   - Fluent `.WithFileBackedVault(...)`, `.WithBlockedDirectIce()`, `.WithFileTransfersEnabled()`, `.LinkedTo(...)`, `.WithPublishedProfile(bio, avatarSeed)` (valid IEEE-802.3 CRC-32 PNG chunks + `IProfileSyncWorkflow.PublishOwnProfileAsync`).
3. **`DirectChatScenarioDriver`** ([DirectChatScenarioDriver.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.ApplicationIntegrationTests/Harness/Builders/DirectChatScenarioDriver.cs)):
   - `ConnectViaInviteUrlAsync`, `SendAndAwaitAsync`, `EditAndAwaitAsync`, `ReactAndAwaitAsync`, `DeleteAndAwaitTombstoneAsync`, `SetDisappearingTimerAndAwaitSyncAsync`, `PurgeExpiredAndAssertAsync`, `WaitForPeerProfileWithAvatarAsync`, and `IntroduceAsync`.
4. **`GroupScenarioDriver`** ([GroupScenarioDriver.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.ApplicationIntegrationTests/Harness/Builders/GroupScenarioDriver.cs)):
   - `CreateAsync`, `PromoteToAdminAndConvergeAsync`, `InviteAndAcceptAsync`, `EvictAndConvergeAsync`, `BroadcastAndVerifyAsync`, `SetDisappearingTimerAndConvergeAsync`, `PurgeExpiredAndAssertAsync`, and `WaitForCoMemberProfilesAndAvatarsAsync`.
5. **`FileTransferBundleBuilder` & `SwarmTransferDriver`** ([FileTransferBundleBuilder.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.ApplicationIntegrationTests/Harness/Builders/FileTransferBundleBuilder.cs)):
   - Deterministic multi-file generator + SHA-256 tracking, `WaitForPendingOffersAsync`, `AcceptOnlyAsync`, `AcceptAndAwaitVerifiedSeedingAsync`, and `StopSeedingAndAssertCleanTeardownAsync`.

---

## 4. Root-Cause Diagnosis & Signal-Protocol Gap Analysis

Running the 4 E2E journeys validated **Journeys 3 & 4 (Passing ✅)** and **Phases 1–4 of Journey 1 (Passing ✅)**, while exposing **three real production protocol/concurrency gaps** relative to `Signal-Server` + `libsignal`:

### Gap A — Pending → Active Non-Contact Group Co-Member Handshakes Quarantined Before Revision Catch-Up (Blocks Journeys 1 & 2)
- **Signal Reference (`Signal-Server` + `GroupsV2StateProcessor`)**:
  - `Signal-Server` never pushes `GroupChange`s; the mutating client fans them out using `GroupSendFullToken` to authorize anonymous PreKey fetches and Sealed Sender delivery to non-contact co-members.
  - Signal clients decrypt `PreKeySignalMessage`s first and defer Message Request filtering to `MessageContentProcessor`, where `GroupsV2StateProcessor` catches up local group revision from the server before authorizing the sender.
- **Percolator Bug**:
  - Percolator enforces a stricter pre-decrypt OPK/DoS gate (`SYS-CONTACT-CONSENT-GATE`) in [HandshakeResponder.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Handshake/HandshakeResponder.cs#L100-L152). When `Peer3` promotes from `Pending` → `Active` (Epoch `2`) and sends a pairwise 0-RTT `PreKey` `InboundHandshakeEnvelope` to non-contact `Peer2` (still at Epoch `1`), `IsActiveGroupCoMemberAsync` checks local `ActiveMembers` where `Peer3` is still in `PendingMembers`, returns `false`, and quarantines the `GroupChange` envelope into `_pendingHandshakeRepo` as a stranger 1:1 contact request (`ContactState.PendingApproval`).
  - **FIX-09** added coalesced, 5s-cooldown-gated relay catch-up (`_groupReconcileGate` → `ReconcileFromRelayAsync`) for `InboundGroupEnvelope`, but missed `HandshakeResponder`.

### Gap B — Disconnected Identity-Key Pin Stores Between `Application` Transport & `Apps.Chat` Group Credentials (`SignalIdentityKeyStore` Parity)
- **Signal Reference (`SignalIdentityKeyStore`)**:
  - Signal maintains **one** per-account TOFU identity-key table (`isTrustedIdentity` / `saveIdentity`) consulted across Sealed-Sender `SenderCertificate` validation, `PreKeyBundle` signature verification, X3DH responder sessions, and group member identity checks.
- **Percolator Bug**:
  - **FIX-25** created owner-scoped `IPeerIdentityKeyPinStore` (`VerifyOrPinAsync(localOwnerId, peerId, observedKey, observedAtUtc)`), **but zero classes in `Percolator.Application` call it**! `GroupRosterProfileSyncService` pins verified `GroupMemberProfileCredential.IdentityPublicKey`s in `IPeerIdentityKeyPinStore`, while `HandshakeResponder`, `InboundIngressPipeline`, `PairwiseDeviceEncryptor`, `MismatchedDeviceHealer`, and `GroupKeyDistributionService` only check `_deviceStore.GetIdentityKeyAsync(peerId)` (neither owner-scoped nor connected to `IPeerIdentityKeyPinStore`).
  - Without unifying on `IPeerIdentityKeyPinStore` (and pinning verified `GroupMemberProfileCredential.IdentityPublicKey`s synchronously during `GroupStateSynchronizer.ReconcileFromRelayAsync`), an untrusted relay could serve a MitM `PreKeyBundle` (`IK_evil`) for a non-contact co-member whose genuine `IK_real` was already authenticated under `GroupMasterKey`!

### Gap C — Mismatched `DirectRatchetSession` Lock Keys Across Egress, Ingress & Handshake (`SignalSessionLock` Parity)
- **Signal Reference (`SignalSessionLock` / `SessionCipher.SESSION_LOCK`)**:
  - Every `SessionStore` read-modify-write operation (`SessionBuilder`, `SessionCipher.encrypt`, `SessionCipher.decrypt(PreKeySignalMessage)`, `SessionCipher.decrypt(SignalMessage)`, `deleteSession`) acquires the **same** session lock and releases it immediately after `storeSession` **before** running application message processors.
- **Percolator Bug**:
  - `IRatchetSessionRepository` is keyed by `(localIdentityId, localDeviceId, remoteIdentityId, remoteDeviceId)`, yet [PairwiseDeviceEncryptor.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Egress/PairwiseDeviceEncryptor.cs#L94) locks `ChannelId.DeterministicForDirect(owner, target)` (2-arg), [InboundIngressPipeline.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Ingress/InboundIngressPipeline.cs#L442) locks `direct.ChannelId` (3-arg per-relay ID or `group.ChannelId`), and `HandshakeInitiator` / `HandshakeResponder` acquire **no session lock at all** (with `HandshakeResponder` also calling `SaveSessionAsync` *after* running app handlers). Concurrent ingress/egress ratchet steps overwrite `DirectRatchetSession` in SQLite and trigger `DECRYPTION_FAILED`.

---

## 5. Remediation & Verification Execution Tickets

### `INT-REF-01` ✅ — Pre-Deletion Fast Unit/Endpoint Guard Audit (DONE)
- Added 5 single-endpoint policy & token-replay unit tests in [AuthenticatedRelayEndpointTests.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure.Tests/Transport/Endpoints/AuthenticatedRelayEndpointTests.cs) and [UnauthenticatedDeliveryEndpointTests.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure.Tests/Transport/Endpoints/UnauthenticatedDeliveryEndpointTests.cs) (`Passed 9/9`).

---

### `INT-FIX-01` ⬜ — Application: Coalesced Group Catch-Up in `HandshakeResponder` & Unified `IPeerIdentityKeyPinStore` Anchoring (`GroupsV2StateProcessor` + `SignalIdentityKeyStore` Parity)
- **Allowed Projects**: `Percolator.Application`, `Percolator.Infrastructure`, `Percolator.Application.Tests`, `Percolator.Infrastructure.Tests`, `Percolator.Apps.Chat.Tests` (for `IPeerIdentityKeyPinStore` test-double compile alignment).
- **Changes**:
  1. **Synchronous Roster Credential Identity-Key Pinning in `GroupStateSynchronizer`** ([GroupStateSynchronizer.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Groups/GroupStateSynchronizer.cs)):
     - Constructor-inject `IPeerIdentityKeyPinStore` (`AddScoped`, already registered in `AddTransportInfrastructure()`).
     - In `ReconcileFromRelayAsync`, after `group.Rebase(...)` succeeds, iterate `group.ActiveMembers` where `member.Id != localOwnerId && member.ProfileCredential is { } cred`: if `cred.VerifySignature(channelId, member.Id, _cryptoEngine)` is `true`, call `await _identityKeyPinStore.VerifyOrPinAsync(localOwnerId, member.Id, cred.IdentityPublicKey, _timeProvider.UtcNow, ct)` so every co-member's `GroupMasterKey`-authenticated `IdentityKey` is pinned *before* `ReconcileFromRelayAsync` returns (eliminating even the first-message TOFU window against an untrusted relay).
  2. **Coalesced Pending → Active Catch-Up & Owner-Scoped Pin Verification in `HandshakeResponder`** ([HandshakeResponder.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Handshake/HandshakeResponder.cs)):
     - Constructor-inject `IGroupStateSynchronizer`, `IGroupReconcileGate`, and `IPeerIdentityKeyPinStore`.
     - In `ReceiveInvitationAsync`:
       - When `contact == null || contact.State == ContactState.PendingApproval`:
         - Call `await IsActiveGroupCoMemberAsync(envelope, ct)`:
           1. Check if `envelope.SenderIdentityId` is already in `ActiveMembers` of the target group (`envelope.GroupChannelId` when valid, else `GetAllGroupsForOwnerAsync(envelope.RecipientIdentityId)`) where `envelope.RecipientIdentityId` is in `ActiveMembers`.
           2. If not, find candidate groups where `ActiveMembers` contains `envelope.RecipientIdentityId` **and `PendingMembers` contains `envelope.SenderIdentityId`**. For each candidate group, invoke `_groupReconcileGate.ExecuteCoalescedAsync(candidate.Id, envelope.RecipientIdentityId, token => _groupStateSynchronizer.ReconcileFromRelayAsync(candidate.Id, envelope.RecipientIdentityId, token), ct)` (rate-limited by FIX-09's 5s cooldown), reload the group, and return `true` if `ActiveMembers` now contains both `RecipientIdentityId` and `SenderIdentityId`.
         - When `IsActiveGroupCoMemberAsync` returns `true`:
           - Verify `envelope.SenderIdentityKey` against both `_deviceRegistrationStore.GetIdentityKeyAsync(envelope.SenderIdentityId, ct)` (legacy device store) **and** `await _identityKeyPinStore.VerifyOrPinAsync(envelope.RecipientIdentityId, envelope.SenderIdentityId, envelope.SenderIdentityKey, _timeProvider.UtcNow, ct)`. If either mismatches (`IdentityPinOutcome.KeyMismatch`), fail closed with `DomainError("IDENTITY_KEY_MISMATCH", ...)` **before** consuming any OPK or creating a session!
           - Proceed to `ProcessActiveInvitationAsync(envelope, isGroupCoMemberOnly: true, ct)` (zero `_pendingHandshakeRepo`, zero `PeerContact`, zero `DirectChannel`).
       - For active contacts (`contact.State == ContactState.Active`), also record `_identityKeyPinStore.VerifyOrPinAsync(envelope.RecipientIdentityId, envelope.SenderIdentityId, envelope.SenderIdentityKey, _timeProvider.UtcNow, ct)` upon key match.
  3. **Unify `IPeerIdentityKeyPinStore` Across Remaining `Percolator.Application` Key Checks**:
     - Inject `IPeerIdentityKeyPinStore` into `InboundIngressPipeline`, `PairwiseDeviceEncryptor`, `MismatchedDeviceHealer`, and `GroupKeyDistributionService`:
       - `InboundIngressPipeline.ValidateSenderCertificatePolicyAsync`: when `contact == null`, call `_identityKeyPinStore.VerifyOrPinAsync`? **Careful**: do **not** pin an unauthenticated outer `SenderCertificate` on first sight before inner message authentication; instead, add `Task<IdentityKey?> GetPinnedKeyAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, CancellationToken ct = default)` to `IPeerIdentityKeyPinStore` (implemented on `SqlitePeerIdentityKeyPinStore` and test doubles) so `ValidateSenderCertificatePolicyAsync` and `RecoverResendableSessionAsync` **read-check** `await _identityKeyPinStore.GetPinnedKeyAsync(recipientId, senderId, ct) ?? await _deviceRegistrationStore.GetIdentityKeyAsync(senderId, ct)` without prematurely pinning unverified outer certificates!
       - `PairwiseDeviceEncryptor` (`FetchAndVerifyBundleAsync` & `EncryptZeroRttPreKeyAsync`), `MismatchedDeviceHealer` (`FetchAndVerifyBundleAsync`), and `GroupKeyDistributionService` (bootstrap PreKey fetch): consult `contact?.PrimaryPublicKey ?? await _identityKeyPinStore.GetPinnedKeyAsync(ownerId, targetId, ct) ?? await _deviceStore.GetIdentityKeyAsync(targetId, ct)` before accepting a `PreKeyBundle`, and after Ed25519 SPK/PQSPK signature verification succeeds, call `VerifyOrPinAsync(ownerId, targetId, bundle.IdentityKey, _timeProvider.UtcNow, ct)` (rejecting on `KeyMismatch`).
  4. **Unit Tests** (`Percolator.Application.Tests` / `Percolator.Infrastructure.Tests`):
     - `HandshakeResponderTests`: pending-to-active co-member 0-RTT `PreKey` handshake triggers coalesced relay reconciliation and processes as `isGroupCoMemberOnly: true` with zero `PeerContact` created; unpromoted pending sender stays quarantined; mismatched `IdentityKey` against `IPeerIdentityKeyPinStore` (e.g., pinned from roster credential) fails with `IDENTITY_KEY_MISMATCH`.
- **Verify**:
  - `dotnet test source/Percolator.Application.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~PeerIdentityKeyPinStore" --verbosity minimal`

---

### `INT-FIX-02` ⬜ — Application & Apps.Chat: Canonical `SignalSessionLock` Pairwise Session Locking & `ShareProfileWithPeerAsync` Cleanup
- **Allowed Projects**: `Percolator.Application`, `Percolator.Application.Tests`, `Percolator.Apps.Chat`, `Percolator.Apps.Chat.Tests`.
- **Lock Hierarchy Invariant (Acyclic DAG)**:
  - Outer lock (when sending group MRM): `group.ChannelId` (in `OutboundEgressPipeline.SendGroupBroadcastAsync`).
  - Leaf lock (around `IRatchetSessionRepository` read/step/save/delete): `var pairwiseLockId = ChannelId.DeterministicForDirect(localIdentityId, remoteIdentityId);` (2-argument relay-agnostic account-pair ID).
  - **Rule**: Never acquire `group.ChannelId` or re-acquire `pairwiseLockId` while holding `pairwiseLockId`, and **always release `pairwiseLockId` immediately after `SaveSessionAsync` / `DeleteSessionAsync` before invoking downstream app payload handlers (`HandleInboundAsync`, `DispatchPlaintextAsync`) or network recovery calls**.
- **Changes**:
  1. [InboundIngressPipeline.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Ingress/InboundIngressPipeline.cs):
     - In `ProcessDirectAsync` (line 442): replace `_channelLockService.AcquireLockAsync(direct.ChannelId, ct)` with `_channelLockService.AcquireLockAsync(ChannelId.DeterministicForDirect(direct.RecipientIdentityId, direct.SenderIdentityId), ct)` (wrapping `GetSessionAsync` → ratchet step → `DecryptAesGcm` → `SaveSessionAsync`, released before `TryActivatePendingOutboundChannelAndContactAsync` and `DispatchPlaintextAsync`).
     - In `RecoverResendableSessionAsync` (line 345): acquire `ChannelId.DeterministicForDirect(envelope.RecipientIdentityId, envelope.SenderIdentityId)` around `_sessionRepository.DeleteSessionAsync(...)` and release it before `FetchPreKeyBundleAnonymousAsync` / `InitiateHandshakeAsync`.
  2. [HandshakeInitiator.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Handshake/HandshakeInitiator.cs):
     - Inject `IChannelLockService` and acquire `ChannelId.DeterministicForDirect(initiatorIdentityId, responderIdentityId)` around `_sessionRepo.SaveSessionAsync(session, ct)` + outbox enqueue.
  3. [HandshakeResponder.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Handshake/HandshakeResponder.cs):
     - Inject `IChannelLockService`. In `ProcessActiveInvitationAsync`, acquire `ChannelId.DeterministicForDirect(envelope.RecipientIdentityId, envelope.SenderIdentityId)` around X3DH/PQXDH session creation + optional `StepReceivingChain(0)` decryption + `_sessionRepo.SaveSessionAsync(session, ct)` + `_deviceRegistrationStore.UpsertIdentityKeyAsync(...)`, then **release `pairwiseLockId` before invoking `appFilter`, `_groupKeyDistributionService`, or `appRouter` handlers** (removing the duplicate trailing `SaveSessionAsync` after handler dispatch).
  4. [ProfileSyncWorkflow.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Apps.Chat/Features/Profiles/ProfileSyncWorkflow.cs):
     - In `ShareProfileWithPeerAsync`, pass `_localDeviceContext.LocalDeviceId` instead of `default(DeviceId)` on `ShareProfileCapabilityCommand` and accept an optional `RelayEndpoint? relayEndpoint = null` parameter (resolving `ChannelId.DeterministicForDirect(ownerId, peerId, relayEndpoint)` when provided so multi-relay Option 3A peers target the intended relay channel deterministically).
- **Verify**:
  - `dotnet test source/Percolator.Application.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --verbosity minimal`

---

### `INT-FIX-03` ⬜ — Integration Suite: Re-Enable `IProfileSyncWorkflow.ShareProfileWithPeerAsync`, Add Non-Contact Pin/Zero-Leak Assertions & Verify `4/4` Journeys
- **Allowed Projects**: `Percolator.ApplicationIntegrationTests` (and targeted production fixes only if Phases 6–8 of Journey 1 expose an additional defect).
- **Changes**:
  1. In [DirectChatScenarioDriver.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.ApplicationIntegrationTests/Harness/Builders/DirectChatScenarioDriver.cs) (`ShareProfileOrCapabilityAsync`): restore calling `IProfileSyncWorkflow.ShareProfileWithPeerAsync(sender.IdentityId, recipient.IdentityId, sender.PublishedProfileRevision, Relay.Endpoint)` when `sender.PublishedProfileRevision > 0`.
  2. In [FullSystemGroupAndSwarmLifecycleIntegrationTests.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.ApplicationIntegrationTests/Scenarios/FullSystemGroupAndSwarmLifecycleIntegrationTests.cs) (Phase 5):
     - Assert `IPeerContactRepository.GetByPeerIdAsync(peer2.IdentityId, peer3.IdentityId)` is `null` (proving `INT-FIX-01` created zero spurious `PendingApproval` contact requests between non-contact group co-members).
     - Assert `IPeerIdentityKeyPinStore.VerifyOrPinAsync(peer2.IdentityId, peer3.IdentityId, differentRandomIdentityKey, DateTimeOffset.UtcNow)` returns `IdentityPinOutcome.KeyMismatch` (proving `Peer2` cryptographically pinned non-contact `Peer3`'s `IdentityKey` across group roster sync and pairwise transport).
  3. Execute all 4 E2E journeys and verify **4/4 pass**:
     - `FullSystemGroupAndSwarmLifecycleIntegrationTests`
     - `MultiDeviceAndAccountLifecycleIntegrationTests`
     - `StrictNatTransferPipeAndVaultLockIntegrationTests`
     - `MultiRelayIsolationAndOfflineRecoveryIntegrationTests`
- **Verify**: `dotnet test source/Percolator.ApplicationIntegrationTests/Percolator.ApplicationIntegrationTests.csproj --no-restore --verbosity minimal` passes **4/4** (`Failed: 0, Passed: 4, Skipped: 0`).

---

### `INT-REF-03` ⬜ — Full-Solution Verification & QMS Hygiene Gate
- Run `dotnet test source/Percolator.sln --no-restore --verbosity minimal` (`0` build errors, `0` failed tests, `0` skipped tests; `Percolator.ApplicationIntegrationTests` executes **4/4 E2E tests**).
- Run `source/.gemini/skills/qms-implementation-review-cycle/scripts/validate-qms-compliance.ps1`.
