# Percolator Integration Test Suite Refactor Plan (`plan-refactor.md`)

**Status**: `INT-REF-01` ✅ Complete; `INT-REF-02` ✅ Harness Builders & 4 Replacement Journeys Authored; `INT-FIX-01` ✅ Complete; `INT-FIX-02` ✅ Complete; `INT-FIX-03` ✅ Complete (4/4 Journeys Passing); `INT-FIX-04` ✅ Complete; `INT-FIX-05` ✅ Complete; `INT-REF-04` ✅ Complete.

---

## 1. Goals, Signal-Protocol Parity & Anti-Brittleness Design

`Percolator.ApplicationIntegrationTests` previously contained **12 scenario files (39 `[Test]` methods / 43 executed test cases, ~1m40s runtime)** that spun up full Kestrel TLS/gRPC relays, SQLite vaults, and `OutboxDispatchHost` workers to assert single negative guards while scattering `Services.CreateScope()` and raw command DTOs across test bodies.

This plan executes a **clean-slate replacement** of `Percolator.ApplicationIntegrationTests/Scenarios/` governed by four principles:

1. **Never Do Worse Than Signal's Protocol (Prove Any Stricter Defense)**:
   - Every group catch-up, identity-key pin, and Double Ratchet session lock must match `Signal-Server` + `libsignal` (`GroupsV2StateProcessor`, `SignalIdentityKeyStore`, `SignalSessionLock`). Where Percolator adds a stricter defense for untrusted relays (such as pre-decrypt OPK protection via `SYS-CONTACT-CONSENT-GATE` and anchoring non-contact co-member `IdentityKey`s to `GroupMasterKey`-authenticated `GroupMemberProfileCredential`s), it must compose cleanly without breaking legitimate Group V2 flows.
2. **Complete Deletion of All 12 Existing Scenario Files (43 Test Cases)** & **Migration of Single-Component Negative Guards to Fast Unit/Endpoint Suites** (`INT-REF-01` ✅, per [`unit-testing.md`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Domain.Tests/unit-testing.md)).
3. **Encapsulate All DI, Command Construction & Async Convergence Behind Fluent Scenario Builders/Drivers** (`Harness/Builders/`).
4. **Replace With 4 Cohesive, High-Signal E2E Journeys (~90% Test-Count Reduction)**:
   - **Journey 1 (`FullSystemGroupAndSwarmLifecycleIntegrationTests`)** ✅ **PASSING** (`INT-FIX-04` + `INT-FIX-03` cooldown-quarantine fix): Flagship 5-peer full-system lifecycle.
   - **Journey 2 (`MultiDeviceAndAccountLifecycleIntegrationTests`)** ✅ **PASSING**: Secondary device (`DeviceId(2)`) provisioning, atomic `MismatchedDevices` 0-RTT `PreKey` self-healing across 1:1 and Group V2 MRM with zero counter gaps, device unlinking, and `DeleteAccount` (`uuids404`).
   - **Journey 3 (`StrictNatTransferPipeAndVaultLockIntegrationTests`)** ✅ **PASSING**: Blocked direct ICE forcing automatic zero-disk Relay `TransferPipe` TLS 1.3 mTLS streaming, followed by file-backed SQLite Vault Lock (`< 1s` teardown) and post-unlock transfer resume.
   - **Journey 4 (`MultiRelayIsolationAndOfflineRecoveryIntegrationTests`)** ✅ **PASSING** (`INT-FIX-05`): Two distinct Sovereign Relays verifying Option 3A channel isolation (`DeterministicForDirect`), offline mailbox buffering, and outbox retry across a temporary relay outage.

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

Running the 4 E2E journeys validated **Journeys 2 & 3 (Passing ✅)** and **Phases 1–5 of Journey 1 (Passing ✅ after `INT-FIX-01` & `INT-FIX-02`)**, while exposing **five real production protocol/concurrency/isolation gaps** relative to `Signal-Server` + `libsignal` (three resolved in `INT-FIX-01..02`, two remaining in `INT-FIX-04..05`):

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

### Gap D — `HandshakeResponder` Leaves `PeerContact.State == PendingOutbound` on Inbound 0-RTT `PreKey` Handshake Reply (Blocks Journey 1 Phase 6 `InviteGroupMemberAsync`)
- **Signal Reference (`PreKeySignalMessage` Mutual Session Establishment)**:
  - In Signal, when Alice initiates contact with Bob (`PendingOutbound`) and Bob's first outbound message arrives as a `PreKeySignalMessage` (e.g., crossed handshakes or 0-RTT `PreKey` establishment when Bob's sender device registers/heals the device set), cryptographically authenticating Bob's X3DH/PQXDH `PreKeySignalMessage` against Alice's pinned `PrimaryPublicKey` proves mutual participation identically to a `SignalMessage` (`Whisper`).
