# Percolator Integration Test Suite Refactor Plan (`plan-refactor.md`)

**Status**: `INT-REF-01` ✅ Complete; `INT-REF-02` ✅ Harness Builders & 4 Replacement Journeys Authored; `INT-FIX-01..06` ✅ Complete; `INT-REF-04` ✅ Complete; `INT-REF-04A` ✅ Complete; `INT-REF-04B` ✅ Complete; `INT-REF-04C..04F` ✅ Complete; `INT-REF-04G` ⬜ Scheduled (Canonical Cryptographic `RelayIdentityId` + `libsignal` Single-Record `DirectRatchetSessionRecord` & `Tahini` Parity + Multi-Persona Vault Isolation + Proto3 `optional` Presence & Compatibility Audit); `INT-REF-03` ⬜ Final Solution Gate.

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

### `INT-REF-04A` ✅ — Infrastructure: Decouple `SqlPeerIntroductionConsentRepository` Storage from Wire `IPayloadSerializer` (`REPO-011` Completion)
- **Dependencies**: `INT-REF-04`.
- **Allowed Projects**: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`.
- **Root-Cause Diagnosis**:
  - [SqlPeerIntroductionConsentRepository.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Persistence/Repositories/SqlPeerIntroductionConsentRepository.cs) currently converts domain `PeerInvitation` → `PeerInvitationWireDto` → `IPayloadSerializer` (`ProtobufPayloadSerializer`, the wire app-payload serializer) and silently swallows deserialization or domain validation failures into `invitation = null` inside `MapToDomain`. This violates `REPO-011` (never reuse wire protos or `ProtobufPayloadSerializer` for storage columns; never swallow corrupt storage blobs into silent `null`s).
- **Mechanical Implementation Steps**:
  1. **Add dedicated storage proto** `source/Percolator.Infrastructure/Protos/peer_invitation_storage.proto` (auto-compiled by csproj `Protos\*.proto` glob):
     ```proto
     syntax = "proto3";
     package percolator.infrastructure;
     option csharp_namespace = "Percolator.Infrastructure.Protos";

     // Storage-only message for PeerIntroductionConsentEntity.InvitationData (REPO-011).
     // Never coupled to chat.proto wire messages.
     message PeerInvitationStorageProto {
       bytes inviter_identity_id = 1;       // 16-byte PublicIdentityId
       bytes inviter_identity_key = 2;      // 32-byte Ed25519 IdentityKey
       string relay_endpoint = 3;           // Normalized RelayEndpoint (percolator://...)
       bytes relay_signing_public_key = 4;  // 32-byte Ed25519 RelaySigningPublicKey (populated in INT-REF-04B)
     }
     ```
  2. **Add storage mapper** `source/Percolator.Infrastructure/Serialization/PeerInvitationStorageSerializer.cs`:
     - `internal static class PeerInvitationStorageSerializer` with:
       - `public static byte[] Serialize(PeerInvitation invitation)`: validates `ArgumentNullException.ThrowIfNull(invitation)`, populates `PeerInvitationStorageProto` (`ByteString.CopyFrom(invitation.InviterIdentityId.ToByteArray())`, `ByteString.CopyFrom(invitation.InviterIdentityKey.Span)`, `invitation.RelayEndpoint.Value`), returns `proto.ToByteArray()`.
       - `public static PeerInvitation Deserialize(ReadOnlySpan<byte> data)`: throws `InvalidDataException` when `data.IsEmpty`; parses `PeerInvitationStorageProto.Parser.ParseFrom(data)` (wrapping `InvalidProtocolBufferException` in `InvalidDataException`); validates `InviterIdentityId.Length == 16`, `InviterIdentityKey.Length == 32`, `RelayEndpoint.Create(proto.RelayEndpoint)` `IsSuccess`, and `PeerInvitation.Create(...)` `IsSuccess` — throwing `InvalidDataException` on any failure (fail-closed; zero silent `null` return).
  3. **Update `SqlPeerIntroductionConsentRepository`** ([SqlPeerIntroductionConsentRepository.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Persistence/Repositories/SqlPeerIntroductionConsentRepository.cs)):
     - Remove `private readonly IPayloadSerializer _serializer;` and remove `IPayloadSerializer serializer` from the constructor signature (`public SqlPeerIntroductionConsentRepository(IDbContextFactory<PercolatorDbContext> dbContextFactory)` — DI resolves `IDbContextFactory<PercolatorDbContext>` automatically).
     - Remove `PeerInvitationWireDto` and `Percolator.PluginSdk` usage for serialization:
       - In `AddAsync` and `UpdateAsync`: `byte[]? invitationData = consent.Invitation != null ? PeerInvitationStorageSerializer.Serialize(consent.Invitation) : null;`.
       - In `MapToDomain`: `PeerInvitation? invitation = entity.InvitationData is { Length: > 0 } ? PeerInvitationStorageSerializer.Deserialize(entity.InvitationData) : null;`.
  4. **Update `repository.spec.md`** ([repository.spec.md](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/spec/repository.spec.md) §2.5 bullet 1): add `PeerInvitationStorageProto` to the conformant examples list.
  5. **Tests** (`Percolator.Infrastructure.Tests`):
     - Update [SqlitePeerIntroductionConsentRepositoryTests.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure.Tests/Persistence/Repositories/SqlitePeerIntroductionConsentRepositoryTests.cs) to construct `new SqlPeerIntroductionConsentRepository(_db.ContextFactory)` (removing `ProtobufPayloadSerializer`) and add one test verifying that corrupt bytes written to `peer_introduction_consents.invitation_data` throw `InvalidDataException` on `GetByIdAsync` instead of silently returning `Invitation == null`.
- **Verify**:
  - `dotnet build source/Percolator.sln --no-restore --nologo -v q` (`0` errors)
  - `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~SqlitePeerIntroductionConsentRepositoryTests" --verbosity minimal`

---

