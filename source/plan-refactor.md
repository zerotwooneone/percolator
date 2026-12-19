# Percolator Integration Test Suite Refactor Plan (`plan-refactor.md`)

**Prerequisite**: Implement all three missing Group V2 and Profile capabilities defined in [`missing-features.md`](file:///c:/Users/squir/source/repos/percolator/source/missing-features.md) (`ChangeMemberRoleAsync`, `InviteGroupMemberAsync`, and Group V2 Co-Member Profile & Avatar Synchronization) before executing this test suite replacement. This plan specifies the target integration suite **as if those features already exist** as first-class production APIs.

---

## 1. Goals & Testing Philosophy

`Percolator.ApplicationIntegrationTests` currently contains **12 scenario files (39 `[Test]` methods / 43 executed test cases, ~1m40s runtime)**. Many of those tests spin up full Kestrel TLS/gRPC relays, SQLite vaults, and `OutboxDispatchHost` workers just to assert a single negative guard (e.g., an invalid bearer token, a disabled relay feature flag, or a single rate-limiter bucket), while simultaneously fragmenting the real multi-peer lifecycle across disconnected synthetic micro-scenarios. Whenever internal contracts evolve, dozens of overlapping full-stack fixtures break for the same reason.

This plan executes a **clean-slate replacement** of `Percolator.ApplicationIntegrationTests/Scenarios/`:

1. **Complete Deletion of All 12 Existing Scenario Files (43 Test Cases)**: Delete every file under `source/Percolator.ApplicationIntegrationTests/Scenarios/` (no legacy tests left behind).
2. **Push Single-Component Negative Guards Down to Fast Unit / Endpoint Suites**: Per [`unit-testing.md`](file:///c:/Users/squir/source/repos/percolator/source/unit-testing.md), pure protocol/endpoint rejections (missing/replayed tokens, closed registration, quota/rate-limit rejections, tampered chunk hashes, certificate-pin mismatches, MitM key-swap aborts) belong in sub-second `Percolator.Domain.Tests`, `Percolator.Application.Tests`, `Percolator.Apps.*.Tests`, and `Percolator.Infrastructure.Tests` — never as standalone multi-host Kestrel E2E tests.
3. **Replace With 4 Cohesive, High-Signal E2E Journeys (~90% Test-Count Reduction)**:
   - **Journey 1 (Flagship 5-Peer Full-System Lifecycle)**: Exercises the complete Sovereign Relay + 5-peer user journey in one continuous state machine — relay onboarding via URL, PreKeyBundle publication, 1:1 invite URL handshakes, encrypted avatar pictures & relay profile fetching, 3+ bidirectional 1:1 messages each, rich chat mutations (edits, reactions, tombstone deletes), non-retroactive channel disappearing timers, Peer Introductions (`AskBeforeIntroducing` declined & approved), Group V2 creation, non-contact group co-member profile/avatar sync, granting Group Admin (`ChangeMemberRoleAsync`), post-genesis group invitation (`InviteGroupMemberAsync`), promoted-admin eviction of the original group creator, post-eviction messaging & group-wide `Peer4` profile availability, pre-share `Peer5` group onboarding, `Peer4` group file sharing, and **`Peer5` joining the swarm file transfer late** (`Choice (a)`).
   - **Journey 2 (Multi-Device 0-RTT Self-Healing & Account Deletion)**: Secondary device (`DeviceId(2)`) provisioning, atomic `MismatchedDevices` 0-RTT `PreKey` self-healing across 1:1 and Group V2 MRM with zero counter gaps, device unlinking, and `DeleteAccount` (`uuids404`).
   - **Journey 3 (Strict-NAT `TransferPipe` TLS 1.3 mTLS Fallback & Sub-Second Vault Lock/Resume)**: Blocked direct ICE forcing automatic zero-disk Relay `TransferPipe` mTLS streaming, followed by file-backed SQLite Vault Lock (`< 1s` socket teardown & tracker unregistration) and seamless unlock/resume.
   - **Journey 4 (Multi-Relay Option 3A Isolation & Offline Outbox Recovery)**: Two distinct Sovereign Relays verifying per-relay channel/ratchet isolation (`DeterministicForDirect`), offline mailbox buffering, and outbox retry across a temporary relay outage.

---

## 2. Complete Deletion Manifest & Zero-Gap Coverage Audit

All **12 files** in `source/Percolator.ApplicationIntegrationTests/Scenarios/` will be **deleted in full**. Before deleting them, Ticket `INT-REF-01` verifies/migrates the single-endpoint negative guards listed in the right-hand column into fast unit/endpoint tests so **zero** security or protocol regressions are lost.

| Deleted File (`Percolator.ApplicationIntegrationTests/Scenarios/`) | Deleted `[Test]` Methods (Count) | Replacement Destination |
| :--- | :--- | :--- |
| `SingleRelayOneToOneIntegrationTests.cs` | `Handshake_ChoiceA_AuthToSealedSenderTransition_And_SymmetricDoubleRatchet_Exchange`, `FetchConsumableBundleAsync_AuthenticatesWithLocalRequesterMailbox_AndFetchesRemotePeerBundle` (2) | **Journey 1** (Phases 1–3: invite URL PQXDH handshake, PreKey fetch, transition to 16-byte UAK Sealed Sender v1 `0x11`, 6+ symmetric Double Ratchet messages). |
| `RelayedGroupChatIntegrationTests.cs` | `RelayedGroupChat_SymmetricMessaging_And_EpochRotationEviction` (1) | **Journey 1** (Phases 5–7: Group V2 creation, symmetric MRM `0x23` → `0x22` messaging, admin promotion, post-genesis invite, creator eviction & `SenderKey` rotation). |
| `ChatIntroductionIntegrationTests.cs` | `ChatIntroduction_AskBeforeIntroducing_Allowed_...`, `ChatIntroduction_DeclinedConsent_ZeroContactCardTransmitted_...`, `ChatIntroduction_ManualForwarding_...` (3) | **Journey 1** covers both `AskBeforeIntroducing` **Declined** (Phase 4: `Peer1` → `Peer3` for `Peer2`, zero leak) and **Allowed** (Phase 8: `Peer4` → `Peer5` for `Peer2`, auto-connects 1:1 channel); `ManualForwarding` covered in `Percolator.Apps.Chat.Tests` (`IntroductionServiceTests` / `ChatPayloadHandlerTests`). |
| `MultiPeerInvitationIntegrationTests.cs` | `ConcurrentConnections_SingleInvitation_ConsumesDistinctOneTimePreKeys_...`, `SignedPreKeyRotation_Resilience_...`, `MitM_KeySwap_AbortsWithIdentityKeyMismatch_...`, `ReInvitation_KeyChangeGuard_AbortsWithIdentityKeyChanged_...` (4) | Distinct OPK consumption across multiple invitees covered in **Journey 1** (`Peer1`, `Peer2`, `Peer4`); SPK rotation, MitM key-swap abort, and `IDENTITY_KEY_CHANGED` guard verified in `Percolator.Application.Tests/Handshake/HandshakeServiceTests.cs` & `Percolator.Infrastructure.Tests`. |
| `MultiDeviceAndSelfHealingIntegrationTests.cs` | `MultiDevice_LinkUnlink_AtomicMismatchedDevices_And_AnonymousPreKeyFetch`, `NonContact_ThreePeer_GroupV2_GroupSendFullToken_And_Uuids404_DeleteAccount`, `ChannelDisappearingTimer_NonRetroactive_And_DeleteAccountPurgesQueuesAndPreKeys` (3) | Non-retroactive disappearing timer + non-contact Group V2 `GroupSendFullToken` absorbed into **Journey 1** (Phases 3 & 5–7); multi-device link/unlink, 0-RTT `PreKey` self-healing, and `DeleteAccount` `uuids404` consolidated into **Journey 2**. |
| `ProtocolSecurityRegressionTests.cs` | `SealedGroupPrivacy_ZeroPlaintextMetadataInRelayQueue_And_TamperedGroupSendTokenRejected`, `DosAndTokenReplayProtection_...`, `EvictedGroupMember_PreDecryptAuthorization_...`, `UntrustedEndpointSsrfAndConsent_...` (4 methods / 8 cases) | Relay queue zero-plaintext inspection + evicted-member `UNAUTHORIZED_GROUP` pre-decrypt rejection asserted live inside **Journey 1** (Phases 3, 5, 7); tampered `GroupSendFullToken`, single-use `UploadFormToken` / `RelayTransferCredential` replay, and `TrustedEndpointValidator` SSRF `[TestCase]`s verified in `Percolator.Infrastructure.Tests` & `Percolator.Domain.Tests`. |
| `RelayPolicyEnforcementIntegrationTests.cs` | `HostManaged_ApprovalRequired_...`, `ClosedRegistration_...`, `PreKeyBundle_RateLimiting_...`, `DisabledPreKeysFeature_...`, `MailboxByteQuota_And_MissingDeliveryToken_Enforcement` (5) | Pure single-endpoint policy guards migrated/verified in `Percolator.Infrastructure.Tests/Transport/Endpoints/` (`AuthenticatedRelayEndpointTests` & `UnauthenticatedDeliveryEndpointTests`) — zero multi-peer E2E spin-up needed. |
| `OfflineBufferingIntegrationTests.cs` | `OfflineBuffering_And_OutboxOutageRetry_EndToEnd` (1) | Consolidated into **Journey 4** alongside Multi-Relay Option 3A isolation. |
| `MultiExchangeSameRelayReplyIntegrationTests.cs` | `MultiExchange_Option3A_ChannelAndRatchetIsolation_And_SameRelayReplies` (1) | Consolidated into **Journey 4**. |
| `FileTransferEndToEndIntegrationTests.cs` | `OneToOne_DirectWebRtcDtlsSctp_...`, `GroupV2_ThreeNodeSwarm_OfflineAuthorSeeding_...`, `GroupV2_EvictCharlie_EpochRotation_ImmediatelyRevokesCert...`, `TransferPipeFallback_...`, `VaultLockTeardownAndResume_...`, `IntegrityAndSecurity_TamperedChunk...`, `ConcurrentStress_...` (7) | Group V2 swarm seeding, late downloader join, SHA-256 verification, zero leaked sockets, and evicted-member revocation covered in **Journey 1** (Phases 7–8); `TransferPipe` fallback + Vault Lock `< 1s` teardown/resume consolidated into **Journey 3**; tampered-chunk / path-traversal / cert-mismatch unit guards verified in `Percolator.Apps.FileTransfer.Tests` & `Percolator.Infrastructure.Tests`. |
| `FileTransferTrackerAndPipeIntegrationTests.cs` | `SwarmTracker_DefaultPolicyDisabled_...`, `SwarmTracker_Enabled_...`, `TransferPipe_DisabledByDefault_...`, `TransferPipe_Enabled_...`, `TransferPipe_EnforcesMaxConcurrentPipes_...` (5) | Live `SwarmTracker` + `TransferPipe` streaming covered in **Journeys 1 & 3**; policy-disabled / quota / idle-timeout single-endpoint guards verified in `Percolator.Infrastructure.Tests/Plugins/FileTransfer/`. |
| `TransferPipeTls13FallbackIntegrationTests.cs` | `TransferPipeTls13Mtls_Bidirectional512KbStream_...`, `TransferPipeTls13Mtls_PinnedCertificateMismatch_...`, `TransferPipeTls13Mtls_WhenExchangeDoesNotSupportTransferPipe_...` (3) | Live TLS 1.3 mTLS pinned-cert fallback + zero relay disk writes consolidated into **Journey 3**; cert-mismatch & disabled-pipe failure codes verified in `Percolator.Infrastructure.Tests/Plugins/FileTransfer/`. |

---

## 3. Target Integration Suite Specification (4 Files, 4 E2E Journeys)

```mermaid
flowchart LR
    subgraph J1["Journey 1: FullSystemGroupAndSwarmLifecycleIntegrationTests"]
        P1["1. Relay + Peer1 URL Onboard, PreKeys & Avatar Profile"]
        P2["2. Peer2 Invite URL Handshake & Bidirectional Relay Profile/Avatar Fetch"]
        P3["3. 1:1 Chat (3+ msgs each), Edits/Reactions/Deletes & Disappearing Timer"]
        P4["4. Peer3 Onboard, Handshake w/ Peer1 & Declined Introduction Guard"]
        P5["5. Group V2 (Peer1, Peer2, Peer3), Group Chat & Non-Contact Peer3<->Peer2 Profile Fetch"]
        P6["6. Peer4 Onboard, Peer2<->Peer4 Handshake, Grant Peer2 Admin & Invite Peer4"]
        P7["7. Admin Peer2 Evicts Creator Peer1, Post-Eviction Chat & Group-Wide Peer4 Profile"]
        P8["8. Peer5 Intro & Group Join BEFORE Share (Choice a), Peer4 File Share & Peer5 Late Swarm Download"]
        P1 --> P2 --> P3 --> P4 --> P5 --> P6 --> P7 --> P8
    end
```

### Journey 1 — `FullSystemGroupAndSwarmLifecycleIntegrationTests.cs`
- **Test Method**: `FullSystem_FivePeer_Profiles_RichChat_Introductions_GroupAdmin_PostGenesisInvite_CreatorEviction_And_LateSwarmFileTransfer`
- **Topology**: 1 real Kestrel TLS/gRPC Sovereign Relay (`Relay1` with `PreKeys`, `Profiles`, `Blobs`, `AnonymousGroups`, and `SwarmTracker` enabled) + 5 real SQLite-backed `TestPersonaNode` instances (`Peer1`, `Peer2`, `Peer3`, `Peer4`, `Peer5`), onboarded progressively as the narrative unfolds.
- **Exact Step-by-Step Phases & Assertions**:

  1. **Phase 1 — Relay Creation, `Peer1` Onboarding via Relay URL, `PreKeyBundle` & Avatar Profile Upload**:
     - Start `Relay1` and generate its `percolator://relay/...` invitation URI (carrying endpoint, TLS SPKI pin, and `RelaySigningPublicKey`).
     - Onboard `Peer1` using `Relay1`'s relay URL: verify `RegisterMailbox` Account-ACI XEd25519 proof-of-possession, pin `RelaySigningPublicKey`, and publish `Peer1`'s PQXDH `PreKeyBundle` (`IK`, `SPK`, `PQSPK`, `OPK`s, `PQOPK`s, `RegistrationId`).
     - Configure `Peer1`'s local profile (`DisplayName = "Peer1"`, `Bio = "Founder"`, distinct generated PNG avatar bytes) and upload the encrypted avatar blind blob + 1040-byte padded `ProfileMetadata` (`Revision = 1`) to `Relay1` using single-use `UploadFormToken`s.

  2. **Phase 2 — `Peer2` Onboarding via `Peer1`'s Invite URL & Bidirectional Relay Profile/Avatar Access**:
     - Onboard `Peer2` to `Relay1` via relay URL, publish `Peer2`'s `PreKeyBundle`, and upload `Peer2`'s distinct PNG avatar blind blob + encrypted `ProfileMetadata` (`Revision = 1`) to `Relay1`.
     - Generate `Peer1`'s `percolator://invite/...` URI on `Relay1`; `Peer2` initiates connection using `Peer1`'s invite URL, and `Peer1` approves the inbound contact request.
     - Both `Peer1` and `Peer2` share profile capabilities (`IProfileSyncWorkflow.ShareProfileWithPeerAsync`) and fetch each other's encrypted profiles and avatar blobs **through `Relay1`**.
     - **Assertions**:
       - `Peer1`'s `IPeerProfileRepository` contains `Peer2`'s decrypted `DisplayName`, `StatusBio`, `Revision == 1`, and `AvatarReference`, and the downloaded avatar plaintext bytes match `Peer2`'s original PNG SHA-256.
       - `Peer2`'s `IPeerProfileRepository` and blob cache identically match `Peer1`'s profile and original PNG SHA-256.

  3. **Phase 3 — 1:1 Bidirectional Messaging (3+ Each), Rich Mutations & Non-Retroactive Disappearing Timer**:
     - `Peer1` sends **3 distinct chat messages** to `Peer2`, and `Peer2` sends **3 distinct chat messages** to `Peer1` (6 total 1:1 Double Ratchet messages over Sealed Sender v1 `0x11` authorized by 16-byte UAK).
     - Inspect `Relay1`'s `RelayMailboxQueue` during flight / before drain on at least one message to assert **zero plaintext sender identity or cleartext metadata** on the relay.
     - **Rich Chat Mutations**:
       - `Peer1` edits their 1st message (`IChatService.EditMessageAsync`) → assert both vaults reflect the updated text and `EditedAtUtc != null`.
       - `Peer2` adds an emoji reaction (`"👍"`) to `Peer1`'s 2nd message (`IChatService.ToggleReactionAsync`) → assert both vaults converge on the reaction.
       - `Peer1` deletes their 3rd message (`IChatService.DeleteMessageAsync`) → assert tombstone scrubbing on both `Peer1` and `Peer2` (original body purged from SQLite).
     - **Channel Disappearing Timer (Non-Retroactive)**:
       - `Peer1` sets the `DirectChannel` disappearing timer to `2s` (`SetDirectDisappearingTimerAsync`).
       - `Peer2` sends an ephemeral 1:1 message under the active `2s` timer; verify it carries `ExpiresAtUnixMs != null` while the earlier pre-timer messages retain `ExpiresAtUnixMs == null`.
       - Wait for the expiration sweep and assert the ephemeral post-timer message is purged/tombstoned on both peers while the pre-timer messages remain intact. Reset the 1:1 disappearing timer to `null`.

  4. **Phase 4 — `Peer3` Onboarding, Handshake With `Peer1` & Declined Peer Introduction Privacy Guard**:
     - Onboard `Peer3` to `Relay1` via relay URL, publish `Peer3`'s `PreKeyBundle`, and upload `Peer3`'s distinct PNG avatar + encrypted `ProfileMetadata` (`Revision = 1`).
     - Generate `Peer3`'s `percolator://invite/...` URI and pass it to `Peer1`; `Peer1` initiates handshake with `Peer3`, `Peer3` approves, and `Peer1` ↔ `Peer3` sync 1:1 profiles/avatars.
     - **Peer Introduction (Consent Declined Branch)**: With `Peer3`'s `IntroductionPolicy == AskBeforeIntroducing`, `Peer1` requests to introduce `Peer3` to `Peer2` (`InitiateIntroductionCommand`). `Peer3` declines consent (`RespondToIntroductionConsentCommand(..., Approved: false)`).
     - **Assertions**: Zero `IntroductionCard` is transmitted to `Peer2`, and **`Peer2` and `Peer3` remain strict non-contacts** (no 1:1 `DirectChannel` between `Peer2` and `Peer3`) entering Phase 5.

  5. **Phase 5 — Group V2 Creation (`Peer1`, `Peer2`, `Peer3`), Group Messaging & Non-Contact `Peer3` ↔ `Peer2` Profile/Avatar Fetch**:
     - `Peer1` creates Group V2 `"Percolator Core"` on `Relay1` inviting `[Peer2, Peer3]` (`CreateGroupAsync`, Epoch `0`, embedding `Peer1`'s `GroupMemberProfileCredential` in the encrypted genesis roster).
     - `Peer2` and `Peer3` accept their invitations (`AcceptGroupInvitationAsync` → `PromotePending` self-promotion to Epochs `1` and `2`, each embedding their own `(ProfileKey, IdentityPublicKey, ProfileRevision)` in the `BlobKey`-encrypted roster and fanning out `SignedGroupChange`).
     - `Peer1`, `Peer2`, and `Peer3` each broadcast group chat messages via Sealed Sender v2 MRM (`0x23` sliced by `Relay1` into per-recipient `0x22`, authorized by `GroupSendFullToken`, with lazy pairwise `SenderKeyDistributionMessage` establishment between non-contacts `Peer2` and `Peer3`).
     - **Assertions**:
       - All 3 members receive and decrypt every group message at the converged epoch.
       - **Non-Contact Co-Member Profile & Avatar Sync**: Even though `Peer2` and `Peer3` have **no** 1:1 `DirectChannel`, `Peer3` has automatically fetched and decrypted `Peer2`'s `PeerProfileRecord` **and** `Peer2`'s encrypted avatar PNG from `Relay1` (and `Peer2` has identically fetched/decrypted `Peer3`'s profile and avatar PNG).
       - Briefly set a Group V2 disappearing timer (`SetGroupDisappearingTimerAsync`, e.g., `2s`), send one ephemeral group message, verify non-retroactive expiry across all 3 members while earlier group messages survive, and reset group timer to `null`.

  6. **Phase 6 — `Peer4` Onboarding, `Peer2` ↔ `Peer4` Handshake, `Peer1` Grants `Peer2` Admin & `Peer2` Invites `Peer4` Post-Genesis**:
     - Onboard `Peer4` to `Relay1` via relay URL, publish `Peer4`'s `PreKeyBundle`, and upload `Peer4`'s distinct PNG avatar + encrypted `ProfileMetadata` (`Revision = 1`).
     - `Peer2` uses `Peer4`'s `percolator://invite/...` URI to handshake with `Peer4` (`Peer4` approves; `Peer2` ↔ `Peer4` sync 1:1 profiles).
     - **Grant Admin (`Feature 1`)**: `Peer1` grants `Peer2` `ChannelRole.Admin` via `IGroupLifecycleService.ChangeMemberRoleAsync` (`GroupLedgerMutationKind.ModifyRole`). Assert `Peer1`, `Peer2`, and `Peer3` converge on the new epoch with `Peer2.Role == ChannelRole.Admin` and `Relay1`'s `AdminUuidCiphertexts` containing both `Peer1` and `Peer2`.
     - **Post-Genesis Invite (`Feature 2`)**: `Peer2` (acting as promoted Admin) invites `Peer4` to `"Percolator Core"` via `IGroupLifecycleService.InviteGroupMemberAsync` (`GroupLedgerMutationKind.AddPending`). `Peer4` receives `GroupInvitationDto` over `Peer2` ↔ `Peer4`'s pairwise `DirectChannel` and calls `AcceptGroupInvitationAsync` (`PromotePending`).
     - **Assertions**: `Peer1`, `Peer2`, `Peer3`, and `Peer4` all exchange group messages and converge on the new epoch and `GroupSendEndorsements`.

  7. **Phase 7 — Promoted Admin `Peer2` Evicts Original Creator `Peer1`, Post-Eviction Messaging & Group-Wide `Peer4` Profile Availability**:
     - `Peer2` removes `Peer1` from the group via `EvictGroupMemberAsync` (`GroupLedgerMutationKind.DeleteMember`).
     - **Assertions**:
       - `Peer2`, `Peer3`, and `Peer4` converge on the post-eviction epoch, invalidate their outbound `SenderKey`s, and ingest refreshed `GroupSendEndorsements` excluding `Peer1`.
       - `Peer2`, `Peer3`, and `Peer4` exchange post-eviction group messages; **`Peer1` receives zero post-eviction group messages**, and `Relay1` rejects `Peer1` attempting `FetchGroupState` (`UNAUTHORIZED_READ`).
       - **Group-Wide `Peer4` Profile & Avatar Check**: Assert every active member in the group (`Peer2` **and** non-contact `Peer3`) holds `Peer4`'s decrypted `PeerProfileRecord` and SHA-256-verified avatar PNG bytes!

  8. **Phase 8 — `Peer5` Onboarding via Approved Peer Introduction, Pre-Share Group Join (`Choice (a)`), `Peer4` File Share & `Peer5` Late Swarm Download**:
     - Onboard `Peer5` to `Relay1` via relay URL, publish `Peer5`'s `PreKeyBundle`, and upload `Peer5`'s distinct PNG avatar + encrypted `ProfileMetadata` (`Revision = 1`).
     - `Peer4` handshakes with `Peer5` via `Peer5`'s invite URL (`Peer5` approves).
     - **Peer Introduction (Consent Approved Branch)**: `Peer4` initiates an introduction of `Peer5` to `Peer2` (`AskBeforeIntroducing`). `Peer5` approves consent (`RespondToIntroductionConsentCommand(..., Approved: true)`), `Peer4` forwards the `IntroductionCard` to `Peer2`, and `Peer2` ↔ `Peer5` establish an active 1:1 `DirectChannel`.
     - **Pre-Share Group Join (`Choice (a)`)**: `Peer2` invites `Peer5` to the group (`InviteGroupMemberAsync`), and `Peer5` accepts (`AcceptGroupInvitationAsync`) **before** `Peer4` shares the file. Verify `Peer5` exchanges a greeting with `[Peer2, Peer3, Peer4]` and syncs co-member profiles/avatars (confirming evicted `Peer1`'s profile credential is **not** in the active roster). Configure `Peer5`'s file-transfer ingress to **manual accept** (do not start downloading immediately).
     - **Group File Share**: `Peer4` shares a `1.5 MB` multi-file bundle to `"Percolator Core"` (`IFileTransferService.ShareResourceAsync`).
     - `Peer2` and `Peer3` immediately accept and complete the swarm download (`TransferCompleted`, SHA-256 verified on disk), becoming active swarm seeders. (Verify evicted `Peer1` never receives the file-share offer and cannot join the swarm.)
     - **Late Swarm Download**: After `Peer2` and `Peer3` have already completed `100%` of the transfer, **`Peer5` starts downloading late** (`AcceptTransferAsync`), discovers active group seeders via blinded `SwarmTracker` using `RelayTransferCredential`, pulls all chunks over group-epoch-authenticated WebRTC DTLS-SCTP, and reaches `TransferCompleted`.
     - **Final Assertions**: Bit-exact SHA-256 match on all files written to `Peer2`, `Peer3`, and late-joiner `Peer5`; zero temp `.part` remnants; clean socket teardown.

---

### Journey 2 — `MultiDeviceAndAccountLifecycleIntegrationTests.cs`
- **Test Method**: `MultiDevice_Provisioning_ZeroRttPreKeySelfHealing_1To1AndGroupMrm_Unlink_And_DeleteAccountUuids404`
- **Scope** (covers capabilities orthogonal to single-device Journey 1):
  1. `Alice` (`DeviceId(1)`) and `Bob` (`DeviceId(1)`) onboard to `Relay1`, handshake, and form a 3-peer Group V2 with `Charlie` (`DeviceId(1)`).
  2. `Bob` links secondary device `Bob2` (`DeviceId(2)`) via single-use `GetDeviceProvisioningCode` → `LinkDevice` under `Bob`'s shared account `IdentityKey` (`IK`).
  3. `Alice` sends a 1:1 message to `Bob` and `Charlie` sends a Group V2 MRM (`0x23`) message — both encounter atomic `MismatchedDevices` (`MissingDevices = [2]`), verify `Bob2`'s `SPK`/`PQSPK` against `Bob`'s pinned `IK`, establish a 0-RTT `PreKey` session (`CiphertextTypePreKey = 3`) carrying the **actual payload**, and deliver seamlessly to both `Bob1` and `Bob2` with **zero message-counter gap**.
  4. `Bob1` unlinks `Bob2` (`UnlinkDevice` → `ExtraDevices = [2]` pruning on next send).
  5. `Charlie` executes `DeleteAccount` (account-`IK` PoP) → verify `Relay1` purges all of `Charlie`'s device queues and PreKeys and returns `Charlie` in `unregistered_recipient_ids` (`uuids404`) on subsequent group MRM dispatch.

---

### Journey 3 — `StrictNatTransferPipeAndVaultLockIntegrationTests.cs`
- **Test Method**: `StrictNat_Tls13MtlsTransferPipeZeroDiskFallback_And_SubSecondVaultLockTeardownAndResume`
- **Scope** (covers relay-piped media fallback & file-backed vault lock lifecycle):
  1. `Alice` and `Bob` are created with **file-backed SQLite vaults** and `blockDirectIce: true` (`DirectIceBlockingTransportDecorator`) on a `Relay1` with `TransferPipe` enabled.
  2. `Alice` shares a `1 MB` payload with `Bob`; direct WebRTC ICE fails deterministically and falls back to `Relay1`'s TLS 1.3 mTLS `TransferPipe`, verifying pinned X.509 session certificates and **zero bytes written to `Relay1`'s disk**.
  3. Mid-second-transfer (or while seeding), `Bob` triggers **Vault Lock** (`DisposeAsync` / session lock): assert active sockets close and `SwarmTracker` registration clears in **`< 1s`**, then `Bob` unlocks from the persisted SQLite vault (`UnlockFromVaultFileAsync`) and cleanly completes/resumes transfer integrity (`SHA-256` match).

---

### Journey 4 — `MultiRelayIsolationAndOfflineRecoveryIntegrationTests.cs`
- **Test Method**: `MultiRelay_Option3AChannelAndRatchetIsolation_OfflineBuffering_And_OutboxOutageRetry`
- **Scope** (covers multi-relay topology & network outage resilience):
  1. Start two independent Sovereign Relays (`RelayA`, `RelayB`). `Alice` and `Bob` link to both relays and establish separate per-relay 1:1 invitations.
  2. Verify **Option 3A Channel & Ratchet Isolation**: `ChannelId.DeterministicForDirect(owner, peer, relayEndpoint)` yields distinct `DirectChannel`s and independent Double Ratchet sessions per relay, and replies always route back over the originating relay.
  3. Pause `Bob`'s drain loop (offline recipient) while `Alice` queues messages on `RelayA`, and simulate a transient transport/outage retry on `RelayB` → assert `OutboxWorker` retries cleanly without ratchet corruption and `Bob` drains all buffered messages in order upon reconnecting.

---

## 4. Harness Updates & Execution Tickets

### Harness Enhancements (`Percolator.ApplicationIntegrationTests/Harness/TestPersonaNode.cs`)
Add concise, strongly-typed convenience wrappers on `TestPersonaNode` so Journey 1 reads like a clean specification instead of boilerplate service-locator code:
- `UploadProfileWithAvatarAsync(RelayEndpoint relayEndpoint, string displayName, string statusBio, byte[] avatarPngBytes, uint revision = 1, CancellationToken ct = default)` — encrypts `avatarPngBytes` via `IBlobCipher`, acquires a single-use `UploadFormToken`, uploads the blind blob via `IRelayBlobClient`, encrypts the 1040-byte `ProfileMetadata` via `IProfileManager`, acquires a second single-use `UploadFormToken`, and uploads via `IProfileDeliveryClient.UploadProfileAsync`.
- `ShareProfileWithContactAsync(PublicIdentityId peerId, uint revision = 1, CancellationToken ct = default)` — delegates to `IProfileSyncWorkflow.ShareProfileWithPeerAsync`.
- `GetPeerProfileWithAvatarBytesAsync(PublicIdentityId peerId, CancellationToken ct = default)` — reads `PeerProfileRecord` from `IPeerProfileRepository` and opens/decrypts the cached/downloaded avatar bytes via `IBlobStorageService` for SHA-256 assertion.
- `ChangeGroupMemberRoleAsync(ChannelId groupId, PublicIdentityId targetMemberId, ChannelRole newRole, CancellationToken ct = default)` — delegates to `IGroupLifecycleService.ChangeMemberRoleAsync`.
- `InviteToGroupAsync(ChannelId groupId, PublicIdentityId inviteeId, ChannelRole role = ChannelRole.Member, CancellationToken ct = default)` — delegates to `IGroupLifecycleService.InviteGroupMemberAsync`.

### Ordered Execution Tickets (Run After `missing-features.md`)

1. **`INT-REF-01` — Pre-Deletion Fast Unit/Endpoint Guard Audit**:
   - **Allowed Projects**: `Percolator.Domain.Tests`, `Percolator.Application.Tests`, `Percolator.Apps.Chat.Tests`, `Percolator.Apps.FileTransfer.Tests`, `Percolator.Infrastructure.Tests`.
   - Verify (and add only if missing, per `unit-testing.md`) fast unit/endpoint tests for the single-endpoint negative guards previously living only in `RelayPolicyEnforcementIntegrationTests`, `ProtocolSecurityRegressionTests`, `FileTransferTrackerAndPipeIntegrationTests`, and `TransferPipeTls13FallbackIntegrationTests` (specifically: closed registration, host-managed approval moderation, disabled PreKeys feature, mailbox byte quota, single-use `UploadFormToken` / `RelayTransferCredential` replay rejection, and `TransferPipe` pinned-cert mismatch rejection).
2. **`INT-REF-02` — Harness Helpers, Complete Deletion of 12 Legacy Scenario Files & Implementation of Journeys 1–4**:
   - **Allowed Projects**: `Percolator.ApplicationIntegrationTests` **ONLY**.
   - Add the 5 helper methods above to `TestPersonaNode.cs`.
   - **Delete all 12 files** in `source/Percolator.ApplicationIntegrationTests/Scenarios/`.
   - Implement the 4 replacement test files:
     - `Scenarios/FullSystemGroupAndSwarmLifecycleIntegrationTests.cs` (Journey 1)
     - `Scenarios/MultiDeviceAndAccountLifecycleIntegrationTests.cs` (Journey 2)
     - `Scenarios/StrictNatTransferPipeAndVaultLockIntegrationTests.cs` (Journey 3)
     - `Scenarios/MultiRelayIsolationAndOfflineRecoveryIntegrationTests.cs` (Journey 4)
3. **`INT-REF-03` — Full-Solution Verification & QMS Hygiene Gate**:
   - Run `dotnet test source/Percolator.sln --no-restore --verbosity minimal` (`0` warnings/errors, `0` failed, `0` skipped; `Percolator.ApplicationIntegrationTests` executes **4/4 E2E tests**).
   - Run `source/.gemini/skills/qms-implementation-review-cycle/scripts/validate-qms-compliance.ps1`.