- **Percolator Bug**:
  - When `Peer1` (`inviter`) approves `Peer2` (`invitee`) via `InboundConnectionWorkflow.AcceptRequestAsync` → `HandshakeResponder.CompletePendingHandshakeAsync`, `HandshakeResponder` saves the responder `DirectRatchetSession` **without** knowing `Peer2`'s relay `RegistrationId`. When `Peer1` sends its first reply (`ShareProfileWithPeerAsync`), the relay returns `MismatchedDevices(StaleDevices: [Primary])` because `Peer1` defaulted `RegistrationId` to `1u`; `MismatchedDeviceHealer` resets the stale session and `PairwiseDeviceEncryptor.EncryptZeroRttPreKeyAsync` delivers `Peer1`'s reply as a **0-RTT `PreKey` (`InboundHandshakeEnvelope`)** instead of an `InboundDirectEnvelope`.
  - On `Peer2`, [HandshakeResponder.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Handshake/HandshakeResponder.cs#L118-L433) sees `contact.State == ContactState.PendingOutbound`, bypasses quarantine, and calls `ProcessActiveInvitationAsync(envelope, isGroupCoMemberOnly: false)`:
    1. **Security omission**: In `ReceiveInvitationAsync` (lines 160–171), there is no `contact.PrimaryPublicKey` equality check at all — only `_identityKeyPinStore.VerifyOrPinAsync(...)`. If a contact's `PrimaryPublicKey` is pinned on `PeerContact` (e.g. from an invite URL before `IPeerIdentityKeyPinStore` has a row), a mismatched `SenderIdentityKey` on a `PendingOutbound` (or `Active`) handshake would not be rejected against `contact.PrimaryPublicKey`.
    2. **Lifecycle omission**: `ProcessActiveInvitationAsync` activates `DirectChannel` (`DirectChannelStatus.Active` at lines 398–403), **but never calls `contact.MarkOutboundAccepted(_timeProvider)` + `_contactRepo.SaveAsync(contact, ct)`** (which only existed in `InboundIngressPipeline.TryActivatePendingOutboundChannelAndContactAsync` for `InboundDirectEnvelope`).
  - Consequently, `Peer2`'s `DirectChannel` becomes `Active` while `Peer2`'s `PeerContact` for `Peer1` remains stuck in `ContactState.PendingOutbound` until a subsequent `Whisper` message happens to arrive — causing `GroupLifecycleService.ValidateInviteeConsentAsync` (`InviteGroupMemberAsync`) to fail with `CONTACT_NOT_ACTIVE`.

### Gap E — Multi-Relay Cross-Contamination in `IPeerDeviceRegistrationStore` & `IRatchetSessionRepository` Violates Option 3A Relay Isolation (Blocks Journey 4)
- **Signal Reference (`SignalServiceAccountDataStore` Single-Server Scope vs. Percolator Option 3A Multi-Relay Scope)**:
  - Signal has a single centralized service, so `(Account, PeerAci, DeviceId) → RegistrationId` and `(Account, PeerAci, DeviceId) → SessionRecord` live in one server namespace.
  - In Percolator's multi-relay architecture (Option 3A), each `RelayRegistration.LinkIdentity` ([RelayRegistration.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Domain/Delivery/Model/RelayRegistration.cs#L113-L119)) deliberately generates an **independent random 14-bit `RegistrationId` and `DrainToken` per relay** (`RegId_A` on `RelayA` != `RegId_B` on `RelayB`) so colluding relays cannot correlate mailboxes by `RegistrationId`, and `DirectChannel` IDs are relay-scoped (`ChannelId.DeterministicForDirect(localId, remoteId, relayEndpoint)`).
- **Percolator Bug**:
  - Despite per-relay `RegistrationId`s and per-relay `DirectChannel`s, **both** `IPeerDeviceRegistrationStore` (`PK = (PeerIdentityId, DeviceId)`) and `IRatchetSessionRepository` (`UNIQUE(OwnerIdentityId, OwnerDeviceId, RemotePeerId, RemoteDeviceId)`) were left **relay-agnostic**!
  - Exact failure chain proven in Journey 4 (`MultiRelayIsolationAndOfflineRecoveryIntegrationTests`):
    1. `Alice` and `Bob` connect on `RelayA` (`Bob` has `RegId_A` on `RelayA`) → `Alice`'s `_deviceStore` stores `RegId_A` and `Session_A`.
    2. `Alice` and `Bob` connect on `RelayB` (`Bob` has `RegId_B != RegId_A` on `RelayB`) → `Alice` overwrites `_deviceStore[Bob, 1] = RegId_B` and **evicts `Session_A` in `SqliteRatchetSessionRepository` to store `Session_B`**!
    3. Every time `Alice` switches between `RelayA` and `RelayB`, `EnqueueMailbox` rejects with `MismatchedDevices(StaleDevices: [1])` because `RegId_B != RegId_A`! `MismatchedDeviceHealer` **deletes the shared session** (`DeleteSessionAsync`) and initiates a brand-new 0-RTT `PreKey` handshake!
    4. When `Bob` is offline (`bob.StopDrainAsync()`) and `Alice` sends `"Buffered offline 1"` + `"Buffered offline 2"` on `RelayA` followed by `"Queued during RelayB outage"` on `RelayB`:
       - Sending `"Buffered offline 1"` on `RelayA` hits `StaleDevices` (`RegId_B != RegId_A`), deletes `Session_B`, creates `Session_A2` (0-RTT `PreKey` #1), and `"Buffered offline 2"` steps `Session_A2` (`Whisper` counter 1).
       - Then `Alice` queues `"Queued during RelayB outage"` on `RelayB`: `PairwiseDeviceEncryptor` runs *before* network I/O (`RelayB` is stopped!) and encrypts `"Queued during RelayB outage"` under **`Session_A2` (`Whisper` counter 2)**!
       - When `Bob` comes back online, `Bob` processes `RelayA`'s `"Buffered offline 1"` (installs `Session_A2`) and `RelayB`'s handshake from step 2 (overwriting `Bob`'s single session slot with `Session_B`!), causing `"Buffered offline 2"` and `"Queued during RelayB outage"` to fail AES-GCM authentication (`DECRYPTION_FAILED`), which triggers `DecryptionErrorReceipt`s that destroy both sessions!
  - **Architectural Fix**: Scope both `IPeerDeviceRegistrationStore` and `IRatchetSessionRepository` (and their pairwise lock key) by normalized `RelayEndpoint` (`PeerMailboxRoutingEntity` already uses `string RelayEndpoint` in its composite primary key!) so `RelayA` and `RelayB` maintain strictly isolated `(RegistrationId, DirectRatchetSession)` state with zero cross-relay `StaleDevices` churn or session eviction.

---

## 5. Remediation & Verification Execution Tickets

### `INT-REF-01` ✅ — Pre-Deletion Fast Unit/Endpoint Guard Audit (DONE)
- Added 5 single-endpoint policy & token-replay unit tests in [AuthenticatedRelayEndpointTests.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure.Tests/Transport/Endpoints/AuthenticatedRelayEndpointTests.cs) and [UnauthenticatedDeliveryEndpointTests.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure.Tests/Transport/Endpoints/UnauthenticatedDeliveryEndpointTests.cs) (`Passed 9/9`).

---

### `INT-FIX-01` ✅ — Application: Coalesced Group Catch-Up in `HandshakeResponder` & Unified `IPeerIdentityKeyPinStore` Anchoring (`GroupsV2StateProcessor` + `SignalIdentityKeyStore` Parity) (DONE)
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

### `INT-FIX-02` ✅ — Application & Apps.Chat: Canonical `SignalSessionLock` Pairwise Session Locking & `ShareProfileWithPeerAsync` Cleanup (DONE)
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

### `INT-FIX-04` ✅ — Application: Verify Pinned Key & Activate `PendingOutbound` `PeerContact` on Authenticated Inbound `PreKey` Handshake (`HandshakeResponder`)
- **Dependencies**: `INT-FIX-01`, `INT-FIX-02`.
- **Allowed Projects**: `Percolator.Application`, `Percolator.Application.Tests`.
- **Changes**:
  1. **Enforce Pinned `PrimaryPublicKey` Verification in `HandshakeResponder.ReceiveInvitationAsync`** ([HandshakeResponder.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Handshake/HandshakeResponder.cs#L159-L173)):
     - Immediately before the existing `_identityKeyPinStore.VerifyOrPinAsync(...)` call (which runs for all non-quarantined contacts — `Active` and `PendingOutbound`), add:
       - `if (contact.PrimaryPublicKey != null && !envelope.SenderIdentityKey.Equals(contact.PrimaryPublicKey))` → fail closed with `DomainError("IDENTITY_KEY_MISMATCH", "Handshake sender identity key does not match the pinned contact identity key.")` **before** consuming any OPK/PQOPK or mutating session state.
     - Keep the existing `_identityKeyPinStore.VerifyOrPinAsync(...)` check immediately after it.
     - *(Out of scope: `ContactState.Rejected` fallthrough behavior is left as-is for `INT-FIX-04`.)*
  2. **Promote `ContactState.PendingOutbound` → `ContactState.Active` After X3DH/PQXDH + Optional AEAD Authentication in `HandshakeResponder.ProcessActiveInvitationAsync`** ([HandshakeResponder.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Handshake/HandshakeResponder.cs#L380-L434)):
     - Move `DirectChannel` creation/activation and add `PeerContact` activation so both execute **after** the `pairwiseLockId` lock/decrypt block succeeds (after X3DH/PQXDH and optional `EncryptedPayload` AEAD decryption, before app handler dispatch — preventing an envelope with a valid X3DH header but corrupted initial AEAD ciphertext from prematurely activating a channel or contact).
     - Gate the block on `!isGroupCoMemberOnly && !envelope.GroupChannelId.HasValue`:
       - Keep `DirectChannel` creation/activation gated on `envelope.RelayEndpoint != null`.
       - Activate `PeerContact` even when `envelope.RelayEndpoint == null` and even when `envelope.EncryptedPayload` is empty (X3DH alone authenticates): load `var contact = await _contactRepo.GetByPeerIdAsync(envelope.RecipientIdentityId, envelope.SenderIdentityId, ct)`; if `contact is { State: ContactState.PendingOutbound }`, call `var markResult = contact.MarkOutboundAccepted(_timeProvider);`. If `markResult.IsSuccess`, call `await _contactRepo.SaveAsync(contact, ct)` and publish mapped `contact.DomainEvents` via `_eventPublisher` with `finally { contact.ClearDomainEvents(); }` (treating `MarkOutboundAccepted` failure as non-fatal — skip save/publish and still return success, matching [InboundIngressPipeline.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Ingress/InboundIngressPipeline.cs#L579-L598)).
  3. **Unit Tests** ([HandshakeServiceTests.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application.Tests/Handshake/HandshakeServiceTests.cs)):
     - Verify an inbound `InboundHandshakeEnvelope` from a `ContactState.PendingOutbound` peer with matching `PrimaryPublicKey` transitions **both** `DirectChannel.Status` to `Active` and `PeerContact.State` to `Active`.
     - Verify an inbound `InboundHandshakeEnvelope` from a `ContactState.PendingOutbound` peer with a mismatched `SenderIdentityKey` is rejected with `IDENTITY_KEY_MISMATCH` without consuming OPKs or activating the contact.
- **Verify**:
  - `dotnet test source/Percolator.Application.Tests --no-restore --filter "FullyQualifiedName~Handshake" --verbosity minimal`

---

### `INT-FIX-05` ✅ — Application & Infrastructure: Per-Relay Isolation for `IPeerDeviceRegistrationStore` & `IRatchetSessionRepository` (Option 3A Multi-Relay Parity)
- **Dependencies**: `INT-FIX-02`, `INT-FIX-04`.
- **Allowed Projects**: `Percolator.Application`, `Percolator.Infrastructure`, `Percolator.Application.Tests`, `Percolator.Apps.Chat.Tests`, `Percolator.Infrastructure.Tests`.
- **Design Rationale**:
  - Because `RelayRegistration.LinkIdentity` assigns each `(ownerId, deviceId)` a distinct random `RegistrationId` per relay (`RegId_A != RegId_B`), storing peer device `RegistrationId`s and `DirectRatchetSession`s without `RelayEndpoint` causes cross-relay `MismatchedDevices(StaleDevices)` false positives and mutual session deletion whenever two peers communicate across two relays (`RelayA` + `RelayB`).
  - Scoping device registrations, ratchet sessions, and the pairwise session lock by `RelayEndpoint` gives true Option 3A multi-relay isolation while keeping single-relay 1:1 + Group V2 co-member session sharing on that same relay completely intact (because a group hosted on `Relay1` and a 1:1 channel on `Relay1` share `Relay1`'s `RelayEndpoint`!).
- **Changes**:
  1. **Scope `IPeerDeviceRegistrationStore` Device-Map Methods by `RelayEndpoint`** ([IPeerDeviceRegistrationStore.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Ports/IPeerDeviceRegistrationStore.cs)):
     - Update `UpsertAsync`, `GetDeviceMapAsync`, and `RemoveAsync` signatures to take `RelayEndpoint relayEndpoint`:
       - `Task UpsertAsync(PublicIdentityId peerId, RelayEndpoint relayEndpoint, DeviceId deviceId, RegistrationId registrationId, CancellationToken ct = default);`
       - `Task<IReadOnlyDictionary<DeviceId, RegistrationId>> GetDeviceMapAsync(PublicIdentityId peerId, RelayEndpoint relayEndpoint, CancellationToken ct = default);`
       - `Task RemoveAsync(PublicIdentityId peerId, RelayEndpoint relayEndpoint, DeviceId deviceId, CancellationToken ct = default);`
       - *(Keep `UpsertIdentityKeyAsync` / `GetIdentityKeyAsync` account-scoped by `peerId`, as `IdentityKey` is a persona's long-term Ed25519 key across relays; owner-scoped TOFU pinning is already handled by `IPeerIdentityKeyPinStore`.)*
     - Update `PeerDeviceRegistrationEntity` ([RelayEntities.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure/Persistence/Entities/RelayEntities.cs)), `PercolatorDbContext` (`HasKey(e => new { e.PeerIdentityId, e.RelayEndpoint, e.DeviceId })`, `Property(e => e.RelayEndpoint).HasMaxLength(256).IsRequired()`), `SqlitePeerDeviceRegistrationStore`, and both `InMemoryPeerDeviceRegistrationStore` test doubles (`Percolator.Application.Tests` & `Percolator.Apps.Chat.Tests`).
     - *(Resolved Q2/Q4: there is NO expectation that pre-existing databases are migrated — DB files will be deleted. Do NOT touch `SqliteDatabaseMigrator`; fresh DBs get the correct schema from `GenerateCreateScript` alone.)*
  2. **Scope `IRatchetSessionRepository` & `VaultRatchetSessionEntity` by `RelayEndpoint`** ([IRatchetSessionRepository.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Ports/IRatchetSessionRepository.cs), [SqliteRatchetSessionRepository.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure/Persistence/Repositories/SqliteRatchetSessionRepository.cs)):
     - Update `IRatchetSessionRepository` signatures (using `RelayEndpoint` — never changing `Percolator.Domain`'s `DirectRatchetSession` aggregate):
       - `Task<DirectRatchetSession?> GetSessionAsync(PublicIdentityId ownerId, DeviceId senderDeviceId, PublicIdentityId remotePeerId, DeviceId remoteDeviceId, RelayEndpoint relayEndpoint, CancellationToken ct = default);`
       - `Task SaveSessionAsync(DirectRatchetSession session, RelayEndpoint relayEndpoint, CancellationToken ct = default);`
       - `Task DeleteSessionAsync(PublicIdentityId ownerId, DeviceId senderDeviceId, PublicIdentityId remotePeerId, DeviceId remoteDeviceId, RelayEndpoint relayEndpoint, CancellationToken ct = default);`
     - Add `public string RelayEndpoint { get; set; } = string.Empty;` to `VaultRatchetSessionEntity` ([VaultRatchetSessionEntities.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure/Persistence/Entities/VaultRatchetSessionEntities.cs)); update unique index `ix_vault_ratchet_route` in `PercolatorDbContext` to `(OwnerIdentityId, OwnerDeviceId, RemotePeerId, RemoteDeviceId, RelayEndpoint)`. Normalize `relayEndpoint.Value` consistently in `SqliteRatchetSessionRepository` and update `InMemoryRatchetSessionRepository` (`Percolator.Application.Tests`) + `GroupLifecycleTestDoubles.cs` (`Percolator.Apps.Chat.Tests`).
     - *(Resolved Q2/Q4: no legacy-schema migration steps — DB files are deleted on upgrade.)*
  3. **Thread Trusted `RelayEndpoint` Through All Ingress, Egress & Handshake Call Sites**:
     - Add `public RelayEndpoint? RelayEndpoint { get; init; }` on base `InboundEnvelope` ([InboundEnvelope.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Ingress/InboundEnvelope.cs), removing the duplicate derived property on `InboundHandshakeEnvelope`) and set `RelayEndpoint = target.Endpoint` for **all** unwrapped envelopes in `MailboxDrainService.ProcessPersistedAsync` ([MailboxDrainService.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Delivery/MailboxDrainService.cs#L149-L159)) (with fallback `ResolveChannelRelayEndpointAsync(envelope, ct)` in `InboundIngressPipeline` / `HandshakeResponder` for unit tests that construct envelopes directly without `MailboxDrainService`, using a canonical unit-test fallback `RelayEndpoint.Parse("percolator://127.0.0.1:5000")` only when `envelope.RelayEndpoint == null` and channel lookup has no endpoint). *(Resolved Q1: the scheme MUST be `percolator://` — `RelayEndpoint.Create` rejects all other schemes with `INVALID_RELAY_SCHEME`.)*
     - Use the per-relay session lock key `ChannelId.DeterministicForDirect(localId, remoteId, relayEndpoint)` (falling back to 2-arg only if `relayEndpoint == null` in isolated unit tests) across `PairwiseDeviceEncryptor`, `InboundIngressPipeline` (`ProcessDirectAsync` & `RecoverResendableSessionAsync`), `HandshakeInitiator`, and `HandshakeResponder`, and pass `relayEndpoint` to every `_sessionRepo.*` and `_deviceStore.*` call in:
       - `PairwiseDeviceEncryptor` (`job.Route.RelayEndpoint`)
       - `MismatchedDeviceHealer` (`endpoint`)
       - `OutboxWorker` (`job.Route.RelayEndpoint`)
       - `HandshakeInitiator` (`relayEndpoint`)
       - `HandshakeResponder` (`envelope.RelayEndpoint`)
       - `InboundIngressPipeline` (`direct.RelayEndpoint ?? await ResolveChannelRelayEndpointAsync(...)`)
       - `GroupKeyDistributionService` & `PairwiseSessionEstablishment` (`group.RelayEndpoint` / `relayEndpoint`)
       - `TransportDispatcher` (`route.RelayEndpoint` / `relayEndpoint`)
  4. **Full-Fidelity Protobuf Persistence for Quarantined Pending Handshakes** ([SqlitePendingHandshakeRepository.cs](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure/Persistence/Repositories/SqlitePendingHandshakeRepository.cs)):
     - *(Resolved Q3: YES — a quarantined handshake resumed by `CompletePendingHandshakeAsync` must retain its relay provenance; otherwise the responder session is keyed to the canonical fallback endpoint while the initiator's session is keyed to the real relay, breaking per-relay isolation in the primary stranger-contact flow.)*
     - Replace the hand-rolled `BinaryWriter`/`BinaryReader` `SerializeEnvelope`/`DeserializeEnvelope` pair with a dedicated protobuf storage serializer. The legacy blob **silently drops** `RelayEndpoint`, `GroupChannelId`, `RecipientDeviceId`, `SenderCertificateIdentityKey`, `ContentHint`, and `MessageType` — all six are irrecoverable once the sealed-sender plaintext and transport provenance are gone (sealed-sender-native fields are produced once by libsignal at unwrap time; P2P provenance fields are produced once by transport receipt). Add `Protos/pending_handshake.proto` (zero-config — the csproj glob-includes `Protos\*.proto`):
       ```proto
       syntax = "proto3";
       package percolator.infrastructure;
       option csharp_namespace = "Percolator.Infrastructure.Protos";

       // Storage-only message — NOT a wire format; evolves independently (see INT-REF-04).
       // Recipient/sender identity ids are entity key columns on VaultPendingHandshakeEntity
       // and are therefore deliberately absent from this blob.
       message PendingHandshakeEnvelopeProto {
         uint32 sender_device_id = 1;
         bytes sender_identity_key = 2;                 // 32-byte Ed25519 identity key
         bytes sender_ephemeral_key = 3;                // 32-byte X25519 ephemeral public key
         uint32 signed_pre_key_id = 4;
         optional uint32 one_time_pre_key_id = 5;
         uint32 pq_pre_key_id = 6;
         bytes pq_kem_ciphertext = 7;                   // 1569-byte ML-KEM-1024 ciphertext
         bytes encrypted_payload = 8;
         int64 received_at_unix_ms = 9;
         // --- provenance + sealed-sender fields the legacy blob dropped ---
         optional string relay_endpoint = 10;           // P2P provenance: trusted drain-target endpoint
         optional bytes group_channel_id = 11;          // P2P artifact: 16-byte group channel UUID
         optional uint32 recipient_device_id = 12;      // P2P provenance: device-bound mailbox stream
         optional bytes sender_certificate_identity_key = 13; // Signal USMC: certificate identity key
         uint32 content_hint = 14;                      // Signal USMC content hint (byte value)
         uint32 message_type = 15;                      // Signal USMC ciphertext type (byte value)
       }
       ```
     - Add a small mapper class `PendingHandshakeEnvelopeSerializer` (Infrastructure, colocated with the repository or under `Serialization/`) converting `InboundHandshakeEnvelope` ↔ `PendingHandshakeEnvelopeProto`, using the proto3 `optional` `HasXxx` properties for nullable round-trips. Follow the `DatabaseHeader.proto` + `ProtobufHeaderStorage` storage precedent — do NOT extend `ProtobufPayloadSerializer` (it is scoped to wire/app-payload DTOs and drags in `Apps.Chat`/`FileTransfer` dependencies).
     - `SqlitePendingHandshakeRepository` calls the mapper in place of `SerializeEnvelope`/`DeserializeEnvelope`; recipient/sender identity ids continue to come from the entity key columns, not the blob.
     - No backward compatibility needed for the blob format (DB files are deleted on upgrade).
  5. **Unit & Persistence Tests**:
     - `SqliteRatchetSessionRepositoryTests`: verify saving sessions for the same `(ownerId, ownerDevice, remoteId, remoteDevice)` across two distinct `RelayEndpoint`s (`relayA` and `relayB`) preserves **both** sessions independently without evicting the other, while saving a new session on `relayA` supersedes only `relayA`'s prior session.
     - `SqlitePendingHandshakeRepositoryTests` (new or existing): verify the protobuf round-trip preserves all cryptographic fields byte-for-byte plus the six previously-dropped fields — `RelayEndpoint`, `GroupChannelId`, `RecipientDeviceId`, `SenderCertificateIdentityKey`, `ContentHint`, `MessageType` — including the null/empty cases for each optional field.
     - *(Dropped: `SqliteDatabaseMigratorSchemaEvolutionTests` — no migration expectation.)*
- **Verify**:
  - `dotnet test source/Percolator.Application.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~SqliteRatchetSessionRepositoryTests|FullyQualifiedName~SqlitePendingHandshakeRepositoryTests" --verbosity minimal`

---

### `INT-FIX-03` ✅ — Integration Suite: Re-Enable `IProfileSyncWorkflow.ShareProfileWithPeerAsync`, Add Non-Contact Pin/Zero-Leak Assertions & Verify `4/4` Journeys
- **Dependencies**: `INT-FIX-01`, `INT-FIX-02`, `INT-FIX-04`, `INT-FIX-05`.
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
- **Production fixes applied under this ticket** (all 8 integration tests passing, incl. 4/4 journeys):
  1. **`HandshakeResponder` pending-member handshake quarantine race** (`ConfirmPendingSenderMembershipAsync`): a pending member's `PreKey` handshake arriving inside `GroupReconcileGate`'s 5s `RECONCILE_COOLDOWN_ACTIVE` window was quarantined as a stranger and permanently lost (pending handshakes only resume via the user-approval flow), deadlocking roster convergence. The pending-check now retries the reconcile through the cooldown and briefly re-checks while the sender remains pending (covers promotion commits racing an in-flight fetch), bounded at 15 × 400ms; the gate's ≤1-reconcile-per-5s rate limit is unchanged.
  2. **`GroupKeyDistributionService.EnsureSenderKeyDistributedAsync` per-device abort**: a session-ensure failure for one member device (e.g., concurrently unlinked device or deleted account — relay `NotFound`/`PREKEY_BUNDLE_NOT_FOUND`) aborted the entire sender-key distribution and the triggering send. Per-member-device bootstrap and `SendPairwisePayloadAsync` staging are now best-effort with `LogWarning`, and `NotFound`/`PREKEY_BUNDLE_NOT_FOUND` removes the stale device-map registration so later resolutions skip the dead device.

---

### `INT-REF-03` ⬜ — Full-Solution Verification & QMS Hygiene Gate
- Run `dotnet test source/Percolator.sln --no-restore --verbosity minimal` (`0` build errors, `0` failed tests, `0` skipped tests; `Percolator.ApplicationIntegrationTests` executes **4/4 E2E tests**).
- Run `source/.gemini/skills/qms-implementation-review-cycle/scripts/validate-qms-compliance.ps1`.

---

### `INT-REF-04` ✅ — Infrastructure: Audit & Consolidate Ad-Hoc Byte-Blob Serialization onto Protobuf Storage Messages
- **Dependencies**: `INT-FIX-05` (establishes the `pending_handshake.proto` storage-proto precedent this ticket generalizes).
- **Allowed Projects**: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`.
- **Design Rationale**:
  - Persistence-layer blob columns currently use three inconsistent encodings. Hand-rolled `BinaryWriter`/`BinaryReader` blobs are schema-fragile: fixed field order, no optionality, and any added/removed field silently corrupts or orphans existing rows (exactly the defect class that made the pre-`INT-FIX-05` pending-handshake blob silently drop `RelayEndpoint`/`GroupChannelId`/`RecipientDeviceId`/sealed-sender fields). Proto3 field-numbered encoding makes schema evolution additive and backward/forward tolerant.
  - Established precedent: `DatabaseHeader.proto` + `ProtobufHeaderStorage` for file storage; `SqlPeerIntroductionConsentRepository` persisting protobuf bytes in a blob column for DB storage. The csproj glob-includes `Protos\*.proto`, so new storage protos are zero-config.
- **Serialization inventory to revisit** (as of `INT-FIX-05`):
  1. `SqliteRatchetSessionRepository` — skipped-message-keys blob (`RatchetStateBlob`), hand-rolled `BinaryWriter` (count + repeated `(uint counter, int len, bytes key)`).
  2. `SqliteOutboxRepository` — cached-device-payloads blob (`CachedDeviceEnvelopesBlob`), hand-rolled binary layout.
  3. `SqlitePeerProfileRepository` — `MetadataJson` / `AvatarReferenceJson` (`System.Text.Json`): schemaless and lenient but fat, lossy-on-error (swallows parse failures into empty metadata), and inconsistent with the rest of the storage layer. Candidate for conversion OR deliberate retention — decide explicitly rather than by default.
  4. Any new blob column introduced after this audit must use a dedicated storage `.proto`; add this rule to the infrastructure spec/`repository.spec.md` governance docs.
- **Design guidance for storage protos**:
  - Model each blob with a dedicated `.proto` message per concern (do not reuse wire protos — wire format and storage format have independent evolution constraints, and `ProtobufPayloadSerializer`'s app-payload type-switch must not absorb storage types).
  - Prefer small mapper classes (e.g. `XxxStorageSerializer`) colocated with the repository, mirroring `PendingHandshakeEnvelopeSerializer`.
  - Keep crypto-material blobs (`byte[]` key/ciphertext columns that are already flat arrays) as plain columns — protobuf only pays off for *structured* blobs.
  - Envelope-field taxonomy to respect when modelling storage protos: sealed-sender-native fields (`MessageType`, `ContentHint`, `SenderCertificateIdentityKey`) originate inside libsignal's `UnidentifiedSenderMessageContent` and MUST be persisted verbatim when storing an unwrapped envelope (they cannot be re-derived); P2P transport-provenance fields (`RelayEndpoint`, `RecipientDeviceId`) are node-local metadata that likewise cannot be re-derived after quarantine/spooling; `GroupChannelId` is a Percolator group-handshake artifact with no Signal analog.
- **Changes**:
  1. Convert `RatchetStateBlob` skipped-keys serialization to a `skipped_keys.proto` storage message (`repeated SkippedKey { uint32 counter = 1; bytes key = 2; }`).
  2. Convert `CachedDeviceEnvelopesBlob` to an `outbox_cache.proto` storage message (`repeated CachedDevicePayload { uint32 device_id = 1; uint32 registration_id = 2; bytes wire_bytes = 3; }`).
  3. Decide explicitly on `SqlitePeerProfileRepository` JSON blobs: convert to protobuf for consistency, or document JSON as a deliberate exception (human-debuggable profile metadata) in `spec/repository.spec.md`.
  4. Add round-trip persistence tests per converted blob, mirroring the `SqlitePendingHandshakeRepositoryTests` round-trip test from `INT-FIX-05`.
- **Verify**:
  - `dotnet test source/Percolator.Infrastructure.Tests --no-restore --verbosity minimal`

---

### `INT-REF-04A` ⬜ — Domain, Application & Infrastructure: Epoch-Keyed Ratchet Skipped-Key Persistence (`libsignal` Parity) & Consent Storage-Proto Decoupling
- **Dependencies**: `INT-REF-04`.
- **Allowed Projects**: `Percolator.Domain`, `Percolator.Application`, `Percolator.Infrastructure`, `Percolator.Domain.Tests`, `Percolator.Domain.IntegrationTests`, `Percolator.Application.Tests`, `Percolator.Infrastructure.Tests`.
- **Signal Reference (`libsignal` `Storage.proto` + Double Ratchet Spec §3.2/§3.3) & Root-Cause Diagnosis**:
  - **`libsignal` (`SessionStructure.receiver_chains`)**: Signal never indexes skipped message keys by `counter` alone. `SessionStructure` stores `repeated Chain receiver_chains` (capped at `MAX_RECEIVER_CHAINS = 5` FIFO epochs), where each `Chain` is keyed by `bytes sender_ratchet_key` (the 32-byte remote X25519 DH ratchet public key) and scopes `repeated MessageKey` (`index -> key`, up to `2000`) strictly inside that epoch. Retaining the 5 most recent `sender_ratchet_key`s also lets `libsignal` recognize duplicate/replayed packets from already-retired epochs as `DuplicateMessageException` (silently dropped) instead of treating an old ratchet key as a brand-new DH turn. Equivalently, Double Ratchet Spec §3.2/§3.3 (which `DirectRatchetSession.StepDhRatchet` follows via eager `PN` staging and immediate `ChainKey` zeroization) keys `MKSKIPPED` by the 2-tuple `(dh_public_key, message_number)` with bounded FIFO eviction.
  - **Defect 1 — Cross-epoch skipped-key overwrite & wrong-epoch rebinding on every message (`DirectRatchetSession` + `skipped_keys.proto`)**:
    - `DirectRatchetSession` carried a leftover counter-only `_skippedMessageKeys` (`Dictionary<uint, MessageKey>`) alongside `_epochSkippedMessageKeys` (`Dictionary<SkippedMessageKeyId, MessageKey>`). `ExportSnapshot()`, `Rehydrate()`, and `skipped_keys.proto` only persisted `(uint32 counter, bytes key)` — dropping `EphemeralPublicKey` and FIFO `_skippedKeyOrder`.
    - Because `InboundIngressPipeline` reloads and re-saves `DirectRatchetSession` from SQLite **on every message** (not only on restart), three failures occur in live multi-turn exchanges:
      1. **Counter collision data loss**: Message counters reset to `0` on every DH ratchet turn. If Epoch $E_0$ stages delayed counter $c$ (via `PN`) and Epoch $E_1$ also skips counter $c$, `_skippedMessageKeys[c]` overwrites and permanently destroys $E_0$'s skipped key on `SaveSessionAsync`.
      2. **Wrong-epoch re-attribution + `TryGetSkippedKey` Step-2 bug**: `Rehydrate` re-binds all persisted keys onto the *current* `RemoteEphemeralPublicKey` ($E_1$), and `TryGetSkippedKey` Step 2 (`lines 558–564`) falls through to `(RemoteEphemeralPublicKey, counter)` even when the caller supplied a non-matching `remoteEphemeralKey` ($E_0 \neq E_1$) — popping and destroying $E_1$'s key on an $E_0$ packet and failing AES-GCM (`DECRYPTION_FAILED`).
      3. **Stale-epoch duplicate triggers session reset (`DecryptionErrorReceipt`)**: Once all skipped keys for $E_0$ are consumed, `DirectRatchetSession` forgets $E_0$ ever existed. A benign network/spool redelivery of `(E_0, 0)` causes `InboundIngressPipeline` to treat $E_0$ as a *new* DH ratchet key, fail AEAD, and emit a `DecryptionErrorReceipt` (`RecoverResendableSessionAsync`), tearing down a healthy Double Ratchet session. Likewise, `COUNTER_ALREADY_PASSED` / `SKIPPED_KEY_NOT_FOUND` on same-epoch duplicates currently calls `FailWithDecryptionErrorReceiptAsync` instead of dropping the duplicate quietly like `libsignal`'s `DuplicateMessageException`.
  - **Defect 2 — Residual `REPO-011` violation in `SqlPeerIntroductionConsentRepository` (`peer_introduction_consents.InvitationData`)**:
    - `SqlPeerIntroductionConsentRepository` converts domain `PeerInvitation` → `PeerInvitationWireDto` → `IPayloadSerializer` (`ProtobufPayloadSerializer`, the wire serializer) and silently swallows deserialization/validation failures into `invitation = null`. This violates `REPO-011` (no wire-proto reuse in storage blobs; no `ProtobufPayloadSerializer` coupling; fail-closed deserialization).
  - **Audited `INT-REF-04` surfaces confirmed Signal-aligned (no changes needed)**:
    - `ops_outbox_jobs.CachedDeviceEnvelopesBlob` (`outbox_cache.proto`): P2P-hardened durable extension of `SignalServiceMessageSender`'s in-flight `409`/`410` per-device ciphertext cache (`device_id`, `registration_id` `1..16383`, `wire_bytes`), preventing Double Ratchet double-stepping across relay outages and vault restarts.
    - `peer_profiles` & `peer_profile_snapshots` (`peer_profile.proto`): matches Signal client's decrypted `RecipientTable` plus bounded (`<= 5`) per-relay snapshot anti-rollback required by multi-relay P2P.
    - `chat_group_invitation_members`: matches Signal's relational pending-group membership model for Message Request UI prior to zkgroup promotion.
    - *(Documented non-goal)*: `libsignal`'s `SessionRecord.previous_sessions` (archiving up to 40 superseded `SessionStructure`s for crossed `PreKey` handshakes) is a distinct protocol capability, intentionally kept out of `INT-REF-04A` scope.
- **Changes**:
  1. **Unify `DirectRatchetSession` on Epoch-Keyed Skipped Keys + Bounded Retired-Epoch History** ([DirectRatchetSession.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Domain/Security/Model/DirectRatchetSession.cs)):
     - Delete `_skippedMessageKeys` (`Dictionary<uint, MessageKey>`) completely; `_epochSkippedMessageKeys` (`Dictionary<SkippedMessageKeyId, MessageKey>`) + `_skippedKeyOrder` (`Queue<SkippedMessageKeyId>`) is the sole skipped-key store (`SkippedKeyCount => _epochSkippedMessageKeys.Count`).
     - Add `public const int MaxRetiredEpochs = 5;` (matching `libsignal`'s `MAX_RECEIVER_CHAINS = 5`) and `private readonly Queue<DhPublicKey> _retiredRemoteEphemeralKeys = new();` (cleared in `Zeroize()`).
     - In `StepDhRatchet`: before mutating state, if `_retiredRemoteEphemeralKeys.Contains(newRemoteEphemeralKey)`, return `DomainResult.Failure(new DomainError("STALE_RATCHET_EPOCH", "Remote ephemeral key belongs to an already-retired receiving chain."))`. When replacing a non-null `RemoteEphemeralPublicKey != newRemoteEphemeralKey`, enqueue the retiring `RemoteEphemeralPublicKey` into `_retiredRemoteEphemeralKeys` (evicting oldest while count `>= MaxRetiredEpochs`).
     - In `TryGetSkippedKey(uint counter, DhPublicKey? remoteEphemeralKey = null)`: resolve `var effectiveKey = remoteEphemeralKey ?? RemoteEphemeralPublicKey;` and look up `new SkippedMessageKeyId(effectiveKey, counter)` in `_epochSkippedMessageKeys` — **never** fall back to `RemoteEphemeralPublicKey` when an explicit `remoteEphemeralKey` differs from `RemoteEphemeralPublicKey`.
     - Replace `IReadOnlyDictionary<uint, byte[]> SkippedMessageKeys` on `DirectRatchetSessionSnapshot` with:
       - `public readonly record struct SkippedMessageKeySnapshot(DhPublicKey? EphemeralPublicKey, uint Counter, byte[] KeyBytes);`
       - `IReadOnlyList<SkippedMessageKeySnapshot> SkippedMessageKeys` (exported in live `_skippedKeyOrder` FIFO eviction order) and `IReadOnlyList<DhPublicKey> RetiredRemoteEphemeralKeys`.
     - Update `DirectRatchetSession` constructor and `DirectRatchetSession.Rehydrate` to accept `IEnumerable<KeyValuePair<SkippedMessageKeyId, MessageKey>>? skippedKeys = null` and `IEnumerable<DhPublicKey>? retiredRemoteEphemeralKeys = null` (removing the broken counter-only `IEnumerable<KeyValuePair<uint, MessageKey>>?` parameter so un-scoped skipped keys cannot compile).
  2. **Suppress `DecryptionErrorReceipt` on Duplicate / Stale-Counter Replay (`libsignal` `DuplicateMessageException` Parity)** ([InboundIngressPipeline.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Application/Ingress/InboundIngressPipeline.cs)):
     - In `ProcessDirectAsync`, when `StepDhRatchet`, `StepReceivingChain`, or `TryGetSkippedKey` fails with `STALE_RATCHET_EPOCH`, `COUNTER_ALREADY_PASSED`, or `SKIPPED_KEY_NOT_FOUND`, return `DomainResult.Failure(error)` directly **without** calling `FailWithDecryptionErrorReceiptAsync` (`MailboxDrainService` still logs, deletes from the pending spool, and acks the relay queue cleanly). Genuine session desyncs (`SESSION_NOT_FOUND`, `DECRYPTION_FAILED` AEAD failure, `INVALID_SESSION_STATE`, `SKIP_THRESHOLD_EXCEEDED`) continue to emit `DecryptionErrorReceipt`.
  3. **Upgrade `skipped_keys.proto` & `RatchetSkippedKeysStorageSerializer`** ([skipped_keys.proto](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Protos/skipped_keys.proto), [RatchetSkippedKeysStorageSerializer.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Serialization/RatchetSkippedKeysStorageSerializer.cs), [SqliteRatchetSessionRepository.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Persistence/Repositories/SqliteRatchetSessionRepository.cs)):
     - Update `skipped_keys.proto` (dev-phase DBs deleted on schema change — no dual-read):
       ```proto
       message SkippedMessageKeysProto {
         repeated SkippedMessageKey keys = 1;           // ordered oldest-first (FIFO eviction order)
         repeated bytes retired_ephemeral_keys = 2;     // bounded (<= 5) retired 32B remote DH pubkeys
       }

       message SkippedMessageKey {
         optional bytes ephemeral_public_key = 1;       // 32B remote X25519 ratchet pubkey (optional only for synthetic null-ephemeral unit tests)
         uint32 counter = 2;
         bytes key = 3;                                 // 32B symmetric message-key seed
       }
       ```
     - Update `RatchetSkippedKeysStorageSerializer` to round-trip `(SkippedKeys, RetiredRemoteEphemeralKeys)` (returning `null` blob only when both lists are empty) and wire into `SqliteRatchetSessionRepository`.
  4. **Replace Wire `IPayloadSerializer` in `SqlPeerIntroductionConsentRepository` with Dedicated Storage Proto** ([SqlPeerIntroductionConsentRepository.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Persistence/Repositories/SqlPeerIntroductionConsentRepository.cs)):
     - Add `Protos/peer_invitation_storage.proto` (`PeerInvitationStorageProto { bytes inviter_identity_id = 1; bytes inviter_identity_key = 2; string relay_endpoint = 3; }`) and `Serialization/PeerInvitationStorageSerializer.cs` mapping domain `PeerInvitation` ↔ `byte[]` directly (fail-closed on corrupt bytes or invalid `PeerInvitation.Create` result — no silent `null` collapse).
     - Remove the `IPayloadSerializer` constructor parameter and `PeerInvitationWireDto` reference from `SqlPeerIntroductionConsentRepository` (and update `SqlitePeerIntroductionConsentRepositoryTests` + `spec/repository.spec.md` §2.5 examples).
  5. **TDD Unit, Persistence & Scenario Tests**:
     - `DirectRatchetSessionTests`: (a) colliding skipped counter `1` across Epoch $E_0$ and Epoch $E_1$ survives `ExportSnapshot()` → `Rehydrate()` with both `(E_0, 1)` and `(E_1, 1)` decrypting distinct keys and FIFO eviction order preserved; (b) `TryGetSkippedKey(1, E_0)` when only `(E_1, 1)` exists fails without consuming `(E_1, 1)`; (c) `StepDhRatchet(E_0)` after $E_0$ retired returns `STALE_RATCHET_EPOCH` up to `MaxRetiredEpochs = 5`.
     - `InboundIngressPipeline` unit test: replaying an already-consumed `(E_0, 0)` packet after ratcheting to $E_1$ returns `STALE_RATCHET_EPOCH` and emits **zero** `DecryptionErrorReceipt`s while keeping the $E_1$ session intact; genuine AEAD tamper on `(E_1, nextCounter)` still emits `DecryptionErrorReceipt`.
     - `RatchetSkippedKeysStorageSerializerTests` & `SqliteRatchetSessionRepositoryTests`: round-trip multi-epoch colliding counters + retired ephemeral keys through real SQLite.
     - `PeerInvitationStorageSerializerTests` & `SqlitePeerIntroductionConsentRepositoryTests`: round-trip `PeerInvitation` without `IPayloadSerializer` and assert corrupt `InvitationData` throws instead of silently returning `null`.
     - Update `AdvancedSessionScenarioTests` (`Percolator.Domain.IntegrationTests`) for the updated `DirectRatchetSession.Rehydrate` signature.
- **Verify**:
  - `dotnet build source/Percolator.sln --no-restore --nologo -v q` (`0` errors)
  - `dotnet test source/Percolator.Domain.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Domain.IntegrationTests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Application.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~RatchetSkippedKeys|FullyQualifiedName~SqliteRatchetSessionRepositoryTests|FullyQualifiedName~PeerInvitationStorage|FullyQualifiedName~SqlitePeerIntroductionConsentRepositoryTests" --verbosity minimal`
  - `dotnet test source/Percolator.ApplicationIntegrationTests --no-restore --verbosity minimal` (8/8 passing)

---

### `INT-FIX-06` ✅ — Domain Integration Tests: Migrate `GroupMutationScenarioTests` & `ScenarioGroupBuilder` onto the `RelayMutationDelta` Ledger API
- **Dependencies**: none (pre-existing breakage — must land **before** `INT-REF-03`, whose full-solution gate cannot pass while these files fail to compile).
- **Allowed Projects**: `Percolator.Domain.IntegrationTests` **only**. Do not modify `Percolator.Domain` production code.
- **Context (why the build is broken)**: The Groups V2 ledger refactor migrated `RelayGroupLedger` from an externally-supplied role-set model to a self-contained member-table model, but the two consumer files in this test project were never migrated. They fail to compile with `CS0103: The name 'EncryptedEntriesBlob' does not exist` (6x) and `CS7036` on `GroupChannel.Rebase` (1x). `EncryptedEntriesBlob` is deleted from the codebase — do not reintroduce it.
- **Reference example of correct new-API usage**: `source/Percolator.Domain.Tests/Delivery/RelayGroupLedgerTests.cs` — read it first.
- **Current production API surface** (all in `source/Percolator.Domain/Delivery/Hosting/`):
  - `RelayGroupLedger.CommitMutation(EpochNumber baseEpoch, RelayMutationDelta delta, ZkPresentationBytes presentation, ServerSecretParamsBytes serverSecretParams, IZkGroupVerifier zkVerifier, IDateTimeProvider timeProvider)` — the ledger owns role state internally; the trailing `adminSet`/`activeSet`/`pendingSet` parameters and the blob parameter are **gone**.
  - `RelayMutationDelta` variants (records, constructed with `new`): `AddPending(UuidCiphertextBytes target, ChannelRole role)`, `PromotePending(EncryptedFieldBytes? profile)`, `DeletePending(target)`, `DeleteMember(target)`, `ModifyRole(target, newRole)`, `SetTitle(EncryptedFieldBytes title)`, `SetDisappearingTimer(EncryptedFieldBytes timer)`, `SetOwnProfileCredential(EncryptedFieldBytes? profile)`. Authorization is enforced inside the ledger: `AddPending`/`SetTitle`/`ModifyRole` require the presenter to be an **active admin** in the ledger's own member table; `PromotePending` requires the presenter to be a pending member.
  - `RelayGroupLedger.Rehydrate(channelId, relayIdentityId, epoch, encryptedTitle, encryptedDisappearingTimer, publicParams, IEnumerable<RelayMemberEntry> activeMembers, IEnumerable<RelayPendingMemberEntry> pendingMembers, lastUpdatedUtc)` — direct state seeding (throws on invalid input; requires at least one active admin). `RelayMemberEntry(uuidCiphertext, role, joinedAtEpoch, joinedAtUtc, EncryptedFieldBytes? profile)`; `RelayPendingMemberEntry(uuidCiphertext, role, addedByCiphertext, invitedAtUtc)`.
  - `EncryptedFieldBytes.FromSpan(...)` is length-agnostic — reuse the old blob sizes (`new byte[128]`/`[140]`/`[160]`/`[180]`) verbatim.
  - `GroupChannel.Rebase` gained a third parameter: `Rebase(newEpoch, currentMembers, ICryptoEngine cryptoEngine, IDateTimeProvider timeProvider, ...)`. `_cryptoEngine` in the test fixture is a `ScenarioCryptoEngine`, which implements `ICryptoEngine` — pass it directly.
- **Changes**:
  1. **`Builders/ScenarioGroupBuilder.cs`** — the ledger must seed members as active from genesis, with configurable roles (mutation authorization is now internal to the ledger, so a member's ledger-side role can no longer be injected per-call):
     - Add a field: `private readonly Dictionary<ScenarioParticipant, ChannelRole> _ledgerRoles = new();`
     - Change the method signature to `public ScenarioGroupBuilder WithMember(ScenarioParticipant member, ChannelRole ledgerRole = ChannelRole.Member)` and, inside the existing `if (!_members.Contains(member))` block, add `_ledgerRoles[member] = ledgerRole;` after `_members.Add(member);`. Channel-side invite/promote behavior stays exactly as-is — the role parameter affects only the ledger seed.
     - Replace the entire ledger-construction block (the `genesisBlob`/`adminSet`/`activeSet`/`pendingSet` locals and the `RelayGroupLedger.CreateGenesis(...)` call) with direct seeding via `Rehydrate`:
       ```csharp
       // 3. RelayGroupLedger — seed member state directly. Mutation authorization is
       // internal to the ledger (Groups V2 model): a member's ledger-side role is fixed
       // at genesis because roles cannot be injected per-commit.
       var activeEntries = _members.Select(m => new RelayMemberEntry(
           ScenarioZkProofEngine.CiphertextFor(m.IdentityId),
           m == _admin ? ChannelRole.Admin : _ledgerRoles.GetValueOrDefault(m, ChannelRole.Member),
           EpochNumber.Genesis,
           _timeProvider.UtcNow,
           null)).ToList();

       var ledger = RelayGroupLedger.Rehydrate(
           channelId,
           relay,
           EpochNumber.Genesis,
           EncryptedFieldBytes.FromSpan(new byte[128]),
           EncryptedFieldBytes.FromSpan(new byte[128]),
           publicParams,
           activeEntries,
           Array.Empty<RelayPendingMemberEntry>(),
           _timeProvider.UtcNow);
       ```
       All required types are already in scope via the file's existing usings (`Percolator.Domain.Channels.ValueObjects`, `Percolator.Domain.Delivery.Hosting`, `Percolator.Domain.Delivery.ValueObjects`). `System.Linq` is needed for `Select`/`ToList` — check whether the project uses implicit usings; if the file does not compile, add `using System.Linq;`.
  2. **`GroupMutationScenarioTests.cs`** — migrate all three tests. General rule for every `ledger.CommitMutation(...)` call: delete the mutation-kind enum argument, the blob argument, and the three trailing `HashSet<UuidCiphertextBytes>` arguments; pass a `new RelayMutationDelta.Xxx(...)` as the second argument instead. Exact edits:
     - **Test `GroupRebase_ConcurrentEpochMutationConflict_ResolvesViaRebase`**:
       - `.WithMember(bob)` becomes `.WithMember(bob, ChannelRole.Admin)` — Bob must be a ledger-side active admin **from genesis**, otherwise his retried `SetTitle` is rejected as `UNAUTHORIZED_MUTATION`. The explicit channel-side `channel.ChangeMemberRole(..., ChannelRole.Admin, ...)` call stays — it is still required for `bobChannel.RenameGroup` authorization and preserves the `channel.CurrentEpoch == 3` assertion.
       - Delete the three now-unused role-set helper local functions `AdminSet()`, `ActiveSet()`, `PendingWithCharlie()` and the blob locals `aliceNewBlob`, `bobNewBlob`, `finalBlob`.
       - Alice's commit becomes:
         ```csharp
         var aliceCommit = ledger.CommitMutation(
             EpochNumber.Genesis,
             new RelayMutationDelta.AddPending(ScenarioZkProofEngine.CiphertextFor(charlie.IdentityId), ChannelRole.Member),
             aliceProof,
             ScenarioGroupBuilder.ScenarioServerSecretParams,
             _zkEngine,
             _timeProvider);
         ```
       - Bob's stale commit uses the same shape with `bobProof` and delta `new RelayMutationDelta.SetTitle(EncryptedFieldBytes.FromSpan(new byte[140]))`.
       - The `EPOCH_CONFLICT` / `"Rebase required"` assertions are unchanged (the production error message still contains that text).
       - Fix the rebase call to `bobChannel.Rebase(ledger.CurrentEpoch, updatedMembers, _cryptoEngine, _timeProvider);`
       - Bob's retry uses the same shape with `retryProof`, `ledger.CurrentEpoch` as base epoch, and delta `new RelayMutationDelta.SetTitle(EncryptedFieldBytes.FromSpan(new byte[180]))`. Final assertions (`IsSuccess`, `CurrentEpoch == 2`) unchanged.
     - **Test `NonAdminMutation_IsRejectedByRoleSets`**: the commit becomes `ledger.CommitMutation(ledger.CurrentEpoch, new RelayMutationDelta.SetTitle(EncryptedFieldBytes.FromSpan(new byte[140])), bobProof, ScenarioGroupBuilder.ScenarioServerSecretParams, _zkEngine, _timeProvider)`. Bob is seeded as a plain active member (default `.WithMember(bob)`), so the ledger itself rejects him — the `UNAUTHORIZED_MUTATION` and epoch-unchanged assertions are unchanged. Update the stale comment: authorization is now enforced by the ledger's internal member table, not an externally supplied role set.
     - **Test `InvalidPresentation_IsRejectedBeforeRoleChecks`**: same `SetTitle` transformation with `proof`; the `INVALID_ZK_PROOF` assertion is unchanged. Rename the test to `InvalidPresentation_IsRejectedBeforeAuthorization` and update its comments — presentation verification still runs before authorization, but there are no longer separate "role checks".
- **Key semantic invariants to preserve** (do not weaken assertions):
  - Ledger epochs: genesis `0`, after Alice's commit `1`, after Bob's retry `2`.
  - `ScenarioZkProofEngine` needs **no changes** — its `VerifyPresentation` already maps presentations to deterministic ciphertexts compatible with the internal member table.
  - The builder is consumed only by `GroupMutationScenarioTests.cs` — no other files need migration.
- **Verify**:
  - `dotnet test source/Percolator.Domain.IntegrationTests --no-restore --verbosity minimal` (all tests pass)
  - `dotnet build source/Percolator.sln --no-restore --nologo -v q` produces **zero** `error CS` lines (full-solution compile gate — adopt this as the standing check for every subsequent ticket)
