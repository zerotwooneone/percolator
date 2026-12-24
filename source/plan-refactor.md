# Percolator Integration Test Suite Refactor Plan (`plan-refactor.md`)

**Status**: Ready for implementation. All Group V2 and Profile prerequisites from [`missing-features.md`](file:///c:/Users/squir/source/repos/percolator/source/missing-features.md) and [`fix-implementation.md`](file:///c:/Users/squir/source/repos/percolator/source/fix-implementation.md) (`ChangeMemberRoleAsync`, `InviteGroupMemberAsync`, `IProfileSyncWorkflow.PublishOwnProfileAsync`, owner-scoped `IPeerProfileRepository`, and `GroupRosterProfileSyncHost` co-member profile/avatar sync) are implemented in production code.

---

## 1. Goals, Anti-Brittleness Design & Testing Philosophy

`Percolator.ApplicationIntegrationTests` currently contains **12 scenario files (39 `[Test]` methods / 43 executed test cases, ~1m40s runtime)**. Many of those tests spin up full Kestrel TLS/gRPC relays, SQLite vaults, and `OutboxDispatchHost` workers just to assert a single negative guard, while scattering raw `Services.CreateScope()` + `GetRequiredService<...>()` calls and multi-argument command DTOs directly inside test methods. Whenever a driving command or repository port evolves, dozens of overlapping full-stack fixtures break for the same reason.

This plan executes a **clean-slate replacement** of `Percolator.ApplicationIntegrationTests/Scenarios/` built on three principles:

1. **Complete Deletion of All 12 Existing Scenario Files (43 Test Cases)**: Delete every file under `source/Percolator.ApplicationIntegrationTests/Scenarios/` (no legacy tests left behind).
2. **Push Single-Component Negative Guards Down to Fast Unit / Endpoint Suites**: Per [`unit-testing.md`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Domain.Tests/unit-testing.md), pure protocol/endpoint rejections (missing/replayed tokens, closed registration, quota/rate-limit rejections, tampered chunk hashes, certificate-pin mismatches, MitM key-swap aborts) belong in sub-second `Percolator.Domain.Tests`, `Percolator.Application.Tests`, `Percolator.Apps.*.Tests`, and `Percolator.Infrastructure.Tests` — never as standalone multi-host Kestrel E2E tests.
3. **Encapsulate All DI, Command Construction & Async Convergence Behind Fluent Scenario Builders/Drivers**:
   - Scenario tests **must not** scatter `Services.CreateScope()` or low-level command DTO construction across test bodies (except when explicitly testing a raw wire boundary such as an evicted member's rejected `IAnonymousGroupRelayClient.FetchGroupStateAsync` call).
   - Four cohesive builders/drivers under `Harness/Builders/` (`PersonaSetupBuilder`, `DirectChatScenarioDriver`, `GroupScenarioDriver`, `FileTransferBundleBuilder`) wrap the real public driving ports and await async background side effects (`OutboxDispatchHost`, `GroupRosterProfileSyncHost`, `ExpirationTimerUpdate` propagation, `SwarmTracker` registration) deterministically before returning.
4. **Replace With 4 Cohesive, High-Signal E2E Journeys (~90% Test-Count Reduction)**:
   - **Journey 1 (Flagship 5-Peer Full-System Lifecycle)**: Exercises the complete Sovereign Relay + 5-peer user journey in one continuous state machine — relay onboarding (`LinkRelayAsync`), `PreKeyBundle` publication, encrypted avatar + 1040-byte profile publication (`IProfileSyncWorkflow.PublishOwnProfileAsync`), 1:1 invite URL handshakes, relay profile/avatar fetching across isolated per-persona blob caches, 3+ bidirectional 1:1 messages each, rich chat mutations (edits, reactions, tombstone deletes), non-retroactive channel disappearing timers + explicit expiry purge, Peer Introductions (`AskBeforeIntroducing` declined & approved), Group V2 creation, non-contact group co-member profile/avatar sync, granting Group Admin (`ChangeMemberRoleAsync`), post-genesis group invitation (`InviteGroupMemberAsync`), promoted-admin eviction of the original group creator, post-eviction messaging & group-wide `Peer4` profile availability, pre-share `Peer5` group onboarding, `Peer4` group file sharing, and **`Peer5` joining the swarm file transfer late** (`Choice (a)`).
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
| `ChatIntroductionIntegrationTests.cs` | `ChatIntroduction_AskBeforeIntroducing_Allowed_...`, `ChatIntroduction_DeclinedConsent_ZeroContactCardTransmitted_...`, `ChatIntroduction_ManualForwarding_...` (3) | **Journey 1** covers both `AskBeforeIntroducing` **Declined** (Phase 4: `Peer1` asks `Peer3` to introduce `Peer2`, zero leak) and **Allowed** (Phase 8: `Peer4` asks `Peer5` to introduce `Peer2`, establishes active 1:1 channel); `ManualForwarding` covered in `Percolator.Apps.Chat.Tests`. |
| `MultiPeerInvitationIntegrationTests.cs` | `ConcurrentConnections_SingleInvitation_ConsumesDistinctOneTimePreKeys_...`, `SignedPreKeyRotation_Resilience_...`, `MitM_KeySwap_AbortsWithIdentityKeyMismatch_...`, `ReInvitation_KeyChangeGuard_AbortsWithIdentityKeyChanged_...` (4) | Distinct OPK consumption across multiple invitees covered in **Journey 1** (`Peer1`, `Peer2`, `Peer4`, `Peer5`); SPK rotation, MitM key-swap abort, and `IDENTITY_KEY_CHANGED` guard verified in `Percolator.Application.Tests/Handshake/HandshakeServiceTests.cs` & `Percolator.Infrastructure.Tests`. |
| `MultiDeviceAndSelfHealingIntegrationTests.cs` | `MultiDevice_LinkUnlink_AtomicMismatchedDevices_And_AnonymousPreKeyFetch`, `NonContact_ThreePeer_GroupV2_GroupSendFullToken_And_Uuids404_DeleteAccount`, `ChannelDisappearingTimer_NonRetroactive_And_DeleteAccountPurgesQueuesAndPreKeys` (3) | Non-retroactive disappearing timer + non-contact Group V2 `GroupSendFullToken` absorbed into **Journey 1** (Phases 3 & 5–7); multi-device link/unlink, 0-RTT `PreKey` self-healing, and `DeleteAccount` `uuids404` consolidated into **Journey 2**. |
| `ProtocolSecurityRegressionTests.cs` | `SealedGroupPrivacy_ZeroPlaintextMetadataInRelayQueue_And_TamperedGroupSendTokenRejected`, `DosAndTokenReplayProtection_...`, `EvictedGroupMember_PreDecryptAuthorization_...`, `UntrustedEndpointSsrfAndConsent_...` (4 methods / 8 cases) | Relay queue zero-plaintext inspection + evicted-member `UNAUTHORIZED_GROUP` pre-decrypt rejection asserted live inside **Journey 1** (Phases 3, 5, 7); tampered `GroupSendFullToken`, single-use `UploadFormToken` / `RelayTransferCredential` replay, and `TrustedEndpointValidator` SSRF `[TestCase]`s verified in `Percolator.Infrastructure.Tests` & `Percolator.Domain.Tests`. |
| `RelayPolicyEnforcementIntegrationTests.cs` | `HostManaged_ApprovalRequired_...`, `ClosedRegistration_...`, `PreKeyBundle_RateLimiting_...`, `DisabledPreKeysFeature_...`, `MailboxByteQuota_And_MissingDeliveryToken_Enforcement` (5) | Pure single-endpoint policy guards migrated/verified in `Percolator.Infrastructure.Tests/Transport/Endpoints/` (`AuthenticatedRelayEndpointTests` & `UnauthenticatedDeliveryEndpointTests`) — zero multi-peer E2E spin-up needed. |
| `OfflineBufferingIntegrationTests.cs` | `OfflineBuffering_And_OutboxOutageRetry_EndToEnd` (1) | Consolidated into **Journey 4** alongside Multi-Relay Option 3A isolation. |
| `MultiExchangeSameRelayReplyIntegrationTests.cs` | `MultiExchange_Option3A_ChannelAndRatchetIsolation_And_SameRelayReplies` (1) | Consolidated into **Journey 4**. |
| `FileTransferEndToEndIntegrationTests.cs` | `OneToOne_DirectWebRtcDtlsSctp_...`, `GroupV2_ThreeNodeSwarm_OfflineAuthorSeeding_...`, `GroupV2_EvictCharlie_EpochRotation_ImmediatelyRevokesCert...`, `TransferPipeFallback_...`, `VaultLockTeardownAndResume_...`, `IntegrityAndSecurity_TamperedChunk...`, `ConcurrentStress_...` (7) | Group V2 swarm seeding, late downloader join, SHA-256 verification, zero leaked sockets, and evicted-member exclusion covered in **Journey 1** (Phases 7–8); `TransferPipe` fallback + Vault Lock `< 1s` teardown/resume consolidated into **Journey 3**; tampered-chunk / path-traversal / cert-mismatch unit guards verified in `Percolator.Apps.FileTransfer.Tests` & `Percolator.Infrastructure.Tests`. |
| `FileTransferTrackerAndPipeIntegrationTests.cs` | `SwarmTracker_DefaultPolicyDisabled_...`, `SwarmTracker_Enabled_...`, `TransferPipe_DisabledByDefault_...`, `TransferPipe_Enabled_...`, `TransferPipe_EnforcesMaxConcurrentPipes_...` (5) | Live `SwarmTracker` + `TransferPipe` streaming covered in **Journeys 1 & 3**; policy-disabled / quota / idle-timeout single-endpoint guards verified in `Percolator.Infrastructure.Tests/Plugins/FileTransfer/`. |
| `TransferPipeTls13FallbackIntegrationTests.cs` | `TransferPipeTls13Mtls_Bidirectional512KbStream_...`, `TransferPipeTls13Mtls_PinnedCertificateMismatch_...`, `TransferPipeTls13Mtls_WhenExchangeDoesNotSupportTransferPipe_...` (3) | Live TLS 1.3 mTLS pinned-cert fallback + zero relay disk writes consolidated into **Journey 3**; cert-mismatch & disabled-pipe failure codes verified in `Percolator.Infrastructure.Tests/Plugins/FileTransfer/`. |

---

## 3. Low-Brittleness Builder & Scenario Driver Architecture (`Harness/Builders/`)

To keep test methods declarative, readable, and resilient to internal command/DI refactors, all multi-step orchestration lives in **4 builders/drivers** in `source/Percolator.ApplicationIntegrationTests/Harness/Builders/` plus 2 targeted `TestPersonaNode` isolation fixes.

### 3.1 `TestPersonaNode` Isolation Fixes (`Harness/TestPersonaNode.cs`)
1. **Isolated Per-Persona Local Blob Cache (`LocalFileChunkStore`)**:
   - Currently `TestPersonaNode.CreateCoreAsync` calls `services.AddBlobStorageInfrastructure()` without overriding `ILocalChunkStore`, causing every in-memory `TestPersonaNode` to share `%LOCALAPPDATA%\Percolator\Blobs` (allowing `Peer3` to get a false-positive local disk cache hit on `Peer2`'s avatar without ever fetching from `Relay1`).
   - **Fix**: Allocate an isolated directory per persona:
     - When `isFileBacked == true`: `Path.Combine(Path.GetDirectoryName(sqliteFilePath)!, $"blobs_{personaId.Value:N}")` (preserved across `DisposeAsync` so `UnlockFromVaultFileAsync` retains cached blobs).
     - When `isFileBacked == false`: `Path.Combine(Path.GetTempPath(), "PercolatorTestPersonaBlobs", $"{personaId.Value:N}_{Guid.NewGuid():N}")` (deleted best-effort in `DisposeAsync`).
     - Register `services.AddSingleton<ILocalChunkStore>(new LocalFileChunkStore(personaBlobDir));` *after* `services.AddBlobStorageInfrastructure()`.
2. **Return `Task<PayloadId>` from `SendChatAsync` & Expose `ExpectedAvatarSha256`**:
   - Update `TestPersonaNode.SendChatAsync` to return `Task<PayloadId>` (`result.Value`) instead of `Task`, eliminating fragile message-lookup-by-body in edit/reaction/delete assertions.
   - Add `byte[]? ExpectedAvatarSha256 { get; internal set; }` and `uint PublishedProfileRevision { get; internal set; }` metadata properties populated by `PersonaSetupBuilder` / `PublishOwnProfileWithAvatarAsync`.

### 3.2 `PersonaSetupBuilder` (`Harness/Builders/PersonaSetupBuilder.cs`)
Entry point: `topology.Persona(string displayName)`
- **Fluent Configuration**:
  - `.WithFileBackedVault(string sqliteFilePath)`
  - `.WithBlockedDirectIce(bool blocked = true)`
  - `.WithFileTransfersEnabled(bool enabled = true)` (sets `FileTransferIngressFilter.IsEnabled = true`)
  - `.LinkedTo(params TestRelayServer[] relays)` (calls `LinkRelayAsync` for each relay: pins `RelaySigningPublicKey`, registers `RelayEndpoint`, links identity, provisions mailbox via Account-ACI XEd25519 PoP, and publishes PQXDH `PreKeyBundle`)
  - `.WithPublishedProfile(string statusBio, int avatarSeed = 1)` (generates a valid deterministic PNG byte array from `avatarSeed`, computes `SHA256.HashData(pngBytes)`, calls `IProfileSyncWorkflow.PublishOwnProfileAsync(new PublishOwnProfileCommand(node.IdentityId, displayName, UpdateStatusBio: true, StatusBio: statusBio, UpdateAvatar: true, AvatarPngBytes: pngBytes))`, asserts `IsSuccess`, and records `ExpectedAvatarSha256` and `PublishedProfileRevision` on `node`)
  - `.BuildAsync()` → creates, registers in `TestNetworkTopology`, configures, and returns `Task<TestPersonaNode>`.

### 3.3 `DirectChatScenarioDriver` (`Harness/Builders/DirectChatScenarioDriver.cs`)
Entry point: `await topology.ConnectViaInviteUrlAsync(TestPersonaNode inviter, TestPersonaNode invitee, TestRelayServer relay, bool syncProfiles = true)`
- Performs real out-of-band `percolator://invite/...` URI creation (`inviter.CreateInvitationAsync(relay)`), `invitee.ConnectWithInvitationAsync(uri)`, `inviter.WaitForInboundContactRequestAsync`, `inviter.ApproveContactAsync`, `WaitForChannelStatusAsync(DirectChannelStatus.Active)` on both peers, and (when `syncProfiles == true`) calls `IProfileSyncWorkflow.ShareProfileWithPeerAsync` in both directions and awaits bidirectional profile + avatar cache convergence.
- **High-Level Methods on `DirectChatScenarioDriver`**:
  - `ChannelId ChannelFor(TestPersonaNode peer)` — returns `ChannelId.DeterministicForDirect(peer.IdentityId, Other(peer).IdentityId, Relay.Endpoint)`.
  - `Task<PayloadId> SendAndAwaitAsync(TestPersonaNode sender, string text, TimeSpan? timeout = null)` — sends via `sender.SendChatAsync` and awaits `WaitForMessageAsync` on the peer.
  - `Task EditAndAwaitAsync(TestPersonaNode author, PayloadId messageId, string newContent, TimeSpan? timeout = null)` — invokes `IChatService.EditMessageAsync(new EditMessageCommand(messageId, authorChannelId, author.IdentityId, peer.IdentityId, DeviceId.Primary, DeliveryRoute.RelayedOneToOne, newContent))` and polls both peers' `IChatMessageRepository.GetByIdAsync(messageId)` until `Content == newContent && EditedAtUnixMs != null`.
  - `Task ReactAndAwaitAsync(TestPersonaNode reactor, PayloadId messageId, string emojiText, TimeSpan? timeout = null)` — invokes `IChatService.AddReactionAsync(new AddReactionCommand(messageId, reactorChannelId, reactor.IdentityId, other.IdentityId, DeviceId.Primary, DeliveryRoute.RelayedOneToOne, Emoji.Create(emojiText).Value!))` and polls both peers' `IChatMessageRepository.GetByIdAsync(messageId)` until `Reactions` contains `(reactor.IdentityId, emojiText)`.
  - `Task DeleteAndAwaitTombstoneAsync(TestPersonaNode author, PayloadId messageId, TimeSpan? timeout = null)` — invokes `IChatService.DeleteMessageAsync(new DeleteMessageCommand(messageId, authorChannelId, author.IdentityId, peer.IdentityId, DeviceId.Primary, DeliveryRoute.RelayedOneToOne))` and polls both peers' `IChatMessageRepository.GetByIdAsync(messageId)` until `IsDeleted && string.IsNullOrEmpty(Content)`.
  - `Task SetDisappearingTimerAndAwaitSyncAsync(TestPersonaNode actor, uint? timerSeconds, TimeSpan? timeout = null)` — calls `IChatService.SetDisappearingTimerAsync(actorChannelId, timerSeconds)` and polls **both** peers' `IChannelRepository.GetDirectByIdAsync` until `DisappearingMessageTimerSeconds == timerSeconds` (eliminating races where the peer sends before receiving `ExpirationTimerUpdate`).
  - `Task PurgeExpiredAndAssertAsync(ulong nowUnixMs, IReadOnlyCollection<PayloadId> expectedPurgedIds, IReadOnlyCollection<PayloadId> expectedSurvivingIds)` — invokes `IChatMessageRepository.PurgeExpiredMessagesAsync(nowUnixMs)` on both peers and asserts the exact purged vs. surviving message sets.
  - `static Task<DirectChatScenarioDriver?> IntroduceAsync(TestNetworkTopology topology, TestRelayServer relay, TestPersonaNode introducer, TestPersonaNode targetToIntroduce, TestPersonaNode cardRecipient, bool targetApproves, string? note = null)` — drives `RequestIntroductionConsentAsync` → `WaitForInboundIntroductionConsentRequestAsync` → `RespondToIntroductionConsentAsync(allow: targetApproves)` → `WaitForIntroductionConsentResponseAsync`:
    - When `targetApproves == false`: asserts `Allowed == false`, `Invitation == null`, zero `InboundCard` on `cardRecipient`, and `IChannelRepository.GetDirectByPeerAsync` is `null` between `targetToIntroduce` and `cardRecipient`; returns `null`.
    - When `targetApproves == true`: awaits `WaitForPeerIntroductionCardAsync` on `cardRecipient`, calls `AcceptPeerIntroductionCardAsync`, awaits `WaitForInboundContactRequestAsync` + `ApproveContactAsync` on `targetToIntroduce`, exchanges bidirectional `ShareProfileWithPeerAsync`, awaits `DirectChannelStatus.Active` on both sides, and returns the newly established `DirectChatScenarioDriver`!

### 3.4 `GroupScenarioDriver` (`Harness/Builders/GroupScenarioDriver.cs`)
Entry point: `await topology.CreateGroupScenarioAsync(TestPersonaNode creator, TestRelayServer relay, string groupName, IReadOnlyList<TestPersonaNode> initialInvitees, bool autoAcceptInitialInvitees = true)`
- Calls `creator.CreateGroupAsync(relay, groupName, initialInvitees)`. When `autoAcceptInitialInvitees == true`, sequentially accepts on each invitee (`AcceptGroupInvitationAsync`) and converges active membership across `[creator, ..initialInvitees]`.
- Tracks `ChannelId`, `TestRelayServer Relay`, and the current ordered list of `ActiveMembers`.
- **High-Level Methods on `GroupScenarioDriver`**:
  - `Task<EpochNumber> PromoteToAdminAndConvergeAsync(TestPersonaNode actorAdmin, TestPersonaNode targetMember, TimeSpan? timeout = null)` — calls `IGroupLifecycleService.ChangeMemberRoleAsync(new ChangeGroupMemberRoleCommand(ChannelId, actorAdmin.IdentityId, targetMember.IdentityId, ChannelRole.Admin))`, awaits epoch increment across all `ActiveMembers`, and asserts every active member's `GroupChannel` shows `targetMember` with `Role == ChannelRole.Admin`.
  - `Task<EpochNumber> InviteAndAcceptAsync(TestPersonaNode actorAdmin, TestPersonaNode invitee, ChannelRole role = ChannelRole.Member, TimeSpan? timeout = null)` — calls `IGroupLifecycleService.InviteGroupMemberAsync(new InviteGroupMemberCommand(ChannelId, actorAdmin.IdentityId, invitee.IdentityId, role))`, awaits `invitee.AcceptGroupInvitationAsync(ChannelId, ...)`, adds `invitee` to `ActiveMembers`, and awaits `WaitForGroupMembershipAsync` across all `ActiveMembers`.
  - `Task<EpochNumber> EvictAndConvergeAsync(TestPersonaNode actorAdmin, TestPersonaNode evictedMember, TimeSpan? timeout = null)` — calls `actorAdmin.EvictGroupMemberAsync(ChannelId, evictedMember)`, removes `evictedMember` from `ActiveMembers`, and awaits `WaitForGroupMembershipAsync` across remaining `ActiveMembers`.
  - `Task<PayloadId> BroadcastAndVerifyAsync(TestPersonaNode sender, string text, TimeSpan? timeout = null)` — sends group chat message from `sender` and awaits `WaitForMessageAsync` across every node in `ActiveMembers`.
  - `Task SetDisappearingTimerAndConvergeAsync(TestPersonaNode actorAdmin, uint? timerSeconds, TimeSpan? timeout = null)` — calls `IGroupLifecycleService.SetGroupDisappearingTimerAsync(ChannelId, actorAdmin.IdentityId, timerSeconds)` and polls `IChannelRepository.GetGroupByIdAsync(ChannelId)` on all `ActiveMembers` until `DisappearingMessageTimerSeconds == timerSeconds`.
  - `Task WaitForCoMemberProfilesAndAvatarsAsync(TimeSpan? timeout = null)` — polls all `(viewer, target)` pairs in `ActiveMembers` (`viewer != target`) until:
    1. `IPeerProfileRepository.GetByPeerIdAsync(viewer.IdentityId, target.IdentityId)` is non-null with `Revision >= target.PublishedProfileRevision` and `DisplayName == target.DisplayName`; and
    2. When `target.ExpectedAvatarSha256 != null`: `AvatarReference != null`, `IBlobStorageService.IsCachedLocally(AvatarReference.Id) == true` (in `viewer`'s **isolated** `LocalFileChunkStore`), and `DownloadBlobAsync` yields plaintext bytes whose SHA-256 matches `target.ExpectedAvatarSha256`.

### 3.5 `FileTransferBundleBuilder` & `SwarmTransferDriver` (`Harness/Builders/FileTransferBundleBuilder.cs`)
Entry point: `topology.FileTransfer(TestPersonaNode sender, ChannelId channelId, IReadOnlyList<TestPersonaNode> recipients, string tempRoot, string bundleName = "TestBundle")`
- **Fluent Configuration**:
  - `.WithDeterministicFile(string relativePath, int sizeBytes, int seed)` — writes deterministic file bytes under an isolated sender source folder, computes expected SHA-256, and registers `SanitizedRelativePath`.
  - `.WithWanPolicy(DirectWanPolicy policy)` (defaults to `DirectWanPolicy.DisabledByDefault`).
  - `.InitiateAsync()` → calls `IFileTransferActionHandler.InitiateTransferAsync(...)`, captures `(SessionId, SwarmRendezvousId, ExpectedFileHashes)`, and returns `SwarmTransferDriver`.
- **High-Level Methods on `SwarmTransferDriver`**:
  - `Task WaitForPendingOffersAsync(params TestPersonaNode[] recipients)` — polls `ITransferSessionRepository` on each recipient for `TransferSessionState.PendingConsent`.
  - `Task<string> AcceptOnlyAsync(TestPersonaNode recipient)` — creates an isolated destination directory under `tempRoot` and invokes `IFileTransferActionHandler.AcceptTransferAsync(SessionId, RootDirectoryPath.Parse(destDir))` (useful for Vault Lock mid-transfer/seeding tests).
  - `Task AcceptAndAwaitVerifiedSeedingAsync(params TestPersonaNode[] recipients)` — calls `AcceptOnlyAsync`, awaits runtime state `TransferSessionState.Seeding` (`IsDownloadComplete == true`), verifies bit-exact SHA-256 on every file written to disk, and asserts zero `.part` temp files remain in each destination directory.
  - `Task StopSeedingAndAssertCleanTeardownAsync(TestRelayServer relay, params TestPersonaNode[] participants)` — calls `StopSeedingAsync(SessionId)` on each participant and awaits `ActiveConnectionCount == 0` and `relay.SwarmTrackerRegistry.GetActivePeerCount(RendezvousId.Span) == 0`.

---

## 4. Target Integration Suite Specification (4 Files, 4 E2E Journeys)

```mermaid
flowchart LR
    subgraph J1["Journey 1: FullSystemGroupAndSwarmLifecycleIntegrationTests"]
        P1["1. Relay + Peer1 LinkRelay, PreKeys & Published Avatar Profile"]
        P2["2. Peer2 Invite URL Handshake & Bidirectional Relay Profile/Avatar Sync"]
        P3["3. 1:1 Chat (3+ msgs each), Edits/Reactions/Deletes & Disappearing Timer Purge"]
        P4["4. Peer3 Onboard, Handshake w/ Peer1 & Declined Introduction Guard"]
        P5["5. Group V2 (Peer1, Peer2, Peer3), Group Chat & Non-Contact Peer3<->Peer2 Profile/Avatar Sync"]
        P6["6. Peer4 Onboard, Peer2<->Peer4 Handshake, Grant Peer2 Admin & Invite Peer4"]
        P7["7. Admin Peer2 Evicts Creator Peer1, Post-Eviction Chat & Group-Wide Peer4 Profile"]
        P8["8. Peer5 Approved Intro & Group Join BEFORE Share (Choice a), Peer4 File Share & Peer5 Late Swarm Download"]
        P1 --> P2 --> P3 --> P4 --> P5 --> P6 --> P7 --> P8
    end
```

### Journey 1 — `FullSystemGroupAndSwarmLifecycleIntegrationTests.cs`
- **Test Method**: `FullSystem_FivePeer_Profiles_RichChat_Introductions_GroupAdmin_PostGenesisInvite_CreatorEviction_And_LateSwarmFileTransfer`
- **Topology**: 1 real Kestrel TLS/gRPC Sovereign Relay (`Relay1` started with `RelayFeatureFlags.DefaultCore | RelayFeatureFlags.SwarmTracker`) + 5 real SQLite-backed `TestPersonaNode` instances (`Peer1`..`Peer5`), onboarded progressively via `PersonaSetupBuilder` with distinct isolated local blob stores and distinct deterministic PNG avatars.
- **Exact Step-by-Step Phases & Assertions**:

  1. **Phase 1 — Relay Creation, `Peer1` Onboarding, `PreKeyBundle` & Avatar Profile Publication**:
     - Start `Relay1` (`RelayFeatureFlags.DefaultCore | RelayFeatureFlags.SwarmTracker`; assert `Relay1.StunEndpoint != null`).
     - Provision `Peer1` via `topology.Persona("Peer1").WithFileTransfersEnabled().LinkedTo(relay1).WithPublishedProfile("Founder", avatarSeed: 11).BuildAsync()`:
       - Verifies Account-ACI XEd25519 proof-of-possession mailbox provisioning, `RelaySigningPublicKey` pinning, PQXDH `PreKeyBundle` upload (`GetAvailableOneTimePreKeyCountAsync(peer1.IdentityId) > 0`), and `IProfileSyncWorkflow.PublishOwnProfileAsync` (`Revision == 1`, encrypted avatar blind blob + 1040-byte padded `ProfileMetadata` hosted on `Relay1`).

  2. **Phase 2 — `Peer2` Onboarding via `Peer1`'s Invite URL & Bidirectional Relay Profile/Avatar Access**:
     - Provision `Peer2` via `topology.Persona("Peer2").WithFileTransfersEnabled().LinkedTo(relay1).WithPublishedProfile("Builder", avatarSeed: 22).BuildAsync()`.
     - Pair `Peer1` and `Peer2` via `var pair12 = await topology.ConnectViaInviteUrlAsync(inviter: peer1, invitee: peer2, relay1, syncProfiles: true)` (`Peer1` exports `percolator://invite/...` URI carrying `(IdentityId, IdentityKey, RelayEndpoint)`, `Peer2` connects via `IOutboundConnectionWorkflow`, `Peer1` approves, and both exchange `ShareProfileWithPeerAsync`).
     - **Assertions**:
       - `Peer1`'s `IPeerProfileRepository.GetByPeerIdAsync(peer1.IdentityId, peer2.IdentityId)` holds `Peer2`'s decrypted `DisplayName`, `StatusBio`, `Revision == 1`, and `AvatarReference`, and `Peer1`'s isolated `IBlobStorageService` cache decrypts to `Peer2.ExpectedAvatarSha256`.
       - `Peer2`'s vault and isolated blob cache identically match `Peer1`'s profile and `Peer1.ExpectedAvatarSha256`.

  3. **Phase 3 — 1:1 Bidirectional Messaging (3+ Each), Rich Mutations & Non-Retroactive Disappearing Timer**:
     - Pause `Peer2`'s drain briefly for the 1st message so we can inspect `Relay1`'s raw queued `RelayMailboxEnvelope` in `IRelayMailboxCapabilityStore` — assert **zero plaintext sender `IdentityId` or cleartext message body** in the queued ciphertext — then resume `Peer2`'s drain.
     - `Peer1` sends **3 distinct chat messages** (`m1`, `m2`, `m3`) to `Peer2`, and `Peer2` sends **3 distinct chat messages** (`r1`, `r2`, `r3`) to `Peer1` via `pair12.SendAndAwaitAsync(...)` (6 total Double Ratchet messages over Sealed Sender v1 `0x11` authorized by 16-byte UAK).
     - **Rich Chat Mutations**:
       - `await pair12.EditAndAwaitAsync(peer1, m1, "Peer1 msg 1 (edited)")` → both vaults converge on updated text and `EditedAtUnixMs != null`.
       - `await pair12.ReactAndAwaitAsync(peer2, m2, "👍")` → both vaults converge on `Peer2`'s `"👍"` reaction (`IChatService.AddReactionAsync`).
       - `await pair12.DeleteAndAwaitTombstoneAsync(peer1, m3)` → both vaults scrub original plaintext (`IsDeleted == true`, `Content` cleared).
     - **Channel Disappearing Timer (Non-Retroactive)**:
       - `await pair12.SetDisappearingTimerAndAwaitSyncAsync(peer1, timerSeconds: 1u)` (`IChatService.SetDisappearingTimerAsync`, waiting until `Peer2` ingests `ExpirationTimerUpdate`).
       - `var ephemeral12 = await pair12.SendAndAwaitAsync(peer2, "Ephemeral 1:1")` → assert `ephemeral12` has `ExpiresAtUnixMs != null` while `m1`, `m2`, `r1`, `r2`, `r3` retain `ExpiresAtUnixMs == null`.
       - Wait `1.2s` (or pass `nowUnixMs = UtcNow + 2s` after real elapsed `1.1s`) and call `await pair12.PurgeExpiredAndAssertAsync(..., expectedPurgedIds: [ephemeral12], expectedSurvivingIds: [m1, m2, r1, r2, r3])`.
       - Reset timer: `await pair12.SetDisappearingTimerAndAwaitSyncAsync(peer1, timerSeconds: null)`.

  4. **Phase 4 — `Peer3` Onboarding, Handshake With `Peer1` & Declined Peer Introduction Privacy Guard**:
     - Provision `Peer3` via `topology.Persona("Peer3").WithFileTransfersEnabled().LinkedTo(relay1).WithPublishedProfile("Reviewer", avatarSeed: 33).BuildAsync()`.
     - `Peer3` generates their `percolator://invite/...` URI and `Peer1` connects (`await topology.ConnectViaInviteUrlAsync(inviter: peer3, invitee: peer1, relay1, syncProfiles: true)`).
     - **Peer Introduction (Consent Declined Branch)**: `await DirectChatScenarioDriver.IntroduceAsync(topology, relay1, introducer: peer1, targetToIntroduce: peer3, cardRecipient: peer2, targetApproves: false)`.
     - **Assertions**: Zero `PeerIntroductionCard` is transmitted to `Peer2`, and **`Peer2` and `Peer3` remain strict non-contacts** (no 1:1 `DirectChannel` or `PeerContact` between `Peer2` and `Peer3`) entering Phase 5.

  5. **Phase 5 — Group V2 Creation (`Peer1`, `Peer2`, `Peer3`), Group Messaging & Non-Contact `Peer3` ↔ `Peer2` Profile/Avatar Sync**:
     - `var group = await topology.CreateGroupScenarioAsync(creator: peer1, relay1, "Percolator Core", initialInvitees: [peer2, peer3])` (`CreateGroupAsync` at Epoch `0` embedding `Peer1`'s signed `GroupMemberProfileCredential`, followed by `Peer2` and `Peer3` calling `AcceptGroupInvitationAsync` → `PromotePending` to Epochs `1` and `2`, each embedding their own signed `GroupMemberProfileCredential` in their structured member slot and fanning out `SignedGroupChange`).
     - `Peer1`, `Peer2`, and `Peer3` each broadcast group chat messages via `group.BroadcastAndVerifyAsync(...)` (Sealed Sender v2 MRM `0x23` → `0x22`, authorized by `GroupSendFullToken`, with lazy pairwise `SenderKeyDistributionMessage` establishment between non-contacts `Peer2` and `Peer3`).
     - **Assertions**:
       - All 3 members receive and decrypt every group message at the converged epoch.
       - **Non-Contact Co-Member Profile & Avatar Sync**: `await group.WaitForCoMemberProfilesAndAvatarsAsync()` verifies that even though `Peer2` and `Peer3` still have **zero** 1:1 `DirectChannel` (`GetDirectByPeerAsync == null`), `GroupRosterProfileSyncHost` on `Peer3` automatically fetched and decrypted `Peer2`'s `PeerProfileRecord` **and** downloaded `Peer2`'s encrypted avatar PNG into `Peer3`'s isolated blob cache matching `Peer2.ExpectedAvatarSha256` (and vice versa for `Peer2` → `Peer3`).
       - Exercise Group V2 disappearing timer: `await group.SetDisappearingTimerAndConvergeAsync(peer1, 1u)`, send one ephemeral group message, wait `1.1s` + invoke `PurgeExpiredMessagesAsync` on all 3 members to verify non-retroactive expiry while earlier group messages survive, then reset group timer to `null`.

  6. **Phase 6 — `Peer4` Onboarding, `Peer2` ↔ `Peer4` Handshake, `Peer1` Grants `Peer2` Admin & `Peer2` Invites `Peer4` Post-Genesis**:
     - Provision `Peer4` via `topology.Persona("Peer4").WithFileTransfersEnabled().LinkedTo(relay1).WithPublishedProfile("Architect", avatarSeed: 44).BuildAsync()`.
     - `Peer2` uses `Peer4`'s `percolator://invite/...` URI (`await topology.ConnectViaInviteUrlAsync(inviter: peer4, invitee: peer2, relay1, syncProfiles: true)`).
     - **Grant Admin (`ChangeMemberRoleAsync`)**: `await group.PromoteToAdminAndConvergeAsync(actorAdmin: peer1, targetMember: peer2)` (`GroupLedgerMutationKind.ModifyRole`). Assert `Peer1`, `Peer2`, and `Peer3` converge on the new epoch with `Peer2.Role == ChannelRole.Admin`.
     - **Post-Genesis Invite (`InviteGroupMemberAsync`)**: `await group.InviteAndAcceptAsync(actorAdmin: peer2, invitee: peer4)` (`GroupLedgerMutationKind.AddPending` → `GroupInvitationDto` over `Peer2` ↔ `Peer4`'s pairwise `DirectChannel` → `Peer4` `PromotePending`).
     - **Assertions**: `Peer1`, `Peer2`, `Peer3`, and `Peer4` all broadcast and receive group messages at the converged epoch.

  7. **Phase 7 — Promoted Admin `Peer2` Evicts Original Creator `Peer1`, Post-Eviction Messaging & Group-Wide `Peer4` Profile Availability**:
     - Capture `Peer1`'s pre-eviction `ZkPresentationBytes` (derived from `Peer1`'s `GroupMasterKey` / `AuthCredential`) before eviction, then execute `await group.EvictAndConvergeAsync(actorAdmin: peer2, evictedMember: peer1)` (`GroupLedgerMutationKind.DeleteMember`).
     - **Assertions**:
       - `Peer2`, `Peer3`, and `Peer4` converge on the post-eviction epoch, rotate outbound `SenderKey`s, and exchange post-eviction group messages via `group.BroadcastAndVerifyAsync(...)`.
       - **`Peer1` Exclusion**: `Peer1`'s vault contains **zero** post-eviction group messages; `Relay1` rejects `Peer1` calling `IAnonymousGroupRelayClient.FetchGroupStateAsync` with `Error.Code == "INVALID_ZK_PROOF"` (the blind relay's uniform `StatusCode.PermissionDenied` mask for failed `VerifyReadAccess`); and `Peer2`'s `IInboundIngressPipeline` rejects an injected group `SenderKey` frame from evicted `Peer1` with `Error.Code == "UNAUTHORIZED_GROUP"` before mutating ratchet state.
       - **Group-Wide `Peer4` Profile & Avatar Check**: `await group.WaitForCoMemberProfilesAndAvatarsAsync()` confirms every remaining active member (`Peer2`, non-contact `Peer3`, and `Peer4`) holds every active co-member's decrypted `PeerProfileRecord` and SHA-256-verified avatar PNG (specifically verifying non-contact `Peer3` holds `Peer4`'s profile and `Peer4.ExpectedAvatarSha256`).

  8. **Phase 8 — `Peer5` Onboarding via Approved Peer Introduction, Pre-Share Group Join (`Choice (a)`), `Peer4` File Share & `Peer5` Late Swarm Download**:
     - Provision `Peer5` via `topology.Persona("Peer5").WithFileTransfersEnabled().LinkedTo(relay1).WithPublishedProfile("Operator", avatarSeed: 55).BuildAsync()`.
     - `Peer4` connects via `Peer5`'s invite URL (`await topology.ConnectViaInviteUrlAsync(inviter: peer5, invitee: peer4, relay1, syncProfiles: true)`).
     - **Peer Introduction (Consent Approved Branch)**: `var pair25 = await DirectChatScenarioDriver.IntroduceAsync(topology, relay1, introducer: peer4, targetToIntroduce: peer5, cardRecipient: peer2, targetApproves: true)` → `Peer5` approves consent, `Peer4` forwards the `PeerIntroductionCard` to `Peer2`, `Peer2` accepts the card, `Peer5` approves `Peer2`, and `pair25` reaches `DirectChannelStatus.Active`!
     - **Pre-Share Group Join (`Choice (a)`)**: `await group.InviteAndAcceptAsync(actorAdmin: peer2, invitee: peer5)` **before** `Peer4` shares the file. Verify `Peer5` exchanges a greeting with `[Peer2, Peer3, Peer4]` and `await group.WaitForCoMemberProfilesAndAvatarsAsync()` succeeds across `[Peer2, Peer3, Peer4, Peer5]` (and assert `Peer5`'s `IPeerProfileRepository.GetByPeerIdAsync(peer5.IdentityId, peer1.IdentityId)` is `null`, confirming evicted `Peer1`'s credential was removed from the relay ledger).
     - **Group File Share**: `Peer4` shares a `1.5 MB` two-file bundle to `"Percolator Core"` via `var transfer = await topology.FileTransfer(sender: peer4, group.ChannelId, recipients: [peer2, peer3, peer5], tempRoot).WithDeterministicFile("docs/architecture.bin", 900_000, seed: 401).WithDeterministicFile("media/capture.bin", 600_000, seed: 402).InitiateAsync()`.
     - `await transfer.WaitForPendingOffersAsync(peer2, peer3, peer5)` (inbound offers wait in `TransferSessionState.PendingConsent` by default; assert evicted `Peer1` has **no** transfer session in DB).
     - `Peer2` and `Peer3` immediately accept and complete the swarm download (`await transfer.AcceptAndAwaitVerifiedSeedingAsync(peer2, peer3)`), becoming active swarm seeders on `Relay1.SwarmTrackerRegistry`.
     - **Late Swarm Download**: After `Peer2` and `Peer3` have already completed `100%` of the transfer (and optionally even after `Peer4` stops seeding or stays seeding alongside them), **`Peer5` starts downloading late**: `await transfer.AcceptAndAwaitVerifiedSeedingAsync(peer5)` — discovering active group seeders via blinded `SwarmTracker` using `RelayTransferCredential`, pulling all chunks over group-epoch-authenticated WebRTC DTLS-SCTP, and reaching `TransferSessionState.Seeding` (`IsDownloadComplete == true`).
     - **Final Assertions**: Bit-exact SHA-256 match on all files across `Peer2`, `Peer3`, and late-downloader `Peer5`; zero `.part` remnants; `await transfer.StopSeedingAndAssertCleanTeardownAsync(relay1, peer2, peer3, peer4, peer5)` confirms `ActiveConnectionCount == 0`, `SwarmTrackerRegistry` active peer count `== 0`, and zero relay disk files in `relay1.BlobStorageDirectory` beyond the 5 encrypted profile avatars.

---

### Journey 2 — `MultiDeviceAndAccountLifecycleIntegrationTests.cs`
- **Test Method**: `MultiDevice_Provisioning_ZeroRttPreKeySelfHealing_1To1AndGroupMrm_Unlink_And_DeleteAccountUuids404`
- **Scope** (covers capabilities orthogonal to single-device Journey 1, built with `PersonaSetupBuilder`, `DirectChatScenarioDriver`, and `GroupScenarioDriver`):
  1. `Alice` (`DeviceId(1)`), `Bob` (`DeviceId(1)`), and `Charlie` (`DeviceId(1)`) onboard via `PersonaSetupBuilder` to `Relay1`; `Alice` pairs with `Bob` and `Charlie`, and creates a 3-peer Group V2 via `CreateGroupScenarioAsync`.
  2. `Bob` links secondary device `Bob2` (`DeviceId(2)`) via single-use `IRelayAccountManagementClient.GetDeviceProvisioningCodeAsync` → `LinkDeviceAsync` and uploads `Bob2`'s signed `PreKeyBundle` under `Bob`'s shared account `IdentityKey` (`IK`).
  3. `Alice` sends a 1:1 message to `Bob` and `Charlie` sends a Group V2 MRM (`0x23`) message — both encounter atomic `MismatchedDevices` (`MissingDevices = [2]`), anonymously fetch and verify `Bob2`'s `SPK`/`PQSPK` against `Bob`'s pinned `IK`, establish a 0-RTT `PreKey` session (`CiphertextTypePreKey = 3`) carrying the **actual payload**, and deliver seamlessly to both `Bob1` and `Bob2` with **zero message-counter gap** on follow-up messages.
  4. `Bob1` unlinks `Bob2` (`UnlinkDeviceAsync` → `ExtraDevices = [2]` pruning on next send).
  5. `Charlie` executes `DeleteAccountAsync` (account-`IK` PoP) → verify `Relay1` purges all of `Charlie`'s device queues and PreKeys and returns `Charlie` in `unregistered_recipient_ids` (`uuids404`) on subsequent group MRM dispatch.

---

### Journey 3 — `StrictNatTransferPipeAndVaultLockIntegrationTests.cs`
- **Test Method**: `StrictNat_Tls13MtlsTransferPipeZeroDiskFallback_And_SubSecondVaultLockTeardownAndResume`
- **Scope** (covers relay-piped media fallback & file-backed vault lock lifecycle, built with `PersonaSetupBuilder` and `FileTransferBundleBuilder`):
  1. Start `Relay1` with `RelayFeatureFlags.DefaultCore | RelayFeatureFlags.SwarmTracker | RelayFeatureFlags.TransferPipe`.
  2. Provision `Alice` and `Bob` via `PersonaSetupBuilder` with **file-backed SQLite vaults** (`.WithFileBackedVault(...)`), `.WithBlockedDirectIce()`, and `.WithFileTransfersEnabled()`, then pair via `ConnectViaInviteUrlAsync`.
  3. `Alice` initiates a `1 MB` bundle via `FileTransferBundleBuilder`; direct WebRTC ICE fails deterministically (`DirectNatTraversalFailed`) and falls back to `Relay1`'s TLS 1.3 mTLS `TransferPipe`, completing with SHA-256 verification, pinned X.509 session certificates, and **zero bytes written to `Relay1.BlobStorageDirectory`**.
  4. While `Bob` is actively seeding (or mid-second-transfer), `Bob` triggers **Vault Lock** (`Stopwatch` around `await bob.DisposeAsync()`): assert active sockets drop to `0` and `Relay1.SwarmTrackerRegistry` unregisters `Bob` in **`< 1s`**, then `Bob` unlocks from the persisted SQLite vault (`TestPersonaNode.UnlockFromVaultFileAsync` + `LinkRelayAsync`) and cleanly completes a post-unlock transfer with bit-exact `SHA-256` match.

---

### Journey 4 — `MultiRelayIsolationAndOfflineRecoveryIntegrationTests.cs`
- **Test Method**: `MultiRelay_Option3AChannelAndRatchetIsolation_OfflineBuffering_And_OutboxOutageRetry`
- **Scope** (covers multi-relay topology & network outage resilience, built with `PersonaSetupBuilder` and `DirectChatScenarioDriver`):
  1. Start two independent Sovereign Relays (`RelayA`, `RelayB`). Provision `Alice` and `Bob` linked to **both** relays via `PersonaSetupBuilder` and establish separate per-relay `DirectChatScenarioDriver` pairs (`pairA`, `pairB`).
  2. Verify **Option 3A Channel & Ratchet Isolation**: `ChannelId.DeterministicForDirect(owner, peer, relayEndpoint)` yields distinct `DirectChannel`s and independent Double Ratchet sessions per relay, and messages/replies on `pairA` vs. `pairB` remain strictly isolated to their originating relay queues.
  3. Pause `Bob`'s drain loop (`StopDrainAsync`) while `Alice` queues multiple messages on `RelayA`, and stop `RelayB` (`relayB.StopAsync()`) while `Alice` sends on `pairB`: assert `Alice.WaitForOutboxRetryAsync` increments retry count cleanly without ratchet corruption, restart `RelayB` (`relayB.RestartAsync()`) and resume `Bob` (`ResumeDrainAsync`), and verify `Bob` drains all buffered and retried messages in order across both channels.

---

## 5. Ordered Execution Tickets

1. **`INT-REF-01` — Pre-Deletion Fast Unit/Endpoint Guard Audit**:
   - **Allowed Projects**: `Percolator.Domain.Tests`, `Percolator.Application.Tests`, `Percolator.Apps.Chat.Tests`, `Percolator.Apps.FileTransfer.Tests`, `Percolator.Infrastructure.Tests`.
   - Audit existing endpoint/unit suites (`AuthenticatedRelayEndpointTests`, `UnauthenticatedDeliveryEndpointTests`, `AnonymousGroupRelayEndpointTests`, `TrustedEndpointValidatorTests`, `HandshakeServiceTests`, and `Percolator.Infrastructure.Tests/Plugins/FileTransfer/`) against the right-hand column of §2.
   - Add **only** genuinely missing high-value, non-brittle `[Test]` / `[TestCase]` guards per [`unit-testing.md`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Domain.Tests/unit-testing.md) for any single-endpoint policy or security check that previously existed solely in the deleted integration files (specifically checking: closed registration, host-managed approval moderation, disabled PreKeys feature, mailbox byte quota, single-use `UploadFormToken` / `RelayTransferCredential` replay rejection, and `TransferPipe` pinned-cert mismatch rejection).
   - **Verify**: `dotnet test` on any touched unit test project passes with 0 failures.

2. **`INT-REF-02` — Harness Builders, `TestPersonaNode` Blob-Cache Isolation, Complete Deletion of 12 Legacy Scenario Files & Implementation of Journeys 1–4**:
   - **Allowed Projects**: `Percolator.ApplicationIntegrationTests` **ONLY**.
   - Apply the §3.1 `TestPersonaNode` fixes (isolated per-persona `LocalFileChunkStore` directory + `Task<PayloadId> SendChatAsync` + `ExpectedAvatarSha256` / `PublishedProfileRevision`).
   - Implement the 4 builders/drivers under `source/Percolator.ApplicationIntegrationTests/Harness/Builders/`:
     - `PersonaSetupBuilder.cs` (§3.2)
     - `DirectChatScenarioDriver.cs` (§3.3)
     - `GroupScenarioDriver.cs` (§3.4)
     - `FileTransferBundleBuilder.cs` (§3.5)
   - **Delete all 12 files** in `source/Percolator.ApplicationIntegrationTests/Scenarios/`.
   - Implement the 4 replacement test files using the builders/drivers:
     - `Scenarios/FullSystemGroupAndSwarmLifecycleIntegrationTests.cs` (Journey 1)
     - `Scenarios/MultiDeviceAndAccountLifecycleIntegrationTests.cs` (Journey 2)
     - `Scenarios/StrictNatTransferPipeAndVaultLockIntegrationTests.cs` (Journey 3)
     - `Scenarios/MultiRelayIsolationAndOfflineRecoveryIntegrationTests.cs` (Journey 4)
   - **Verify**: `dotnet test source/Percolator.ApplicationIntegrationTests/Percolator.ApplicationIntegrationTests.csproj --no-restore --verbosity minimal` passes **4/4**.

3. **`INT-REF-03` — Full-Solution Verification & QMS Hygiene Gate**:
   - Run `dotnet test source/Percolator.sln --no-restore --verbosity minimal` (`0` build errors, `0` failed tests, `0` skipped tests, `0` warnings in `Percolator.ApplicationIntegrationTests` code; `Percolator.ApplicationIntegrationTests` executes **4/4 E2E tests**).
   - Run `source/.gemini/skills/qms-implementation-review-cycle/scripts/validate-qms-compliance.ps1`.