### `INT-REF-04B` ✅ — Cryptographic `RelayIdentityId` Derivation, Persisted `RelaySigningPublicKey` Pinning & Out-of-Band Invitation Relay Pinning
- **Dependencies**: `INT-REF-04A`.
- **Allowed Projects**: `Percolator.Domain`, `Percolator.Application`, `Percolator.Apps.Chat`, `Percolator.Infrastructure`, `Percolator.Desktop`, `Percolator.Simulator`, `Percolator.Domain.Tests`, `Percolator.Application.Tests`, `Percolator.Apps.Chat.Tests`, `Percolator.Infrastructure.Tests`, `Percolator.Desktop.Tests`, `Percolator.ApplicationIntegrationTests`.
- **Signal Reference (`sealed_sender.proto` + `CertificateGenerator.java`) & P2P Root-Cause Diagnosis**:
  - In `Signal-Server` ([CertificateGenerator.java](file:///c:/Users/squir/source/repos/Signal-Server/service/src/main/java/org/whispersystems/textsecuregcm/auth/CertificateGenerator.java)) and `libsignal` ([sealed_sender.proto](file:///c:/Users/squir/source/repos/libsignal/rust/protocol/src/proto/sealed_sender.proto)), Signal embeds its `ServerCertificate` signing public key on the wire inside every `SenderCertificate`, anchored to a root `TrustRoot` Ed25519 public key hardcoded in official client builds.
  - Percolator is decentralized P2P (each relay has its own Ed25519 signing keypair), yet currently has three broken seams:
    1. `RelayRegistration` / `RelayRegistrationEntity` **never persists `RelaySigningPublicKey`**! Production `RelayDirectoryService.ListAsync()` always leaves `RelayDirectoryEntry.RelaySigningPublicKey == null`, forcing `TestPersonaNode` and `SimulatedPersonaHost` to wrap `IRelayDirectory` in an in-memory `SigningKeyPinningRelayDirectoryDecorator` while production `Percolator.Desktop` fails `SealedEnvelopeUnwrapper.Unwrap` (`RELAY_SIGNING_KEY_MISSING`) on every remote relay!
    2. Callers invent arbitrary `PublicIdentityId.New()` GUIDs when registering a remote relay (`AddConnectionDialogViewModel.cs:281`, `RelayStateService.cs:176`), so two peers (or LAN `127.0.0.1:5100` vs WAN `203.0.113.10:5100`) never agree on `RelayIdentityId` — forcing 6 SQLite tables and `ChannelId.DeterministicForDirect` to key on mutable `RelayEndpoint` URL strings that silently break sessions and channels whenever a relay's IP, DNS hostname, or port changes.
    3. `PeerInvitation` (`percolator://invite/...`) and `GroupInvitationDto` carry `RelayEndpoint` without `RelaySigningPublicKey`, missing out-of-band cryptographic relay pinning.
- **Mechanical Implementation Steps**:
  1. **Canonical `RelayIdentityId` Derivation & `RelaySigningPublicKey` on `RelayRegistration`** ([RelayRegistration.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Domain/Delivery/Model/RelayRegistration.cs), [IRelayDirectory.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Domain/Delivery/Ports/IRelayDirectory.cs)):
     - Add deterministic helper on `RelayRegistration`:
       ```csharp
       private static readonly byte[] RelayIdentityDomainPrefix = "Percolator.RelayIdentity.v1"u8.ToArray();

       public static PublicIdentityId DeriveRelayIdentityId(IdentityKey relaySigningPublicKey)
       {
           ArgumentNullException.ThrowIfNull(relaySigningPublicKey);
           Span<byte> preimage = stackalloc byte[RelayIdentityDomainPrefix.Length + 32];
           RelayIdentityDomainPrefix.CopyTo(preimage);
           relaySigningPublicKey.Span.CopyTo(preimage[RelayIdentityDomainPrefix.Length..]);
           Span<byte> hash = stackalloc byte[32];
           SHA256.HashData(preimage, hash);
           return PublicIdentityId.FromBytes(hash[..16]);
       }
       ```
     - Add required `public IdentityKey RelaySigningPublicKey { get; }` (non-nullable — dev-only greenfield DB, every relay has a signing key) to `RelayRegistration`:
       - Pass required `IdentityKey relaySigningPublicKey` into `RelayRegistration.Create(...)` and `RelayRegistration.Rehydrate(...)`. When `DeriveRelayIdentityId(relaySigningPublicKey) != relayIdentityId`, `Create` returns `DomainResult<RelayRegistration>.Failure(new DomainError("RELAY_ID_KEY_MISMATCH", "RelayIdentityId does not match SHA-256 derivation of RelaySigningPublicKey."))`.
       - No `PinRelaySigningPublicKey` null-path needed: the key is immutable and verified at `Create` / `Rehydrate`.
     - Persist required `public byte[] RelaySigningPublicKey { get; set; } = Array.Empty<byte>();` (`BLOB`, `IsRequired()`) on `RelayRegistrationEntity` ([RelayEntities.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Persistence/Entities/RelayEntities.cs), [PercolatorDbContext.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Persistence/PercolatorDbContext.cs), [SqliteRelayRegistrationRepository.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Persistence/Repositories/SqliteRelayRegistrationRepository.cs)).
     - Update `IRelayDirectory` & `RelayDirectoryService` ([RelayDirectoryService.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Application/Delivery/RelayDirectoryService.cs)):
       - In `CreateLocalRelayHostAsync(string displayName, RelayEndpoint endpoint, IEnumerable<PublicIdentityId> initialLinkedOwnerIds, CancellationToken ct = default)` (**remove** the unused `PublicIdentityId relayIdentityId` parameter — do not accept and ignore a UI preview placeholder): generate `(priv, pub)` **first**, compute `var relayPubKey = IdentityKey.FromSpan(pub.Span); var derivedRelayId = RelayRegistration.DeriveRelayIdentityId(relayPubKey);`, and save `IdentityProfile`, `ILocalIdentityKeyStore`, and `RelayRegistration.Create(derivedRelayId, endpoint, null, _timeProvider, relayPubKey)` under `derivedRelayId`. In `ExchangeDirectoryService.CreateSelfHostedAsync`, persist `_settings.SaveAsync(result.Value!.RelayIdentityId.Value, ...)` using the returned `RelayIdentityId`.
       - Simplify `RegisterRemoteRelayAsync(RelayEndpoint endpoint, IdentityKey relaySigningPublicKey, CertificatePin? pinnedCertificate = null, CancellationToken ct = default)` (drop the redundant `relayIdentityId` parameter — derive `var canonicalId = RelayRegistration.DeriveRelayIdentityId(relaySigningPublicKey);` directly!). If a registration with `canonicalId` already exists, update `existing.UpdateEndpoint(endpoint)` idempotently instead of duplicating rows.
       - In `RelayDirectoryService.ListAsync`: populate `RelaySigningPublicKey: registration.RelaySigningPublicKey` directly (no null fallback needed).
  2. **Authenticated Relay Identity Discovery & Proof-of-Possession RPC (for Manual Remote Relay Registration TOFU)** ([authenticated_relay.proto](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Protos/authenticated_relay.proto), [AuthenticatedRelayEndpoint.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Transport/Endpoints/AuthenticatedRelayEndpoint.cs), [IRelayMailboxProvisioner.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Application/Delivery/Ports/IRelayMailboxProvisioner.cs), [GrpcRelayMailboxProvisioner.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Transport/GrpcRelayMailboxProvisioner.cs)):
     - Add to `AuthenticatedRelayService` in `authenticated_relay.proto`:
       ```proto
       message GetRelayIdentityRequest {
         bytes challenge_nonce = 1; // 32-byte CSPRNG client challenge preventing replay
       }
       message GetRelayIdentityResponse {
         bytes relay_signing_public_key = 1; // 32-byte Ed25519 public key
         bytes pop_signature = 2;            // 64-byte Ed25519("Percolator.RelayIdentityPop.v1" || relay_signing_public_key || challenge_nonce)
       }
       ```
       plus `bytes relay_signing_public_key = 3;` on `RegisterMailboxResponse`.
     - Implement `GetRelayIdentity` in `AuthenticatedRelayEndpoint` (signing `"Percolator.RelayIdentityPop.v1"u8 || relayPublicKey.Span || request.ChallengeNonce.Span` with the relay's Ed25519 private key when `request.ChallengeNonce.Length == 32`, zeroizing the private key in `finally`) and populate `RelaySigningPublicKey` in `ProvisionMailboxAsync`.
     - Add `Task<DomainResult<IdentityKey>> ProbeRelayIdentityAsync(RelayEndpoint endpoint, CancellationToken ct = default)` on `IRelayMailboxProvisioner` & `GrpcRelayMailboxProvisioner` (sends 32-byte random `challenge_nonce`, verifies 32-byte key + 64-byte Ed25519 PoP signature, returns `DomainResult<IdentityKey>`).
     - Also ensure `ProvisionMailboxAsync` verifies that if `response.RelaySigningPublicKey.Length == 32`, `RelayRegistration.DeriveRelayIdentityId(IdentityKey.FromSpan(response.RelaySigningPublicKey.Span)) == relayIdentityId` (returning `RELAY_SIGNING_KEY_MISMATCH` fail-closed on mismatch!).
     - Update `TestRelayServer.StartAsync` ([TestRelayServer.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.ApplicationIntegrationTests/Harness/TestRelayServer.cs)) and `SimulatedRelayHost.StartAsync` ([SimulatedRelayHost.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Simulator/Features/RelayedChat/SimulatedRelayHost.cs)) to derive `RelayIdentityId = RelayRegistration.DeriveRelayIdentityId(relayPublicKey)` from the relay's generated Ed25519 signing keypair, and **delete** both `SigningKeyPinningRelayDirectoryDecorator` hacks from `TestPersonaNode.cs` and `SimulatedPersonaHost.cs` (passing `relay.RelaySigningPublicKey` straight into `RegisterRemoteRelayAsync`!).
     - Update manual remote-relay UI registration in `AddConnectionDialogViewModel.SubmitRelayConnectionAsync` and `RelayStateService.AddRelayAsync` to call `_relayProvisioner.ProbeRelayIdentityAsync(relayEndpoint, ct)` (when not already registered) and pass the verified `IdentityKey` to `RegisterRemoteRelayAsync`.
  3. **Pin `RelaySigningPublicKey` Out-of-Band in `PeerInvitation` (`BinaryVersion = 3`), `PeerInvitationStorageProto` & `GroupInvitationDto`**:
     - Update `PeerInvitation` ([PeerInvitation.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Domain/Identities/ValueObjects/PeerInvitation.cs)) & `PeerInvitationPayload` ([PeerInvitationPayload.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Application/Invitations/PeerInvitationPayload.cs)):
       - Add required `IdentityKey RelaySigningPublicKey { get; }` and computed `public PublicIdentityId RelayIdentityId => RelayRegistration.DeriveRelayIdentityId(RelaySigningPublicKey);` (`PeerInvitation.Create(inviterIdentityId, inviterIdentityKey, relayEndpoint, relaySigningPublicKey)` returns `MISSING_RELAY_SIGNING_KEY` if null).
     - Update `PeerInvitationCodec` ([PeerInvitationCodec.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Application/Invitations/PeerInvitationCodec.cs)) to `BinaryVersion = 3` (use named `const int` offset constants, not inline literals):
       - Binary layout: `[0]: 0x03` (1B) || `[1..17]: IdentityId` (16B) || `[17..49]: IdentityKey` (32B) || `[49..81]: RelaySigningPublicKey` (32B, reject all-zero with `INVALID_RELAY_SIGNING_KEY`) || `[81..83]: EndpointLen` (`uint16` LE) || `[83..]: EndpointUtf8`.
     - Update `PeerInvitationStorageSerializer` (`INT-REF-04A`) to write and require 32-byte `proto.RelaySigningPublicKey`.
     - Update `PeerInvitationService.CreatePeerInvitationAsync`, `ShareInvitationDialogParams` / `ShareInvitationDialogViewModel` / `TransportsSidebarViewModel`, and `PersonaNodeFacade.CreateInvitationAsync` to include `matchingEntry.RelaySigningPublicKey` (returning `RELAY_SIGNING_KEY_MISSING` if absent).
     - In `OutboundConnectionWorkflow.ConnectAsync`: match the linked relay by **`r.RelayIdentityId == invitation.RelayIdentityId`** (instead of `r.Endpoint == invitation.RelayEndpoint`!) and verify `FixedTimeEquals(matchingRelay.RelaySigningPublicKey.Span, invitation.RelaySigningPublicKey.Span)` — so LAN and WAN peers on the same relay match cleanly and any MitM relay substitution fails closed with `RELAY_SIGNING_KEY_MISMATCH`!
     - Add required `IdentityKey RelaySigningPublicKey` (non-nullable domain value object, not raw `byte[]?`) to `GroupInvitationDto` ([GroupInvitationDto.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Apps.Chat/Features/GroupInvitations/GroupInvitationDto.cs)), `GroupInvitationProto` (`bytes relay_signing_public_key = 11;` in `chat.proto` — **field 10 is already `revision`**; fields 4 and 11 are free, use `11` — + `ProtobufPayloadSerializer` validating 32 bytes non-zero), `PendingGroupInvitation`, and `ChatGroupInvitationEntity`; populate it in `GroupLifecycleService` when sending invitations and verify it against `IRelayDirectory` when accepting a group invitation (`AcceptInvitationAsync`).
  4. **Key `ChannelId.DeterministicForDirect` & `DirectChannel`/`GroupChannel` by `RelayIdentityId`**:
     - In [ChannelId.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Domain/Channels/ValueObjects/ChannelId.cs):
       - Replace `DeterministicForDirect(PublicIdentityId a, PublicIdentityId b, RelayEndpoint relayEndpoint)` with:
         ```csharp
         public static ChannelId DeterministicForDirect(PublicIdentityId a, PublicIdentityId b, PublicIdentityId relayIdentityId)
         {
             if (!relayIdentityId.IsValid) throw new ArgumentException("RelayIdentityId must be valid.", nameof(relayIdentityId));
             var (first, second) = a.Value.CompareTo(b.Value) < 0 ? (a, b) : (b, a);
             Span<byte> combined = stackalloc byte[48];
             first.TryWriteBytes(combined[..16]);
             second.TryWriteBytes(combined[16..32]);
             relayIdentityId.TryWriteBytes(combined[32..48]);
             Span<byte> hash = stackalloc byte[32];
             SHA256.HashData(combined, hash);
             return FromBytes(hash[..16]);
         }
         ```
     - Add `PublicIdentityId? RelayIdentityId { get; private set; }` to `DirectChannel`, `GroupChannel`, `ChatChannelEntity` (`Guid? RelayIdentityId`), `SqliteChannelRepository`, `InboundEnvelope` (`PublicIdentityId? RelayIdentityId { get; init; }`, stamped from `target.RelayIdentityId` in `MailboxDrainService.ProcessPersistedAsync` and `SealedEnvelopeUnwrapper.Unwrap`), and `DeliveryRoute` (`PublicIdentityId RelayIdentityId` alongside `RelayEndpoint`). Keep `RelayEndpoint?` on `DirectChannel`/`GroupChannel` **strictly as a network dial hint** (never for equality, lookup, or storage keys) while using `RelayIdentityId` for all `ChannelId.DeterministicForDirect(a, b, relayIdentityId)` computations! **Callsite inventory** (verified — source `relayIdentityId` from the `DeliveryRoute.RelayIdentityId` added in this ticket): `Percolator.Application/Connections/InboundConnectionWorkflow.cs`, `Connections/OutboundConnectionWorkflow.cs`, `Egress/PairwiseDeviceEncryptor.cs`, `Handshake/HandshakeInitiator.cs`, `Handshake/HandshakeResponder.cs`, `Ingress/InboundIngressPipeline.cs`, `Services/PeerConnectionService.cs`; tests: `Percolator.Application.Tests/Connections/InboundConnectionWorkflowTests.cs`, `OutboundConnectionWorkflowTests.cs`, `Handshake/HandshakeServiceTests.cs`.
     - Do **not** add a fake `CanonicalRelayId` fallback to production `RelayEndpointFallback`; keep synthetic relay IDs inside unit-test helpers only.
  5. **Tests**:
     - `RelayRegistrationTests` & `RelayDirectoryServiceTests`: deterministic `DeriveRelayIdentityId`, key-change rejection (`RELAY_SIGNING_KEY_CHANGED`), `RelaySigningPublicKey` persistence in `SqliteRelayRegistrationRepositoryTests` (zero `SigningKeyPinningRelayDirectoryDecorator`).
     - `PeerInvitationCodecTests`: `BinaryVersion = 3` round-trip preserving 32-byte `RelaySigningPublicKey` and rejecting all-zero `RelaySigningPublicKey` or version `0x02`.
     - `ChannelIdTests`: LAN endpoint vs WAN endpoint with the same `RelayIdentityId` produce the **identical** `ChannelId`, while two distinct `RelayIdentityId`s produce distinct `ChannelId`s.
- **Verify**:
  - `dotnet build source/Percolator.sln --no-restore --nologo -v q` (`0` errors)
  - `dotnet test source/Percolator.Domain.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Application.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Desktop.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~RelayRegistration|FullyQualifiedName~AuthenticatedRelayEndpoint|FullyQualifiedName~ChannelRepository" --verbosity minimal`

---

### `INT-REF-04C` ✅ — Domain, Application & Infrastructure: `libsignal`-Parity Single-Row `DirectRatchetSessionRecord` (`RecordStructure` + `Tahini` Tie-Breaker/Deadlock State + `MAX_RECEIVER_CHAINS = 5` + 104-Byte Canonical AAD)
- **Dependencies**: `INT-REF-04B`.
- **Allowed Projects**: `Percolator.Domain`, `Percolator.Application`, `Percolator.Infrastructure`, `Percolator.Domain.Tests`, `Percolator.Domain.IntegrationTests`, `Percolator.Application.Tests`, `Percolator.Apps.Chat.Tests`, `Percolator.Infrastructure.Tests`.
- **Signal Reference (`libsignal` `storage.proto`, `double_ratchet.rs`, `tahini.rs`, `protocol.rs`)**:
  - In `libsignal` ([storage.proto](file:///c:/Users/squir/source/repos/libsignal/rust/protocol/src/proto/storage.proto), [double_ratchet.rs](file:///c:/Users/squir/source/repos/libsignal/rust/protocol/src/double_ratchet.rs), [tahini.rs](file:///c:/Users/squir/source/repos/libsignal/rust/protocol/src/tahini.rs), [consts.rs](file:///c:/Users/squir/source/repos/libsignal/rust/protocol/src/consts.rs)):
    1. **Single Atomic `SessionRecord` per `(Owner, OwnerDevice, Peer, PeerDevice, RelayIdentityId)`**: `RecordStructure` stores `current_session` + up to `MAX_ARCHIVED_SESSIONS = 3` `previous_sessions` + `TahiniSessionManagementState { LastAct last_act, uint32 direction_change_ctr }` in **one atomic storage record** (matching `vault_sender_key_records`), eliminating split-row SQLite coordination and `RelayEndpoint` string keys.
    2. **Multi-Receiver-Chain Double Ratchet (`MAX_RECEIVER_CHAINS = 5`, `MAX_MESSAGE_KEYS = 2000`)**: Each `SessionStructure` retains up to `5` **live** `(SenderRatchetPublicKey, ChainKey, NextCounter, SkippedMessageKeys[<= 2000])` chains FIFO (`libsignal` does **not** kill prior `ChainKey`s on DH turns and does **not** rely on `PN`, so out-of-order messages delayed across 2+ DH turns still decrypt after SQLite reload!). Also enforces `MAX_FORWARD_JUMPS = 25_000` (`consts.rs:8`) as an upper bound and returns `DUPLICATE_MESSAGE` (suppressing `DecryptionErrorReceipt`) when an already-consumed counter `< chain.NextCounter` arrives.
    3. **`Tahini` Simultaneous-Initiation Tie-Breaker & Deadlock Breaker (`tahini.rs`)**:
       - Each session records `RatchetSessionOrigin` (`LocalNew = 1`, `LocalAcked = 2`, `Remote = 3` — no `Legacy` migration state in dev-only greenfield DBs), `LocalIdentityKey` (32B), `RemoteIdentityKey` (32B), and `InitiatorBaseKey` (32B `alice_base_key` — the session's unique initiation ID).
       - On simultaneous 0-RTT initiation (local active session is unacknowledged `LocalNew` with matching `RemoteIdentityKey`), `DecideInitiationPlacement` compares incoming `InitiatorBaseKey` against active `InitiatorBaseKey` **lexicographically byte-by-byte**: higher 32-byte key wins `Active` (archiving the loser); lower lands directly in `Archived` — **both peers deterministically pick the exact same winning active session**!
       - `Tahini` tracks `LastAct` (`Send`, `ReceiveActive`, `ReceiveInactive`, `Unset`) and `DirectionChangeCount`: alternating `Send ↔ ReceiveInactive` increments `DirectionChangeCount`, and when `DirectionChangeCount > 5` (`MAX_DIR_CHANGES = 5`), `OnReceiveInactive` archives the deadlocked active session so the next send re-initiates cleanly.
    4. **104-Byte Canonical Double Ratchet Associated Data (`protocol.rs` `SignalMessage::compute_mac`)**:
       - `libsignal` authenticates `IK_sender (32B) || IK_receiver (32B) || SignalMessage_header (RatchetPublicKey 32B || Counter 4B BE || PreviousChainLength 4B BE)` on every Double Ratchet message (not just the 32-byte `EphemeralPublicKey`!), binding both peers' identities and the full header against header/counter tampering.
- **Mechanical Implementation Steps**:
  1. **Refactor `DirectRatchetSession` (`SessionState` Equivalent)** ([DirectRatchetSession.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Domain/Security/Model/DirectRatchetSession.cs)):
     - Define constants: `MaxSkipThreshold = 2000`, `MaxReceiverChains = 5`, `MaxSkippedKeysPerChain = 2000`, `MaxForwardJumps = 25_000` (`libsignal` `consts.rs:8`), `MaxArchivedSessions = 3`, `MaxDirectionChanges = 5`.
     - Define `public enum RatchetSessionOrigin { LocalNew = 1, LocalAcked = 2, Remote = 3 }` (no `Legacy` value) and `[EditorBrowsable(EditorBrowsableState.Never)]` persistence-boundary snapshot records `SkippedMessageKeySnapshot(uint Counter, byte[] SeedBytes)`, `SenderChainSnapshot(DhPublicKey RatchetPublicKey, byte[]? EphemeralPrivateKeyBytes, byte[]? ChainKeyBytes, uint NextCounter)`, and `ReceiverChainSnapshot(DhPublicKey? SenderRatchetPublicKey, byte[]? ChainKeyBytes, uint NextCounter, IReadOnlyList<SkippedMessageKeySnapshot> SkippedMessageKeys)`. `DirectRatchetSessionSnapshot` becomes `(byte[] RootKey, uint PreviousSendingChainLength, SenderChainSnapshot? SendingChain, IReadOnlyList<ReceiverChainSnapshot> ReceiverChains, IdentityKey LocalIdentityKey, IdentityKey RemoteIdentityKey, DhPublicKey InitiatorBaseKey, RatchetSessionOrigin Origin)` (`PendingPreKey` arrives in INT-REF-04D).
     - `ReceiverChainState` (private nested class): `DhPublicKey? SenderRatchetPublicKey`, `ChainKey? ChainKey`, `uint NextCounter`, `Dictionary<uint, MessageKey> SkippedKeys` — all get/set within the class; deep-copy ctor for `Clone()`.
     - Add required (non-nullable) properties on `DirectRatchetSession`:
       - `public IdentityKey LocalIdentityKey { get; }`
       - `public IdentityKey RemoteIdentityKey { get; }`
       - `public DhPublicKey InitiatorBaseKey { get; }` (set to `x3DhResult.EphemeralPublicKey` in `CreateFromX3dhInitiator` and `remoteEphemeralPublicKey` in `CreateFromX3dhResponder`)
       - `public RatchetSessionOrigin Origin { get; private set; }`
       - `public bool IsKnownByPeer => Origin is RatchetSessionOrigin.LocalAcked or RatchetSessionOrigin.Remote;` (with `UnacknowledgedPreKeyState? PendingPreKey` placeholder property ready for `INT-REF-04D`, plus `SetOrigin(RatchetSessionOrigin)` and `MarkAcknowledgedByPeer()` which clears `PendingPreKey` and transitions `LocalNew → LocalAcked`).
     - Pass required `IdentityKey localIdentityKey, IdentityKey remoteIdentityKey` into `CreateFromX3dhInitiator` (or derive `localIdentityKey` from `x3DhResult.InitiatorIdentityKey`) and `CreateFromX3dhResponder`.
     - Add static helper `DirectRatchetSession.BuildCanonicalAssociatedData(IdentityKey senderIdentityKey, IdentityKey receiverIdentityKey, RatchetHeader header)` writing `104` bytes: `senderIdentityKey (32B) || receiverIdentityKey (32B) || header.EphemeralPublicKey (32B) || UInt32BigEndian(header.Counter) (4B) || UInt32BigEndian(header.PreviousChainLength) (4B)`.
     - Replace `_skippedMessageKeys` / `_epochSkippedMessageKeys` / `_receivingChainKey` with `List<ReceiverChainState> _receiverChains` (FIFO, max `5` live chains, each holding `SenderRatchetPublicKey`, live `ChainKey?`, `uint NextCounter`, and FIFO `Dictionary<uint, MessageKey>` bounded at `2000` keys) and implement `ConsumeReceivingKey(DhPublicKey? senderEphemeralKey, uint counter, ICryptoEngine engine)` + `Clone()` (deep-cloning all `ChainKey`s, `EphemeralPrivateKey`, and `MessageKey`s so trial decryption against candidate sessions never mutates a session unless AEAD verification succeeds!).
     - `ConsumeReceivingKey` semantics (mechanical): find the receiver chain whose `SenderRatchetPublicKey` equals `senderEphemeralKey` (null-keyed chain matches null); miss → `RECEIVER_CHAIN_NOT_FOUND`. If `counter < chain.NextCounter`: pop `SkippedKeys[counter]`; miss → `DUPLICATE_MESSAGE`. If `counter >= chain.NextCounter`: derive `CK_i → MK_i` stepping `chain.ChainKey` forward, staging `MK_i` into `SkippedKeys` for `i = NextCounter..counter-1` (fail `FORWARD_JUMPS_EXCEEDED` if `counter - NextCounter > MaxForwardJumps`, `SKIP_THRESHOLD_EXCEEDED` if `SkippedKeys.Count + staged > MaxSkippedKeysPerChain`), return `MK_counter`, set `NextCounter = counter + 1`, dispose consumed `ChainKey` when it reaches end of staging.
     - **API fate (no ambiguity)**: `StoreSkippedKey` and `TryGetSkippedKey` are **deleted** (folded into `ConsumeReceivingKey`); `StepDhRatchet` is rewritten as "find-or-append receiver chain for `newRemoteEphemeralKey`, rotate root key, reset sending chain" (keeps prior receiver chains live, evicts oldest beyond `MaxReceiverChains` with `Zeroize`); `ExportSnapshot`/`Rehydrate` re-shape to the new `DirectRatchetSessionSnapshot`; `SkippedKeyCount`/`EpochSkippedKeyCount`/`RemoteEphemeralPublicKey` derive from `_receiverChains` (current = last non-null `SenderRatchetPublicKey`). **Compile-touch inventory** (verified): `AdvancedSessionScenarioTests`, `WirePacketSimulator`, `DirectSessionScenarioTests` (`TryGetSkippedKey` callers → `ConsumeReceivingKey`), `SqliteRatchetSessionRepositoryTests` (snapshot assertions), `RatchetSkippedKeysStorageSerializerTests.cs` (**delete file**), `InMemoryRatchetSessionRepository` + `GroupLifecycleTestDoubles` (interface signature updates only — they store references).
  2. **Add Pure Domain `DirectRatchetSessionRecord` Aggregate (`RecordStructure` + `Tahini` State Machine)** (`source/Percolator.Domain/Security/Model/DirectRatchetSessionRecord.cs`):
     - `public enum TahiniLastAct { Send = 0, ReceiveActive = 1, ReceiveInactive = 2, Unset = 3 }`
     - `public enum NewSessionPlacement { Active = 0, Archived = 1 }`
     - `public sealed class DirectRatchetSessionRecord : ISensitiveSecret` keyed by `(PublicIdentityId OwnerIdentityId, DeviceId OwnerDeviceId, PublicIdentityId RemotePeerId, DeviceId RemoteDeviceId, PublicIdentityId RelayIdentityId)`:
       - Holds `DirectRatchetSession? ActiveSession`, `IReadOnlyList<DirectRatchetSession> ArchivedSessions` (newest-first, max `3`; evicted sessions `Zeroize()`d immediately), `TahiniLastAct LastAct` (default `Unset`), `uint DirectionChangeCount`.
       - Pure `Tahini` methods matching `libsignal/rust/protocol/src/tahini.rs` 1:1:
         - `InstallLocalInitiation(DirectRatchetSession newSession)` (`tahini::on_initiate`: stamps `LocalNew`, archives current `ActiveSession` calling `OnArchive()` to clear any `PendingPreKey`, sets `ActiveSession = newSession`, resets `DirectionChangeCount = 0`, `LastAct = Unset`).
         - `FindSessionByInitiatorBaseKey(DhPublicKey baseKey)` → returns `SessionLookupMatch?` (`public readonly record struct SessionLookupMatch(DirectRatchetSession Session, bool IsActive, int ArchivedIndex = -1);`).
         - `DecidePeerInitiationPlacement(DhPublicKey incomingBaseKey, IdentityKey incomingRemoteIdentity)` → `NewSessionPlacement` (`Active` if `ActiveSession == null || ActiveSession.IsKnownByPeer || (ActiveSession.RemoteIdentityKey != null && !ActiveSession.RemoteIdentityKey.Equals(incomingRemoteIdentity)) || CompareLexicographical(incomingBaseKey.Span, ActiveSession.InitiatorBaseKey) > 0`; otherwise `Archived`).
         - `CommitPeerInitiation(DirectRatchetSession newSession, NewSessionPlacement placement)` (`tahini::commit_received_initiation`: stamps `Remote`; if `Active`, archives prior active, resets `DirectionChangeCount = 0`, sets `LastAct = ReceiveActive`; if `Archived`, pushes into `_archivedSessions` at index `0` and trims `> 3`).
         - `OnSend()` (`if (LastAct == ReceiveInactive) DirectionChangeCount++; LastAct = Send;`).
         - `OnReceiveActive()` (`ActiveSession?.MarkAcknowledgedByPeer(); LastAct = ReceiveActive;`).
         - `OnReceiveInactive(DirectRatchetSession archivedSession)` (`archivedSession.MarkAcknowledgedByPeer(); if (LastAct == Send) DirectionChangeCount++; LastAct = ReceiveInactive; if (DirectionChangeCount > MaxDirectionChanges) { ArchiveCurrentActiveSession(); DirectionChangeCount = 0; }`).
         - `ArchiveCurrentActiveSession()` (used by `OnReceiveInactive` deadlock break and `RecoverResendableSessionAsync` on `DecryptionErrorReceipt` — archives active session instead of hard-deleting so in-flight packets still decrypt!).
  3. **Single-Blob Storage Proto `ratchet_session_record.proto` & `IRatchetSessionRepository` Keyed by `RelayIdentityId`**:
     - Delete `Protos/skipped_keys.proto`, `Serialization/RatchetSkippedKeysStorageSerializer.cs`, **and `Percolator.Infrastructure.Tests/Serialization/RatchetSkippedKeysStorageSerializerTests.cs`**; add `Protos/ratchet_session_record.proto` and `Serialization/RatchetSessionRecordStorageSerializer.cs` (`REPO-011`):
       ```proto
       syntax = "proto3";
       package percolator.infrastructure;
       option csharp_namespace = "Percolator.Infrastructure.Protos";

       message RatchetSessionRecordProto {
         optional RatchetSessionStateProto current_session = 1;
         repeated RatchetSessionStateProto previous_sessions = 2; // newest-first, max 3
         uint32 tahini_last_act = 3;                              // TahiniLastAct enum
         uint32 tahini_direction_change_count = 4;
       }

       message RatchetSessionStateProto {
         string session_id = 1;
         bytes local_identity_public = 2;
         bytes remote_identity_public = 3;
         bytes root_key = 4;
         uint32 previous_sending_chain_length = 5;
         optional SenderChainProto sender_chain = 6;
         repeated ReceiverChainProto receiver_chains = 7;         // oldest-first, max 5
         bytes initiator_base_key = 8;                            // 32-byte alice_base_key
         uint32 origin = 9;                                       // RatchetSessionOrigin
         optional PendingPreKeyStateProto pending_pre_key = 10;   // populated in INT-REF-04D
       }

       message SenderChainProto {
         optional bytes ratchet_private_key = 1;
         optional bytes ratchet_public_key = 2;
         optional bytes chain_key = 3;
         uint32 next_counter = 4;
       }

       message ReceiverChainProto {
         optional bytes sender_ratchet_public_key = 1;
         optional bytes chain_key = 2;
         uint32 next_counter = 3;
         repeated SkippedMessageKeyProto message_keys = 4;        // oldest-first, max 2000
       }

       message SkippedMessageKeyProto {
         uint32 counter = 1;
         bytes seed = 2;
       }

       message PendingPreKeyStateProto {
         bytes local_identity_key = 1;
         bytes base_key = 2;
         uint32 signed_pre_key_id = 3;
         optional uint32 one_time_pre_key_id = 4;
         uint32 pq_pre_key_id = 5;
         bytes pq_kem_ciphertext = 6;
         int64 established_at_unix_ms = 7;
         uint32 sender_registration_id = 8;
       }
       ```
     - Simplify `VaultRatchetSessionEntity` ([VaultRatchetSessionEntities.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Persistence/Entities/VaultRatchetSessionEntities.cs)) to match `VaultSenderKeyRecordEntity`:
       - Composite primary key `(OwnerIdentityId, OwnerDeviceId, RemotePeerId, RemoteDeviceId, RelayIdentityId)` (`Guid RelayIdentityId`), `byte[] RecordBytes`, `DateTimeOffset UpdatedAtUtc`! (Zeroize `RecordBytes` via `ExecuteUpdateAsync` before `DeleteRecordAsync`!).
     - Update `IRatchetSessionRepository` ([IRatchetSessionRepository.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Application/Ports/IRatchetSessionRepository.cs)) to load/save `DirectRatchetSessionRecord` by `PublicIdentityId relayIdentityId` — signatures: `Task<DirectRatchetSessionRecord?> GetRecordAsync(PublicIdentityId ownerId, DeviceId ownerDeviceId, PublicIdentityId remotePeerId, DeviceId remoteDeviceId, PublicIdentityId relayIdentityId, CancellationToken ct)`, `Task SaveRecordAsync(DirectRatchetSessionRecord record, PublicIdentityId relayIdentityId, CancellationToken ct)`, `Task DeleteRecordAsync(...same key..., CancellationToken ct)`, plus `Task<DirectRatchetSession?> GetActiveSessionAsync(...same key..., CancellationToken ct)` (**decision made**: keep — `GroupKeyDistributionService` needs read-only active-session checks without materializing the record), and update `SqliteRatchetSessionRepository`, `InMemoryRatchetSessionRepository`, and `GroupLifecycleTestDoubles`.
     - Wire `DirectRatchetSessionRecord` + 104-byte `BuildCanonicalAssociatedData` into `PairwiseDeviceEncryptor` (`record.OnSend()`), `HandshakeInitiator` (`record.InstallLocalInitiation(session)`), `HandshakeResponder` (`DecidePeerInitiationPlacement` + `CommitPeerInitiation`), `InboundIngressPipeline.ProcessDirectAsync` (trial-decrypting cloned candidates `[ActiveSession, ..ArchivedSessions]`, calling `OnReceiveActive()` or `OnReceiveInactive(matched)`, suppressing `DecryptionErrorReceipt` on `DUPLICATE_MESSAGE`, and using `record.ArchiveCurrentActiveSession()` in `RecoverResendableSessionAsync`), and `MismatchedDeviceHealer` (`DeleteRecordAsync` on `ExtraDevices`/`StaleDevices`).
  4. **Tests**:
     - `DirectRatchetSessionTests` & `DirectRatchetSessionRecordTests`: (a) out-of-order decrypt across 2+ DH turns (`(E_0, 0) → (E_1, 0) → (E_2, 0) → (E_0, 1)`) after snapshot/proto round-trip; (b) colliding skipped counter `1` across $E_0$ and $E_1$; (c) `Tahini` simultaneous initiation lexicographical `InitiatorBaseKey` tiebreaker converges Alice and Bob to the **same** active session while keeping the losing session in `ArchivedSessions` so in-flight messages decrypt with zero `DecryptionErrorReceipt`s; (d) `Tahini` deadlock breaker archives active session after `> 5` `Send ↔ ReceiveInactive` flips; (e) tampering with `Counter` or `PreviousChainLength` in `RatchetHeader` fails 104-byte AEAD authentication and leaves stored session untouched.
     - `SqliteRatchetSessionRepositoryTests`: single-row atomic persistence keyed by `RelayIdentityId` (`active + 3 archived` + `Tahini` state + zeroization on delete).
- **Verify**:
  - `dotnet build source/Percolator.sln --no-restore --nologo -v q` (`0` errors)
  - `dotnet test source/Percolator.Domain.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Domain.IntegrationTests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Application.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~Ratchet" --verbosity minimal`

---

### `INT-REF-04D` ✅ — Domain, Application & Infrastructure: `libsignal`-Parity `PreKeySignalMessage` Wrapping (`UnacknowledgedPreKeyState` + `SenderRegistrationId`), Post-AEAD PreKey Consumption & Durable PQ Replay Gate
- **Dependencies**: `INT-REF-04C`.
- **Allowed Projects**: `Percolator.Domain`, `Percolator.Application`, `Percolator.Infrastructure`, `Percolator.Domain.Tests`, `Percolator.Application.Tests`, `Percolator.Apps.Chat.Tests`, `Percolator.Infrastructure.Tests`.
- **Signal Reference (`libsignal` `wire.proto` + `session_management.rs`) & Root-Cause Diagnosis**:
  1. **`PreKeySignalMessage` wraps a full `SignalMessage` (`wire.proto:20-29`, `session_management.rs:96-153`)**:
     - In `libsignal`, `PreKeySignalMessage` carries `(registration_id, pre_key_id, signed_pre_key_id, kyber_pre_key_id, kyber_ciphertext, base_key, identity_key)` **and embeds a full `SignalMessage` (`DirectSessionPackageProto`: `RatchetHeader + Ciphertext`) as its inner message**!
     - Every outgoing message (`0, 1, 2, ...`) sent before receiving a valid peer response is encrypted as a standard Double Ratchet `DirectSessionPackageProto` (using the 104-byte canonical `IK_sender || IK_receiver || RatchetHeader` AAD!) and wrapped inside `HandshakeInvitationPackageProto` (`SignalMessageTypePreKey`) using the stored `UnacknowledgedPreKeyState` (`MAX_UNACKNOWLEDGED_SESSION_AGE = 30 days`). No synthetic `message_counter` field on the outer handshake header is needed because the inner `DirectSessionPackageProto.Header` already carries `(RatchetPublicKey, Counter, PreviousChainLength)` natively — exactly like `libsignal`!
  2. **Pre-AEAD OPK/PQOPK destruction & volatile PQ replay filter (`HandshakeResponder.cs:273-283`)**:
     - `libsignal` (`session_management.rs:289-295, 437-509`) reads `OPK`/`PQOPK` **non-destructively** while building a candidate session, AEAD-decrypts the inner `SignalMessage` first, and **only after AEAD succeeds** commits the session, consumes the `OPK`/`PQOPK`, and durably records `(kyber_pre_key_id, signed_pre_key_id, base_key)` in `KyberPreKeyStore::mark_kyber_pre_key_used`.
- **Mechanical Implementation Steps**:
  1. **Align `HandshakeInvitationPackageProto` with `libsignal` `PreKeySignalMessage`** ([session.proto](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Protos/session.proto), [HandshakeHeader.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Domain/Security/ValueObjects/HandshakeHeader.cs), [InboundEnvelope.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Application/Ingress/InboundEnvelope.cs), [ProtobufSessionWirePacker.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Serialization/ProtobufSessionWirePacker.cs), [pending_handshake.proto](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Protos/pending_handshake.proto)):
     - Add `optional uint32 sender_registration_id = 8;` to `HandshakeInvitationPackageProto` (matching `INT-REF-04G` optional-presence convention), required `RegistrationId SenderRegistrationId` to `HandshakeHeader` & `InboundHandshakeEnvelope` (every outgoing handshake has a valid `RegistrationId` from `MailboxTokenTriad` — no magic `0` or nullable sentinel), and `uint32 sender_registration_id = 16;` to `PendingHandshakeEnvelopeProto` — fail-closed reject on deserialize when missing, `0`, or `> RegistrationId.MaxValue` (`!RegistrationId.IsValid`; the DB is dev-only and deleted before use, so no persisted `0` rows exist to accommodate).
     - Populate `EncryptedPayload` (`HandshakeInvitationPackageProto.encrypted_payload`) on **every** handshake with a serialized `DirectSessionPackageProto` (`_wirePacker.PackDirectRatchetMessage(ratchetHeader, aeadCiphertext)`) encrypted with the 104-byte canonical AAD `DirectRatchetSession.BuildCanonicalAssociatedData(ownerPublicKey, remoteBundle.IdentityKey, ratchetHeader)`! *(Note: in PQXDH, `PQPK_B` is already bound via Ed25519 signature verification on `remoteBundle.PqPreKeyPublic` + ML-KEM-1024 FO-transform implicit rejection into `pqSharedSecret -> MasterSecret -> RootKey -> MessageKey`, matching `libsignal`'s `pqxdh.rs` + `SignalMessage` MAC 1:1! When the caller supplies no greeting, `HandshakeInitiator` attaches a minimal `[AppId.SessionGreeting]` control frame instead — greeting-less initiations are unverifiable because X3DH alone proves no `eph_priv` possession (the KEM ciphertext is forgeable with the public key); `libsignal`'s `PreKeySignalMessage` likewise always carries an inner message.)*
  2. **Populate & Wrap `UnacknowledgedPreKeyState` Until Peer Replies**:
     - Define `public sealed record UnacknowledgedPreKeyState(IdentityKey LocalIdentityKey, DhPublicKey BaseKey, SignedPreKeyId SignedPreKeyId, uint? OneTimePreKeyId, PqPreKeyId PqPreKeyId, PqKemCiphertextBytes PqKemCiphertext, DateTimeOffset EstablishedAtUtc, RegistrationId SenderRegistrationId);` (`DirectRatchetSession.MaxUnacknowledgedAge = TimeSpan.FromDays(30)`).
     - In `HandshakeInitiator.InitiateHandshakeAsync` and `PairwiseDeviceEncryptor.EncryptZeroRttPreKeyAsync`: resolve the local device's `RegistrationId` for the relay via `await _relayDirectory.GetMailboxTokensAsync(ownerId, deviceId, relayIdentityId, ct)` (`MailboxTokenTriad.RegistrationId` — fail closed with `MAILBOX_TOKENS_MISSING` if unsuccessful; never silently substitute `RegistrationId(1)` in production — supply tokens in unit-test doubles), call `session.SetPendingPreKey(...)`, and install via `record.InstallLocalInitiation(session)`.
     - In `PairwiseDeviceEncryptor.EncryptForTargetDevicesAsync` (when `record.ActiveSession is { } session`):
       - If `session.PendingPreKey is { } pending`:
         - If `_timeProvider.UtcNow - pending.EstablishedAtUtc > DirectRatchetSession.MaxUnacknowledgedAge`, archive the stale unacknowledged session (`record.ArchiveCurrentActiveSession()`) and fall through to fetch a fresh `PreKeyBundle`.
         - Otherwise call `record.OnSend()`, step `session.StepSendingChain(_cryptoEngine)`, encrypt `job.Payload.Span` into `innerDirectBytes = _wirePacker.PackDirectRatchetMessage(ratchetHeader, ciphertext)` using 104-byte `BuildCanonicalAssociatedData`, save `record`, and wrap `innerDirectBytes` in `_wirePacker.PackHandshakeMessage(new HandshakeHeader(pending.LocalIdentityKey, pending.BaseKey, pending.SignedPreKeyId, pending.OneTimePreKeyId, pending.PqPreKeyId, pending.PqKemCiphertext, pending.SenderRegistrationId), innerDirectBytes)`!
  3. **Same-`BaseKey` Dedup, Non-Destructive PreKey Read & Post-AEAD PreKey Commit in `HandshakeResponder`**:
     - Extend `IPrivatePreKeyStore` ([IPrivatePreKeyStore.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Domain/Identities/Ports/IPrivatePreKeyStore.cs)), `SqlitePrivatePreKeyStore`, and both `InMemoryPrivatePreKeyStore` test doubles with:
       - `Task<EphemeralPrivateKey?> GetOneTimePreKeyPrivateAsync(PublicIdentityId ownerId, DeviceId deviceId, uint keyId, CancellationToken cancellationToken = default);` (non-destructive read; returns owned clone if unconsumed).
       - `Task<StoredPqPreKey?> GetPqOneTimePreKeyAsync(PublicIdentityId ownerId, DeviceId deviceId, PqPreKeyId keyId, CancellationToken cancellationToken = default);` (non-destructive read; returns owned clone if unconsumed).
       - `Task<bool> TryRecordPreKeyHandshakeUsedAsync(PublicIdentityId ownerId, DeviceId deviceId, PqPreKeyId pqPreKeyId, SignedPreKeyId signedPreKeyId, DhPublicKey initiatorBaseKey, DateTimeOffset usedAtUtc, CancellationToken cancellationToken = default);` backed by `VaultUsedPreKeyBaseKeyEntity` (`vault_used_prekey_base_keys`, PK `(OwnerIdentityId, DeviceId, PqPreKeyId, SignedPreKeyId, BaseKey)` in `VaultKeyEntities.cs` & `PercolatorDbContext.cs`, matching `libsignal` `KyberPreKeyStore::mark_kyber_pre_key_used`).
     - In `HandshakeResponder.ReceiveInvitationAsync` & `ProcessActiveInvitationAsync`:
       - **Delete the early `_replayFilter` check** in `ReceiveInvitationAsync` (line ~95) entirely: retransmitted stranger invites safely hit the idempotent quarantine save, and follow-up `PreKey` messages must reach the record lookup. On the Case-2 fresh-initiation branch, `_replayFilter.TryRecordAndValidate` runs **post-AEAD, scoped to `OneTimePreKeyId == null`** — OPK-carrying invites are already single-use via atomic consumption + the durable gate, and recording a volatile `(sender, base-key)` slot *before* AEAD would burn the legitimate retry path after a corrupted first delivery (the initiator re-wraps with the same `BaseKey` for up to 30 days). Unacknowledged follow-up `PreKey` messages (`Counter = 1, 2, ...`) sharing the **same `SenderEphemeralKey`** (`BaseKey`) on a `Remote` session are **not** rejected as replays — while fresh-base-key replays are still caught before any session commit.
       - **Case 1 (Existing session found in `record` by `InitiatorBaseKey`)**:
         - If `matched.Session.Origin is RatchetSessionOrigin.LocalNew or RatchetSessionOrigin.LocalAcked`, reject fail-closed with `INVALID_PREKEY_SESSION_ORIGIN` (`tahini::may_match_retransmitted_initiation`).
         - Verify `matched.Session.RemoteIdentityKey` matches `envelope.SenderIdentityKey` (`IDENTITY_KEY_MISMATCH` on mismatch).
         - Do **not** run X3DH and do **not** touch `IPrivatePreKeyStore`! Unpack `envelope.EncryptedPayload` via `_wirePacker.UnpackDirectRatchetMessage(...)`, clone `matched.Session`, derive key via `ConsumeReceivingKey(inner.Header.EphemeralPublicKey, inner.Header.Counter, _cryptoEngine)` (returning `DUPLICATE_MESSAGE` quietly on duplicate), decrypt AEAD with 104-byte `BuildCanonicalAssociatedData`, update `record` (`OnReceiveActive()` or `OnReceiveInactive(...)`), `SaveRecordAsync`, record `envelope.SenderRegistrationId` (required — already validated non-zero at unwrap/deserialize) in `IPeerDeviceRegistrationStore`, and dispatch plaintext!
       - **Case 2 (Fresh `InitiatorBaseKey`)**:
         - Reject `envelope.EncryptedPayload.Length == 0` fail-closed with `HANDSHAKE_PAYLOAD_REQUIRED` before any pre-key work (see Step 1 — greeting-less initiations are unverifiable).
         - Read `signedPreKeyPriv`, `oneTimeKeyPriv` (`GetOneTimePreKeyPrivateAsync`), and `storedPqKey` (`GetPqOneTimePreKeyAsync ?? GetPqSignedPreKeyAsync`) **non-destructively**.
         - Run `X3dhAgreement.Receive(...)`, build candidate `DirectRatchetSession`, unpack inner `DirectSessionPackageProto`, call `session.ConsumeReceivingKey(inner.Header.EphemeralPublicKey, inner.Header.Counter, _cryptoEngine)` (so even if `PreKey` message `1` arrives before `PreKey` message `0`, key `0` is cached in `receiver_chains[0]` and decrypts when `0` arrives later!), and verify 104-byte AEAD (`CryptographicException` only → `HANDSHAKE_DECRYPT_FAILED` — **zero pre-keys consumed, zero session saved**)!
         - Only **after** AEAD succeeds (inside `pairwiseLockId`): when `OneTimePreKeyId == null` run `_replayFilter.TryRecordAndValidate` (see above), then `TryRecordPreKeyHandshakeUsedAsync(...)` (if `false`, return `HANDSHAKE_REPLAY_DETECTED`), consume `TryConsumeOneTimePreKeyPrivateAsync` and `TryConsumePqOneTimePreKeyAsync` (when `!storedPqKey.IsLastResort`) — a `null` return from either consume (concurrent handshake claimed the key between read and commit) **fails closed** with `PREKEY_ALREADY_CONSUMED` rather than committing a session on a spent pre-key — place via `record.DecidePeerInitiationPlacement` + `record.CommitPeerInitiation`, `SaveRecordAsync`, and upsert `SenderRegistrationId` (required — already validated `IsValid` at unwrap/deserialize) into `IPeerDeviceRegistrationStore` so Bob's first reply never hits an avoidable `StaleDevices` round-trip!
     - **Clean-break note (no backcompat)**: the responder's greeting-only `ConsumeReceivingKey(envelope.SenderEphemeralKey, 0)` + `HandshakeInitiator.BuildAssociatedData` AEAD path is deleted — `BuildAssociatedData` is removed from `HandshakeInitiator` so the canonical 104-byte AAD is the only convention. Pre-04D quarantined `vault_pending_handshakes` rows carrying old-format `EncryptedPayload` are **not migrated** (dev-only DB, deleted before use per the branch's no-backcompat rule).
  4. **Tests**:
     - `HandshakeServiceTests`: (a) corrupted AEAD ciphertext leaves EC `OPK` and `PQOPK` unconsumed in `IPrivatePreKeyStore`; (b) Alice sends 3 messages (`Counter = 0, 1, 2`) before Bob replies — all 3 are `PreKey`-wrapped, and Bob decrypts all 3 even if `Counter = 1` arrives before `Counter = 0`, burning only 1 OPK/PQOPK; once Bob replies, Alice clears `PendingPreKey` and sends standard `Whisper`; (c) durable `TryRecordPreKeyHandshakeUsedAsync` blocks last-resort `PQSPK` replay even after clearing in-memory `MemoryHandshakeReplayFilter`; (d) a greeting-less (`EncryptedPayload.Length == 0`) fresh initiation is rejected `HANDSHAKE_PAYLOAD_REQUIRED` with zero pre-keys consumed and no session committed; (e) `InitiateHandshakeAsync` with no caller greeting still emits an `EncryptedPayload` that unpacks as a `DirectSessionPackageProto`.
- **Verify**:
  - `dotnet build source/Percolator.sln --no-restore --nologo -v q` (`0` errors)
  - `dotnet test source/Percolator.Domain.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Application.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~PrivatePreKey|FullyQualifiedName~RatchetSession|FullyQualifiedName~SessionWirePacker" --verbosity minimal`

---

### `INT-REF-04E` ✅ — Domain, Application & Infrastructure: `RelayIdentityId`- & Device-Scoped Pending Ingress Spool (`ops_pending_ingress`), Bounded Quarantined Handshakes (`vault_pending_handshakes`) & `vault_auth_credentials` (DONE)
- **Dependencies**: `INT-REF-04B`.
- **Allowed Projects**: `Percolator.Domain`, `Percolator.Application`, `Percolator.Apps.Chat`, `Percolator.Infrastructure`, `Percolator.Simulator`, `Percolator.Application.Tests`, `Percolator.Apps.Chat.Tests`, `Percolator.Infrastructure.Tests`.
- **Schema note (no backcompat)**: dev-only greenfield — the vault DB file is deleted before use, so `SqliteDatabaseMigrator` needs **no** drop/recreate or `ALTER` work for these PK/index changes; `GenerateCreateScript` handles fresh schema.
- **Root-Cause Diagnosis**:
  1. **`ops_pending_ingress` omits `RelayIdentityId` and `RecipientDeviceId`** ([OpsEntities.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Persistence/Entities/OpsEntities.cs#L34-L47), [MailboxDrainService.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Application/Delivery/MailboxDrainService.cs)):
     - Dedup index `(OwnerIdentityId, QueueId)` collides across relays, `ToRecord` hardcodes `DeviceId.Primary`, and `ReplayPendingAsync(target)` loads spooled rows from **`RelayB`** during **`RelayA`**'s reconnect — unwrapping `RelayB`'s envelopes against `RelayA`'s `RelaySigningPublicKey`, getting `CORRUPTED_ENVELOPE`, and **permanently deleting `RelayB`'s spooled messages**!
  2. **`vault_pending_handshakes` PK `(RecipientIdentityId, SenderIdentityId)` overwrites across relays and devices**:
     - If stranger `SenderId` sends a contact request from `Device 1` and `Device 2` (or via `RelayA` and `RelayB`), the second overwrites the first; without a per-sender device cap, an unapproved sender could also flood device IDs.
  3. **`vault_auth_credentials` (`IAuthCredentialStore`) keys by mutable `RelayEndpoint` string** ([SqliteAuthCredentialStore.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Persistence/Repositories/SqliteAuthCredentialStore.cs)):
     - `AuthCredentialWithPni` is issued by a relay's cryptographic `ServerSecretParams` (bound 1:1 to `RelayIdentityId`), not its mutable IP/port URL!
- **Mechanical Implementation Steps**:
  1. **Scope `IPendingIngressStore` & `OpsPendingIngressEnvelopeEntity` by `(OwnerIdentityId, RelayIdentityId, RecipientDeviceId)`**:
     - Update `IPendingIngressStore` ([IPendingIngressStore.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Domain/Delivery/Ports/IPendingIngressStore.cs)):
       - `Task<PendingIngressRecord> UpsertAsync(PublicIdentityId ownerId, PublicIdentityId relayIdentityId, DeviceId recipientDeviceId, QueuedMailboxEnvelope envelope, CancellationToken ct = default);`
       - `Task<IReadOnlyList<PendingIngressRecord>> ListByTargetAsync(PublicIdentityId ownerId, PublicIdentityId relayIdentityId, DeviceId recipientDeviceId, CancellationToken ct = default);` (replaces `ListByOwnerAsync`).
       - `Task DeleteAsync(PublicIdentityId ownerId, PublicIdentityId relayIdentityId, MailboxQueueId queueId, CancellationToken ct = default);`
       - `Task RecordTransientFailureAsync(PublicIdentityId ownerId, PublicIdentityId relayIdentityId, MailboxQueueId queueId, DomainError error, CancellationToken ct = default);`
     - On `OpsPendingIngressEnvelopeEntity` & `PercolatorDbContext`: add `public Guid RelayIdentityId { get; set; }` and `public uint RecipientDeviceId { get; set; } = 1u;`; set `ix_ops_pending_ingress_dedup` to `.HasIndex(e => new { e.OwnerIdentityId, e.RelayIdentityId, e.QueueId }).IsUnique()` and `ix_ops_pending_ingress_owner_order` to `.HasIndex(e => new { e.OwnerIdentityId, e.RelayIdentityId, e.RecipientDeviceId, e.SequenceNumber })`.
     - Update `SqlitePendingIngressStore` (`ToRecord` restores `new DeviceId(entity.RecipientDeviceId)`), `MailboxDrainService` (pass `target.RelayIdentityId` on every call; `RecipientDeviceId` = **`session.LocalDeviceId`** in `ReceiveAsync` — the live stream that delivered the envelope — and **`_localDeviceContext.LocalDeviceId`** in `ReplayPendingAsync` — existing injected field at lines ~30/107, verified), `SimulatedPersonaHost.cs` (`ListByTargetAsync(PublicIdentityId, HomeRelay.RelayIdentityId, localDeviceContext.LocalDeviceId, ct)` — resolve `ILocalDeviceContext` from the same scope), and test doubles in `DrainSchedulerTests.cs` & `MailboxDrainServiceTests.cs`.
  2. **Scope `IPendingHandshakeRepository` & `VaultPendingHandshakeEntity` by `(RecipientIdentityId, RelayIdentityId, SenderIdentityId, SenderDeviceId)` with Bounded Cap (`MaxDevicesPerSender = 5`)**:
     - On `VaultPendingHandshakeEntity` & `PercolatorDbContext`: add `public Guid RelayIdentityId { get; set; }` and `public uint SenderDeviceId { get; set; } = 1u;`; set PK `entity.HasKey(e => new { e.RecipientIdentityId, e.RelayIdentityId, e.SenderIdentityId, e.SenderDeviceId })`. *(Already done: `bytes relay_identity_id = 17;` exists on `PendingHandshakeEnvelopeProto` and `PendingHandshakeEnvelopeSerializer` already requires + writes `envelope.RelayIdentityId` — no proto change needed.)*
     - `SavePendingHandshakeAsync` signature is **unchanged** — `(recipientId, senderId, envelope, ct)`; `envelope.RelayIdentityId` (required by the serializer, `PublicIdentityId?`) and `envelope.SenderDeviceId` already carry the new PK components. Repositories read them off the envelope; treat a missing `RelayIdentityId` as a serialization-fail (the serializer already throws `InvalidDataException`).
     - Enforce `public const int MaxPendingHandshakesPerSender = 5;` **declared on `IPendingHandshakeRepository`** (matching Signal's linked-device limit) in `SqlitePendingHandshakeRepository.SavePendingHandshakeAsync` and `InMemoryPendingHandshakeRepository`: when inserting a new `(RecipientIdentityId, RelayIdentityId, SenderIdentityId, SenderDeviceId)` row and existing rows for `(RecipientIdentityId, SenderIdentityId)` **across all relays** already equal `5`, evict (zeroize `EnvelopePayload` + delete) the oldest row by `CreatedAtUtc` so an unapproved stranger can never store unbounded blobs!
     - **Replace** `GetPendingHandshakeAsync` / `DeletePendingHandshakeAsync` (singular) with `Task<IReadOnlyList<InboundHandshakeEnvelope>> GetPendingHandshakesAsync(recipientId, senderId, ct)` (returns rows in `CreatedAtUtc` order) + `Task DeletePendingHandshakesAsync(recipientId, senderId, ct)` (zeroizing `EnvelopePayload` via `ExecuteUpdateAsync` before removal) on `IPendingHandshakeRepository` — no duplicate API; update all call sites (`HandshakeResponder` ×2, `InboundConnectionWorkflow` ×2, `InMemoryPendingHandshakeRepository`, tests). Update `HandshakeResponder.CompletePendingHandshakeAsync` to iterate `GetPendingHandshakesAsync` results in `CreatedAtUtc` order, process each stored envelope, then `DeletePendingHandshakesAsync` when all succeed (mirror singular semantics: any failure returns the first error and retains all rows); `InboundConnectionWorkflow.AcceptRequestAsync` proceeds with the existing `null`-capability path when `_routingRepo` has no UAK yet (verified: `GetByPeerIdAsync → null` already hits the `MISSING_RELAY_ENDPOINT` branch — no new branch needed).
  3. **Key `IAuthCredentialStore` & `VaultAuthCredentialEntity` by `PublicIdentityId RelayIdentityId`**:
     - Change `RelayEndpoint endpoint` to `PublicIdentityId relayIdentityId` on `IAuthCredentialStore.GetAsync` / `SaveAsync`, `VaultAuthCredentialEntity` (`Guid RelayIdentityId`, PK `(RelayIdentityId, OwnerIdentityId, RedemptionTimeEpochSeconds)`), `SqliteAuthCredentialStore`, and the two `AcquireAuthCredentialAsync` call sites in `GroupLifecycleService` / `GroupStateSynchronizer` — each already calls `_relayDirectory.ListAsync` and matches `entry.Endpoint == endpoint`; capture the matched `RelayDirectoryEntry` (`FirstOrDefault` instead of `Any`) and use its `RelayIdentityId` for the store calls — and test doubles. *(No `IRelayDirectory` API addition needed; `GroupSendEndorsementCoordinator` does not touch the store.)*
  4. **Tests**:
     - `SqlitePendingIngressStoreTests` & `MailboxDrainServiceTests`: colliding `QueueId`s across `RelayA` and `RelayB` both persist, and `ReplayPendingAsync(targetRelayA)` leaves `RelayB`'s spooled envelopes untouched.
     - `SqlitePendingHandshakeRepositoryTests` & `HandshakeServiceTests`: multi-device `(Device 1, Device 2)` quarantined handshakes both complete on `AcceptRequestAsync`, and a 6th distinct device ID from the same unapproved sender evicts the oldest row (`<= 5` rows retained).
     - `SqliteAuthCredentialStoreTests`: cached zkgroup auth credentials survive a relay endpoint port/IP update because lookup is keyed by `RelayIdentityId`.
- **Verify**:
  - `dotnet build source/Percolator.sln --no-restore --nologo -v q` (`0` errors)
  - `dotnet test source/Percolator.Application.Tests --no-restore --filter "FullyQualifiedName~MailboxDrain|FullyQualifiedName~DrainScheduler|FullyQualifiedName~Handshake|FullyQualifiedName~InboundConnection" --verbosity minimal`
  - `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~PendingIngress|FullyQualifiedName~PendingHandshake|FullyQualifiedName~AuthCredential" --verbosity minimal`

---

### `INT-REF-04F` ✅ — PluginSdk, Application, Apps.Chat & Infrastructure: Multi-Persona Vault Isolation & `RelayIdentityId` Normalization on `peer_mailbox_routing` & `peer_device_registrations` (Retire Global `peer_identity_keys`) (DONE)
- **Dependencies**: `INT-REF-04D`, `INT-REF-04E`.
- **Allowed Projects**: `Percolator.PluginSdk`, `Percolator.Application`, `Percolator.Apps.Chat`, `Percolator.Infrastructure`, `Percolator.Simulator`, `Percolator.Application.Tests`, `Percolator.Apps.Chat.Tests`, `Percolator.Infrastructure.Tests`, `Percolator.ApplicationIntegrationTests`.
- **Privacy & Signal-Parity Diagnosis (Eliminating Cross-Persona Vault Leakage & URL Keying)**:
  - Signal runs one account per client database; Percolator hosts **multiple independent personas inside one SQLite vault** with the explicit privacy guarantee that personas on different relays cannot be linked.
  - Currently three tables in [PercolatorDbContext.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Persistence/PercolatorDbContext.cs) violate multi-persona isolation by omitting `OwnerIdentityId` (and key by mutable `RelayEndpoint` strings):
    1. `peer_mailbox_routing` (`PK = (PeerId, RelayEndpoint)`): if Persona A receives Bob's `ProfileCapability` (`DeliveryToken` / UAK), Persona B (who has **never** met Bob!) queries `_routingRepo` and sends unauthenticated UAK traffic to Bob using Persona A's capability — **leaking cross-persona knowledge directly onto the network**!
    2. `PeerDeviceRegistrations` (`PK = (PeerIdentityId, RelayEndpoint, DeviceId)`): shares learned device-set maps across local personas and orphans them on relay port/host edits.
    3. `peer_identity_keys` (`PK = (PeerIdentityId)` on `IPeerDeviceRegistrationStore`): global non-owner-scoped identity-key table superseded by owner-scoped `peer_identity_key_pins` (`IPeerIdentityKeyPinStore`, `PK = (OwnerIdentityId, PeerIdentityId)`).
- **Mechanical Implementation Steps**:
  1. **Owner- & `RelayIdentityId`-Scope `PeerMailboxRoutingCapability` & `IPeerMailboxRoutingRepository`** ([IProfilePorts.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.PluginSdk/Profiles/IProfilePorts.cs), [PeerProfileEntities.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Persistence/Entities/PeerProfileEntities.cs), [SqlitePeerMailboxRoutingRepository.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Persistence/Repositories/SqlitePeerMailboxRoutingRepository.cs)):
     - Update `PeerMailboxRoutingCapability` in `IProfilePorts.cs`:
       `public sealed record PeerMailboxRoutingCapability(PublicIdentityId LocalOwnerIdentityId, PublicIdentityId PeerIdentityId, PublicIdentityId RelayIdentityId, DeliveryToken DeliveryToken, RelayEndpoint RelayEndpoint, DateTimeOffset LastObservedAtUtc = default, DateTimeOffset? LastSuccessAtUtc = null, DateTimeOffset? BackpressureCooldownUntilUtc = null);` (`RelayIdentityId` is the canonical key; `RelayEndpoint` is kept as a non-key dial hint updated whenever `RelayDirectoryEntry.Endpoint` changes).
     - `IPeerMailboxRoutingRepository` signature changes (verbatim): `SaveAsync(PeerMailboxRoutingCapability capability, CancellationToken ct)` unchanged (capability now carries `LocalOwnerIdentityId` + `RelayIdentityId`); `GetByPeerIdAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, CancellationToken ct)`; `GetRoutesForPeerAsync(localOwnerId, peerId, ct)`; `GetBestRouteAsync(localOwnerId, peerId, DateTimeOffset nowUtc, ct)`; `GetRouteForExchangeAsync(localOwnerId, peerId, PublicIdentityId relayIdentityId, nowUtc, ct)`; `RecordBackpressureAsync(localOwnerId, peerId, relayIdentityId, TimeSpan retryAfter, nowUtc, ct)`; `RecordSuccessAsync(localOwnerId, peerId, relayIdentityId, nowUtc, ct)`.
     - On `PeerMailboxRoutingEntity` & `PercolatorDbContext`: add `public Guid OwnerIdentityId { get; set; }` and `public Guid RelayIdentityId { get; set; }`, set PK `entity.HasKey(e => new { e.OwnerIdentityId, e.PeerId, e.RelayIdentityId })`, and index `(OwnerIdentityId, PeerId, LastObservedAtUtc)`.
     - Thread `localOwnerId` and `relayIdentityId` through `IRoutingCoordinator.ResolveRouteAsync`, `ChatPayloadHandler.HandleProfileCapabilityAsync`, `InboundConnectionWorkflow`, `OutboundConnectionWorkflow`, `PairwisePayloadSender`, `PairwiseDeviceEncryptor`, `MismatchedDeviceHealer`, `HandshakeInitiator`, `InboundIngressPipeline`, `PeerConnectionService`, `PreKeyBundleProviderAdapter`, `GrpcDecryptionErrorReceiptSender`, `SimulatedPersonaHost`, and test doubles.
     - **Confirmed decisions**: `IRoutingCoordinator.ResolveRouteAsync` new signature is `ResolveRouteAsync(PublicIdentityId localOwnerId, PublicIdentityId targetPeerId, PublicIdentityId? relayIdentityId = null, CancellationToken ct = default)` (the `RelayEndpoint?` param is replaced by `PublicIdentityId?`; `ResolvedDeliveryRoute` is unchanged — `HandshakeInitiator` builds its own `DeliveryRoute`). `GetRouteForExchangeAsync` stays a default interface method filtering `r.RelayIdentityId == relayIdentityId`; `GetByPeerIdAsync` stays a regular member. Drop `PeerMailboxRoutingEntity.RoutingToken` (dev-only greenfield DB). In `ChatPayloadHandler`, resolve the capability's `RelayIdentityId` by matching `sourceEndpoint` through `_relayDirectory` (same pattern already in the file) and **skip `SaveAsync` fail-closed** when no linked relay matches (`InboundPayloadContext` has no `RelayIdentityId`). Also thread owner+relay through `OutboxWorker` (`GetDeviceMapAsync`/`RemoveAsync` at ~220/223 — `job.OwnerIdentityId` + `job.Route.RelayIdentityId` are in scope) and `TransportDispatcher` `GetDeviceMapAsync` calls (252/513). `OutboundConnectionWorkflow`, `PeerConnectionService`, `OutboundEgressPipeline`, `SimulatedPersonaHost`, `TestPersonaNode`, and `DesktopPeerConnectionService` only inject/resolve `IPeerMailboxRoutingRepository` without calling it — **leave the dead deps and the dual `RoutingCoordinator` registration untouched** (no code changes needed there).
  2. **Owner- & `RelayIdentityId`-Scope `IPeerDeviceRegistrationStore` & Retire Global `peer_identity_keys`** ([IPeerDeviceRegistrationStore.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Application/Ports/IPeerDeviceRegistrationStore.cs), [RelayEntities.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Persistence/Entities/RelayEntities.cs), [SqlitePeerDeviceRegistrationStore.cs](file:///c:/Users/squir/source/repos/percolator/int-ref-04/source/Percolator.Infrastructure/Persistence/Repositories/SqlitePeerDeviceRegistrationStore.cs)):
     - `IPeerDeviceRegistrationStore` signature changes (verbatim): `UpsertAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, PublicIdentityId relayIdentityId, DeviceId deviceId, RegistrationId registrationId, CancellationToken ct)`; `GetDeviceMapAsync(localOwnerId, peerId, relayIdentityId, ct)` → `IReadOnlyDictionary<DeviceId, RegistrationId>`; `RemoveAsync(localOwnerId, peerId, relayIdentityId, deviceId, ct)` (drop `RelayEndpoint` from all three).
     - **Delete** `UpsertIdentityKeyAsync` and `GetIdentityKeyAsync` from `IPeerDeviceRegistrationStore`, and delete `PeerIdentityKeyEntity` / `DbSet<PeerIdentityKeyEntity> PeerIdentityKeys` (`peer_identity_keys`) from `RelayEntities.cs` & `PercolatorDbContext.cs`.
     - Rename table `"PeerDeviceRegistrations"` to snake_case `"peer_device_registrations"` with PK `(OwnerIdentityId, PeerIdentityId, RelayIdentityId, DeviceId)` — `PeerDeviceRegistrationEntity` gains `Guid OwnerIdentityId` + `Guid RelayIdentityId` and drops the `RelayEndpoint` column (no caller supplies an endpoint anymore).
     - Change `IPeerIdentityKeyPinStore` registration in `InfrastructureServiceCollectionExtensions` from `AddScoped` to `AddSingleton<IPeerIdentityKeyPinStore, SqlitePeerIdentityKeyPinStore>()` (`REPO-001` compliant — verified: `SqlitePeerIdentityKeyPinStore` already injects `IDbContextFactory<PercolatorDbContext>`) and replace every remaining `_deviceStore.GetIdentityKeyAsync` / `UpsertIdentityKeyAsync` call (`TransportDispatcher`, `GrpcDecryptionErrorReceiptSender`, `PairwiseSessionEstablishment`, `HandshakeInitiator`, `HandshakeResponder`, `InboundIngressPipeline`, `PairwiseDeviceEncryptor`, `MismatchedDeviceHealer`, `GroupKeyDistributionService`) with owner-scoped `IPeerIdentityKeyPinStore` — `GetPinnedKeyAsync(localOwnerId, peerId, ct)` for reads, `VerifyOrPinAsync(localOwnerId, peerId, observedKey, observedAtUtc, ct)` for learned keys (verified API names). **Fail closed on `IdentityPinOutcome.KeyMismatch`** at every learned-key site (return `DomainResult.Failure(new DomainError("IDENTITY_KEY_MISMATCH", ...))` — silently ignoring a mismatch defeats TOFU pinning). `TransportDispatcher` does not currently inject `IPeerIdentityKeyPinStore` — add it as a constructor dependency for `ResolveRecipientIdentityKeyAsync`. Also add a `relayIdentityId` parameter to the `PairwiseSessionEstablishment.ResolveRecipientDevicesAsync` overload that takes `IPeerDeviceRegistrationStore` (sole caller `GroupKeyDistributionService` has the value in scope).
  3. **Tests**:
     - `SqlitePeerMailboxRoutingRepositoryTests` & `SqlitePeerDeviceRegistrationStoreTests`: verify Persona A saving a `DeliveryToken` (UAK) and `RegistrationId` for `Bob` on `Relay1` returns `null` / empty map when queried by Persona B in the same SQLite database (`zero` cross-persona leakage), and survives a `RelayEndpoint` port update because the PK uses `RelayIdentityId`.
     - Run all 4 E2E journeys in `Percolator.ApplicationIntegrationTests` to confirm multi-persona + multi-relay + multi-device flows pass end-to-end.
- **Verify**:
  - `dotnet build source/Percolator.sln --no-restore --nologo -v q` (`0` errors)
  - `dotnet test source/Percolator.Application.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Infrastructure.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.ApplicationIntegrationTests --no-restore --verbosity minimal` (all tests passing)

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

---

### `INT-REF-03` ⬜ — Full-Solution Verification & QMS Hygiene Gate
- **Dependencies**: `INT-FIX-06`, `INT-REF-04A`, `INT-REF-04B`, `INT-REF-04C`, `INT-REF-04D`, `INT-REF-04E`, `INT-REF-04F`, `INT-REF-04G`.
- Run `dotnet build source/Percolator.sln --no-restore --nologo -v q` (`0` warnings-as-errors, `0` compile errors).
- Run `dotnet test source/Percolator.sln --no-restore --verbosity minimal` (`0` failed tests, `0` skipped tests; `Percolator.ApplicationIntegrationTests` executes all E2E journeys cleanly).
- Run `source/.gemini/skills/qms-implementation-review-cycle/scripts/validate-qms-compliance.ps1`.

---

### `INT-REF-04G` ⬜ — Infrastructure, Application & Apps.Chat: Proto3 `optional` Presence Audit & Required-Field Validation on All Wire & Storage Protos (Forward/Backward Compatibility)
- **Dependencies**: `INT-REF-04F` (scheduled last in the `04` series so this audit sweeps the final field set after all in-flight `.proto` edits in `INT-REF-04B`..`04F` land).
- **Allowed Projects**: `Percolator.Infrastructure`, `Percolator.Application`, `Percolator.Apps.Chat`, `Percolator.Infrastructure.Tests`, `Percolator.Application.Tests`, `Percolator.Apps.Chat.Tests`.
- **Design Rationale**:
  - Proto3 removed `required`: every field is wire-optional, and scalar fields declared without the `optional` keyword have **no presence tracking** — a missing field is indistinguishable from an explicit `0` / `""` / empty `bytes`. Declaring `optional` on every field that can legitimately be absent gives `HasXxx` presence so (a) old binaries reading new payloads and new binaries reading old payloads behave deterministically (protobuf's recommended forward/backward-compatibility posture), and (b) semantically-required fields can be *validated* (`!HasXxx` / empty → fail-closed `DomainError`) instead of silently defaulting to a dangerous sentinel (e.g. `device_id = 0` meaning "relay default device" vs "unset").
  - Compatibility invariants to enforce while editing: field numbers are forever — never renumber or retype a field; a removed field's number must be added to `reserved`; changes are strictly additive; every enum keeps a `= 0` `*_UNSPECIFIED` first value.
- **Proto candidates to audit** (non-exhaustive — the change sweeps **every** file under `Percolator.Infrastructure/Protos/`; test-only `TofuTlsGrpcTest/Protos/PingPong.proto` is out of scope):
  1. **`session.proto`** (wire — sealed-sender plaintext): `HandshakeInvitationPackageProto` (`signed_prekey_id`, `pq_prekey_id`, `pq_kem_ciphertext`, `encrypted_payload`, and `sender_registration_id` from `INT-REF-04D` → `optional` presence); `DirectSessionPackageProto` / `RatchetHeaderProto` (all fields semantically required → ingress length/presence checks); `GroupSessionPackageProto.author_signature`; `DecryptionErrorReceiptProto` (`content_hint`, `channel_id`).
  2. **`chat.proto`** (wire — `ProtobufPayloadSerializer` app payloads): `ChatMessageProto` (`reply_context`, `link_preview` — message fields already presence-tracked; `edited_at_unix_ms` already `optional`), `MediaAttachmentProto.out_of_band_reference`, `GroupInvitationProto.relay_signing_public_key` + `PeerInvitationProto.relay_signing_public_key` (required post-`INT-REF-04B` → ingress non-empty 32-byte check), `PeerIntroductionConsentResponseProto` (`invitation`, `decline_reason`), `ProfileCapabilityProto` (`author_public_key_bytes`, `source_endpoint`, `source_type`), `MessageTombstoneProto` / `ReadReceiptProto` / `DeliveryReceiptProto` (`channel_id` / `target_payload_id` required → empty-check on ingress).
  3. **`authenticated_relay.proto`** (relay RPC surface): `RegisterMailboxRequest.existing_drain_token` (comment says "optional" but field is **not** declared `optional`), `FetchPreKeyBundleRequestProto.target_device_id` (wire-zero sentinel for "default device" → `optional` for explicit presence), `PreKeyBundleProto` / `FetchPreKeyBundleResponseProto` (`one_time_prekey*` already `optional`; `pq_*` required post-PQXDH → length checks), `GetRelayIdentityResponse` (`relay_signing_public_key`, `pop_signature` required → 32/64-byte checks), `IssueAuthCredentialResponse`.
  4. **`unauthenticated_delivery.proto`**: `EnqueueMailboxRequestProto` (`ephemeral`, `urgent`, `envelope_type` → `optional` so absent ≠ explicit-false), `BlindBlobChunkProto.upload_token` (required only on the first chunk → `optional` + position-aware check), `ProfileUploadRequestProto.upload_token`, `FetchPreKeyBundleAnonymousRequestProto.device_id` (same zero-sentinel problem).
  5. **`anonymous_group.proto`**: `CommitRosterMutationRequest` (`target_uuid_ciphertext`, `role`, `encrypted_field` are required *per `mutation_action`* → `optional` + per-action ingress validation), `GenesisPendingMemberProto.role`, `FetchGroupStateResponse` roster fields.
  6. **`group_wire.proto`**: `GroupChangeActions` — replace the hand-rolled `has_new_role` bool + `new_role` pair with `optional int32 new_role` (proto-native presence); `target_uuid_ciphertext` → `optional`.
  7. **`file_transfer.proto`**: `FileTransferOfferProto.relay_rendezvous` (absent on direct-only offers) & `sender_cert_sha256` (required → 32-byte check), `FileTransferAcceptProto.resumption_bitfield`, `FileTransferIceSignalProto` (`target_peer_id` commented "Optional" but not declared; `candidate_mid` / `pipe_token` / `pipe_endpoint_uri` required only when `kind = PipeRendezvous`), `ManifestBlobDescriptorProto` fields.
  8. **`file_transfer_tracker.proto`**: `SwarmAnnounceResponseProto` (`stun_host` / `stun_port` — absent when the relay has no STUN), `PipeChunkProto.relay_transfer_credential` (required on first chunk only).
  9. **`profile.proto`** (wire): `ProfileMetadataPayloadProto` (`status_bio`, `avatar_bytes`, `avatar_reference` → `optional`, matching the storage-side `PeerProfileMetadataProto` precedent in `peer_profile.proto`), `BlobReferenceProto` (`relay_endpoint_uri`, `blur_hash`, `inline_thumbnail`, `waveform`, `width`, `height`, `duration_seconds` — all already `optional` in the storage twin).
  10. **Storage protos** (`pending_handshake.proto`, `peer_invitation_storage.proto`, `outbox_cache.proto`, `skipped_keys.proto` (superseded by `ratchet_session_record.proto` in `INT-REF-04C`), `peer_profile.proto`, `DatabaseHeader.proto`): `DatabaseHeader` `duress_slot_*` fields (legitimately absent when duress is unconfigured → `optional`); `PendingHandshakeEnvelopeProto` / `PeerInvitationStorageProto` non-optional crypto fields get ingress length checks in their serializers; same rule everywhere — every legitimately-absent field declared `optional`, every semantically-required field validated at the boundary.
- **Ingress pathways — required fields validated BEFORE parse/map** (fail-closed `DomainError` / `InvalidDataException` / `INVALID_ARGUMENT`; never silent zero-defaults):
  - gRPC request ingress: `AuthenticatedRelayEndpoint`, `UnauthenticatedDeliveryEndpoint`, `AnonymousGroupRelayEndpoint`, `ExchangeSwarmTrackerEndpoint`, `ExchangeTransferPipeEndpoint` — per-request guards (token/identity/ciphertext lengths, `challenge_nonce.Length == 32`, per-`mutation_action` field presence) before touching domain logic.
  - Sealed-sender inner ingress: `SealedEnvelopeUnwrapper` → `TransportDispatcher` / `MailboxDrainService` → `ProtobufSessionWirePacker` (`HandshakeInvitationPackageProto` & `DirectSessionPackageProto` presence/length checks before X3DH/ratchet key consumption), `ProtobufPayloadSerializer` (presence checks before DTO mapping in `ChatPayloadHandler` / app routers), `ProtobufGroupWireCodec` (`GroupChange` / `GroupChangeActions`).
  - Relay-response ingress (client side): `GrpcRelayMailboxClient` (`EnqueueMailboxResponseProto`, `MailboxStreamServerMessage`), `GrpcRelayMailboxProvisioner` (`RegisterMailboxResponse`, `GetRelayIdentityResponse`, `PreKeyBundleProto` — verify `relay_signing_public_key` / `pop_signature` / `identity_key` lengths), `GrpcAnonymousGroupRelayClient` (`FetchGroupStateResponse`, `CommitRosterMutationResponse` — `server_signature` 64 bytes), `GrpcProfileDeliveryClient`, `GrpcRelayAuthCredentialClient`, swarm-tracker / transfer-pipe clients (`SwarmAnnounceResponseProto`, `PipeChunkProto`).
  - Storage ingress (DB read): `PendingHandshakeEnvelopeSerializer`, `PeerInvitationStorageSerializer`, `PeerProfileMetadataStorageSerializer`, `OutboxCachedPayloadsStorageSerializer`, `RatchetSkippedKeysStorageSerializer` (until `INT-REF-04C`), `ProtobufHeaderStorage` — missing required fields throw `InvalidDataException`; never return a silent `null`.
- **Egress pathways — required fields always populated before serialize/send**:
  - `ProtobufSessionWirePacker.Pack*` (never emit `HandshakeInvitationPackageProto` missing `initiator_identity_key` / `initiator_ephemeral_key` / `signed_prekey_id` / `pq_prekey_id` / `pq_kem_ciphertext` / `sender_registration_id`), `ProtobufPayloadSerializer` (DTO → proto mappers assert required fields non-empty before `ToByteArray`), `ProtobufGroupWireCodec`.
  - gRPC request egress: `GrpcRelayMailboxProvisioner` (`RegisterMailboxRequest`, `PublishPreKeyBundleRequest`), `GrpcRelayMailboxClient` (`EnqueueMailboxRequestProto`, `SendMultiRecipientMessageRequestProto`, `AuthResponseProto`), `GrpcAnonymousGroupRelayClient` (`CreateGroupRequest`, `CommitRosterMutationRequest`), `GrpcProfileDeliveryClient`, `GrpcRelayAuthCredentialClient` — mappers take strongly-typed value objects so required fields cannot be skipped.
  - Storage egress: `*StorageSerializer.Serialize` asserts required fields (e.g. 16-byte `relay_identity_id` on `PendingHandshakeEnvelopeProto`, 32-byte `relay_signing_public_key` on `PeerInvitationStorageProto`) before writing the blob.
- **Changes**:
  1. Sweep `Percolator.Infrastructure/Protos/*.proto`: declare `optional` on every field that is legitimately absent in any protocol state (candidate list above + full sweep); convert hand-rolled presence mechanisms (`has_new_role`/`new_role` pairs, zero-sentinel device IDs, "required on first chunk" comments) to proto-native presence (`optional` / `oneof`). Annotate every field intentionally left non-`optional` with a `// required:` comment documenting its ingress validator.
  2. Add `!HasXxx` / empty / fixed-length checks at every ingress boundary listed above, failing closed — never map a missing required field to a zero value.
  3. Enforce egress population: required fields become constructor/method parameters on mapper inputs wherever feasible, or are asserted non-empty in the serializer immediately before `ToByteArray` / RPC send.
  4. Add `reserved` statements for any removed field numbers and verify no field number/type changes; keep `*_UNSPECIFIED = 0` enum defaults.
  5. Tests per touched proto: (a) absent `optional` field → `HasXxx == false` → domain `null` (not sentinel); (b) present-but-empty vs absent distinction preserved; (c) missing required field on ingress → fail-closed error, not a default; (d) forward-compat parse tolerates unknown fields.
- **Verify**:
  - `dotnet build source/Percolator.sln --no-restore --nologo -v q` (`0` errors)
  - `dotnet test source/Percolator.Infrastructure.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Application.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --verbosity minimal`

