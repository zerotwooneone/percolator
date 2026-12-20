# Missing Features Remediation — Implementation Plan

Spec: [implementation-plan-spec](spec/implementation-plan.spec.md) — read this spec before modifying this document.

Status: `✅ done` · `🚧 in progress` · `⬜ not started` · `⛔ absorbed`

Verification Conventions:
- All unit and integration tests MUST adhere strictly to `source/Percolator.Domain.Tests/unit-testing.md` (test invariants, state transitions, error codes, and tamper/boundary cases via parameterized `[TestCase]`; zero constructor/getter/record-equality/mock-wiring bloat; 100% deterministic virtualized time).
- Any ticket modifying `Percolator.Simulator` or DI/workflow composition (`FIX-37`, `FIX-GATE-01`) MUST execute `dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay Scenarios`.
- Cross-relay privacy posture follows Signal's single-`ProfileKey`-per-persona protocol model paired with Percolator's persona isolation (`SYS-ISOLATED-PERSONAS`, `SYS-RELAY-IDENTITY-ISOLATION-WARNING`): do **not** invent custom per-relay HKDF `ProfileKey` derivation.

---

## Candidate Findings Ledger

| Finding ID | Source Ticket (`Commit`) | Severity | Category | Exact Location (`path:lines`) | Candidate Issue & Violated Invariant / Hazard | Disposition / Target `FIX-*` |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `CAND-01` | `AUDIT-01` (`fd112044`) | **High** | `Security/Privacy` | `Percolator.Domain/Channels/ValueObjects/GroupMemberProfileCredential.cs:12-34,39-68` | `ProfileKey`-grade secret material retained as plain `byte[] _profileKeyBytes` with no `ISensitiveSecret`/zeroization; `BuildSigningPayload` heap buffer containing `profileKey32` abandoned unzeroized in `CreateSigned` and `VerifySignature`. Violates `SYS-DETERMINISTIC-ZEROIZATION`, `INV-SECRET-ZEROIZATION` | `Accepted -> FIX-01` |
| `CAND-02` | `AUDIT-01` (`fd112044`) | **High** | `Security/Privacy` | `Percolator.Domain/Delivery/Hosting/RelayGroupLedger.cs:209-212,292-301,307` | `CommitMutation` accepts caller-supplied opaque `EncryptedEntriesBlob` for non-admin self-service mutations (`ModifyMemberProfile`, `PromotePending`, `DeletePending`), letting any non-admin rewrite title, timer, and rendered member roles/entries. Violates `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `SYS-GROUP-REMOVAL-KEY-ROTATION`, `HAZ-REMOVED-MEMBER-EAVESDROPPING` | `Accepted -> FIX-02A..D` |
| `CAND-03` | `AUDIT-01` (`fd112044`) | **Medium** | `Security/Privacy` | `Percolator.Domain/Channels/Model/GroupChannel.cs:67-108,238-266,459-474` | `CreateGenesis`, `PromotePendingMember`, `UpdateMemberProfileCredential`, and `Rebase` store credentials without verifying `VerifySignature` or monotonic `ProfileRevision`. Weakens `HAZ-KEY-SUBSTITUTION-MITM` | `Accepted -> FIX-03` |
| `CAND-04` | `AUDIT-01` (`fd112044`) | — | `DDD/Hex` | `Percolator.Domain/Identities/Model/IdentityProfile.cs:33-55` | `Rehydrate` is `public` vs `INV-INTERNAL-REHYDRATION` | `Dismissed` — pre-existing repo-wide convention (`GroupChannel.Rehydrate`, `RelayGroupLedger.Rehydrate` are `public` + `[EditorBrowsable(Never)]`) |
| `CAND-05` | `AUDIT-01` (`fd112044`) | **Low** | `Lazy-AI` | `Percolator.Domain/Identities/Model/IdentityProfile.cs:16,41,115` | `Rehydrate` default `profileRevision = 1` silently rolls back unpersisted revisions (e.g. `PersonaDirectoryService.RenameAsync`); `IncrementProfileRevision()` lacks domain intent | `Accepted -> FIX-04` |
| `CAND-06` | `AUDIT-01` (`fd112044`) | **Low** | `DDD/Hex` | `Percolator.Domain/Channels/Model/GroupChannel.cs:459-474` | `UpdateMemberProfileCredential` bumps `CurrentEpoch` without emitting a domain event | `Accepted -> FIX-05` |
| `CAND-07` | `AUDIT-01` (`fd112044`) | **Medium** | `Security/Privacy` | `Percolator.Domain/Channels/Model/GroupChannel.cs:571-588` | `Rebase` resurrects stale `previousCredentials` when incoming member has `null` credential and silently skips duplicate member IDs (`TryAdd`) | `Accepted -> FIX-06` |
| `CAND-08` | `AUDIT-01` (`fd112044`) | **Low** | `Lazy-AI` | `Percolator.Domain/Channels/Model/ChannelMember.cs:32`; `GroupChannel.cs:257,470` | `ChannelMember` ctor silently drops `profileCredential` for non-`Active` states; `SetProfileCredential` `DomainResult` ignored at call sites | `Accepted -> FIX-07` |
| `CAND-09` | `AUDIT-01` (`fd112044`) | — | `Security/Privacy` | `Percolator.Domain/Channels/ValueObjects/GroupMemberProfileCredential.cs:48-49` | Suspected `channelId.TryWriteBytes` vs `memberId.ToByteArray()` endianness mismatch | `Dismissed` — `GuidIdGenerator.cs:227-229` uses `bigEndian: true` for both |
| `CAND-10` | `AUDIT-01` (`fd112044`) | **Medium** | `Tests/QMS` | `Percolator.Domain.Tests/Channels/GroupChannelTests.cs` | Missing `[TestCase]` tamper matrix for `GroupMemberProfileCredential.CreateSigned` → `VerifySignature` | `Accepted -> FIX-08` |
| `CAND-11` | `AUDIT-02` (`d73f7dd9`) | **High** | `Security/Privacy` | `Percolator.Application/Ingress/InboundIngressPipeline.cs:609-616` | Pending-author catch-up fires `ReconcileFromRelayAsync` on every inbound frame with no coalescing or cooldown. Violates `SYS-PRE-CRYPTO-INGRESS-PROTECTION`, `HAZ-INGRESS-RESOURCE-EXHAUSTION` | `Accepted -> FIX-09` |
| `CAND-12` | `AUDIT-02` (`d73f7dd9`) | **High** | `DDD/Hex` | `Percolator.Application/Groups/GroupStateSynchronizer.cs:57-156` | `ReconcileFromRelayAsync` mutates and saves `GroupChannel` + `GroupCredentials` outside `IChannelLockService`. Violates `INV-CHANNEL-SERIALIZATION-GATE` | `Accepted -> FIX-10` |
| `CAND-13` | `AUDIT-02` (`d73f7dd9`) | **Medium** | `Lazy-AI` | `Percolator.Application/Groups/GroupStateSynchronizer.cs:251-262` | Empty `catch` and unchecked `IngestEndorsementsAsync` `DomainResult` hide endorsement failures | `Accepted -> FIX-11` |
| `CAND-14` | `AUDIT-02` (`d73f7dd9`) | **Medium** | `Security/Privacy` | `Percolator.Application/Groups/GroupStateSynchronizer.cs:129-153` | `GroupMemberRemovedApplicationEvent` published before persistence; `GroupCredentials` and `GroupChannel` saved non-atomically. Violates `SYS-ATOMIC-STATE-PERSISTENCE`, `HAZ-CRASH-STATE-DESYNC` | `Accepted -> FIX-12` |
| `CAND-15` | `AUDIT-02` (`d73f7dd9`) | **Medium** | `Lazy-AI` | `Percolator.Application/Groups/GroupStateSynchronizer.cs:116,158-186` | `BuildMembersFromRoster` stamps `EpochNumber.Genesis` + `UtcNow` and `FirstOrDefault()?.Id ?? default` sentinel inviter on every rebase | `Accepted -> FIX-02B` (`FIX-13` absorbed) |
| `CAND-16` | `AUDIT-02` (`d73f7dd9`) | **Medium** | `Lazy-AI` | `Percolator.Application/Ingress/InboundIngressPipeline.cs:614` | `ReconcileFromRelayAsync` `DomainResult` discarded silently | `Accepted -> FIX-09` |
| `CAND-17` | `AUDIT-02` (`d73f7dd9`) | — | `Lazy-AI` | `Percolator.Application/Ingress/InboundIngressPipeline.cs:54-103` | 22-parameter constructor | `Dismissed` — pre-existing pipeline constructor convention |
| `CAND-18` | `AUDIT-02` (`d73f7dd9`) | **Low** | `Tests/QMS` | `Percolator.Application.Tests/Ingress/AppHostPipelineTests.cs:464-531` | Missing reconcile-failure and cooldown/coalescing tests | `Accepted -> FIX-09` |
| `CAND-19` | `AUDIT-03` (`5523f198`) | **Medium** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:178-179,365-373,908-910` | Opposite dual-save ordering (`SaveGroupAsync` then `credentialsRepo.SaveAsync`) vs `GroupStateSynchronizer` with no shared transaction | `Accepted -> FIX-12` |
| `CAND-20` | `AUDIT-03` (`5523f198`) | **Medium** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:538-545,948-978` | `FanOutGroupChangeAsync` discards `SendPayloadAsync` `DomainResult` and excludes evicted member from receiving their own removal `GroupChange` | `Accepted -> FIX-14` |
| `CAND-21` | `AUDIT-03` (`5523f198`) | **Medium** | `Security/Privacy` | `Percolator.Apps.Chat/Ingress/ChatPayloadHandler.cs:310-341` | `FetchedProfileSlot.HostedRevision` ignored in `HandleProfileCapabilityAsync` | `Accepted -> FIX-15` |
| `CAND-22` | `AUDIT-03` (`5523f198`) | **Low** | `Lazy-AI` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:52,78,103` | Dead `_localDeviceContext` field and constructor parameter | `Accepted -> FIX-16` |
| `CAND-23` | `AUDIT-03` (`5523f198`) | **Low** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:367-373` | Unzeroized inline `GroupMasterKey.FromSpan` temporary in `AcceptGroupInvitationAsync` | `Accepted -> FIX-17` |
| `CAND-24` | `AUDIT-03` (`5523f198`) | **Low** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:604-627,1134-1139` | `ApplyInboundGroupChangeAsync` relies only on fail-open `IsRemovalMutation` hint instead of Signal's authoritative pre/post-reconcile active-member diff | `Accepted -> FIX-18` |
| `CAND-25` | `AUDIT-03` (`5523f198`) | **Low** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:215-226,695-706,929` | `GroupInvitationDto` key arrays and padded envelope buffer left unzeroized after `SendGroupInvitationPairwiseAsync` | `Accepted -> FIX-19` |
| `CAND-26` | `AUDIT-03` (`5523f198`) | — | `Lazy-AI` | `Percolator.Application/Sessions/PairwiseSessionEstablishment.cs` | Suspected orphaned helper | `Dismissed` — actively used by `GroupKeyDistributionService` |
| `CAND-27` | `AUDIT-03` (`5523f198`) | — | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:966-976` | Non-contact `RelayedOneToOne` fan-out delivery | `Dismissed` — verified in `PairwisePayloadSender.cs:97-107,129-146`: non-contact co-members enqueue durable `PairwisePlaintext` outbox jobs drained via GSE tokens |
| `CAND-28` | `AUDIT-04` (`01532e70`) | **High** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:206-213,665-675` | Invite consent gate fails to require `DirectChannelStatus.Active`, matching `RelayEndpoint`, and `ContactState.Active`. Violates `SYS-CONTACT-CONSENT-GATE`, `DEC-PAIRWISE-GROUP-INVITES` | `Accepted -> FIX-20` |
| `CAND-29` | `AUDIT-04` (`01532e70`) | **Medium** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:738-750` | `TryBuildLocalProfileCredentialAsync` fabricates `revision = profile?.ProfileRevision ?? 1u` when `IdentityProfile` is missing | `Accepted -> FIX-21` |
| `CAND-30` | `AUDIT-04` (`01532e70`) | **Low** | `Lazy-AI` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:125,310,714` | Silent cred-less fallback when local keys/profile are absent | `Accepted -> FIX-22` |
| `CAND-31` | `AUDIT-04` (`01532e70`) | **Medium** | `Lazy-AI` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:677-707,939-945` | `InviteGroupMemberAsync` swallows pairwise send failures and blocks invitation resend with `MEMBER_ALREADY_EXISTS` when target is already `Pending` | `Accepted -> FIX-23` |
| `CAND-32` | `AUDIT-04` (`01532e70`) | **Low** | `Lazy-AI` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:720-726` | `UpdateOwnMemberProfileAsync` commits a new epoch even when credential is unchanged | `Accepted -> FIX-24` |
| `CAND-33` | `AUDIT-04` (`01532e70`) | — | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:861` | Credential survival across non-profile mutations | `Dismissed` — superseded and guaranteed structurally by `FIX-02A` per-member relay slots |
| `CAND-34` | `AUDIT-04` (`01532e70`) | — | `Security/Privacy` | `GroupChannel.cs:352-395`; `RelayGroupLedger.cs:262-290` | `ChangeMemberRoleAsync` admin parity | `Dismissed` — both Domain and Relay enforce active-admin presenter and non-empty admin set |
| `CAND-35` | `AUDIT-04` (`01532e70`) | **Low** | `Tests/QMS` | `Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs` | Missing consent-gate rejection tests | `Accepted -> FIX-20` |
| `CAND-36` | `AUDIT-05` (`f5d7872f`) | **High** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Profiles/GroupRosterProfileSyncService.cs:102-108` | Non-contact co-member credentials accepted without owner-scoped TOFU pinning. Violates `HAZ-KEY-SUBSTITUTION-MITM`, `SYS-KEY-CHANGE-TRUST-HALT` | `Accepted -> FIX-02A` (slot isolation) + `FIX-25` (owner-scoped TOFU pin) |
| `CAND-37` | `AUDIT-05` (`f5d7872f`) | **Medium** | `DDD/Hex` | `Percolator.PluginSdk/Profiles/IProfilePorts.cs:20-50`; `GroupRosterProfileSyncService.cs:110,141-155` | `IPeerProfileRepository` and `IPeerProfileQueryService` lack `OwnerIdentityId` scoping, leaking peer profiles across local personas. Violates `SYS-ISOLATED-PERSONAS` | `Accepted -> FIX-26` |
| `CAND-38` | `AUDIT-05` (`f5d7872f`) | **Low** | `Lazy-AI` | `Percolator.Apps.Chat/Features/Profiles/GroupRosterProfileSyncService.cs:157-168` | Dead empty-URI branch, discarded `DownloadBlobAsync` `DomainResult`, and empty `catch` block | `Accepted -> FIX-27` |
| `CAND-39` | `AUDIT-05` (`f5d7872f`) | **Medium** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Profiles/ProfileSyncWorkflow.cs:142-156` | `BroadcastProfileToActiveContactsAsync` commits group credentials without ensuring the profile revision is uploaded to each group's relay and silently ignores group commit failures | `Accepted -> FIX-28` |
| `CAND-40` | `AUDIT-05` (`f5d7872f`) | **Low** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Profiles/GroupRosterProfileSyncService.cs:103` | Unscoped `_deviceRegistrationStore.GetIdentityKeyAsync(member.Id)` fallback | `Accepted -> FIX-25` |
| `CAND-41` | `AUDIT-05` (`f5d7872f`) | **Low** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Profiles/GroupRosterProfileSyncService.cs:89-169` | Unbounded per-sync fetch concurrency and lack of per-member fetch cooldown | `Accepted -> FIX-25` |
| `CAND-42` | `AUDIT-05` (`f5d7872f`) | — | `Security/Privacy` | `Percolator.Infrastructure/Transport/GrpcProfileDeliveryClient.cs:44,224-237` | Blinded profile fetch transport check | `Dismissed` — verified `UnauthenticatedDeliveryService` (`ChannelPoolKind.Unauthenticated`) |
| `CAND-43` | `AUDIT-06` (`6a589fdb`) | **Medium** | `Security/Privacy` | `Percolator.Infrastructure/Serialization/ProtobufGroupWireCodec.cs:80,122-127` | Unzeroized plaintext buffers in `ProtobufGroupWireCodec`. Violates `SYS-DETERMINISTIC-ZEROIZATION` | `Accepted -> FIX-02D` (`FIX-29` absorbed) |
| `CAND-44` | `AUDIT-06` (`6a589fdb`) | **Medium** | `Lazy-AI` | `Percolator.Infrastructure/Serialization/ProtobufGroupWireCodec.cs:134-144` | Silent credential drop and `Math.Max(1u, ...)` clamp on malformed wire data | `Accepted -> FIX-02D` (wire) + `FIX-30` (persistence) |
| `CAND-45` | `AUDIT-06` (`6a589fdb`) | **High** | `Security/Privacy` | `Percolator.Infrastructure/Transport/Endpoints/AnonymousGroupRelayEndpoint.cs:247-256` | Relay signs caller-supplied `request.ChangeActions` verbatim instead of the committed delta. Violates `SYS-GROUP-REMOVAL-KEY-ROTATION`, `INV-CHAT-SENDER-AUTH` | `Accepted -> FIX-02D` (`FIX-31` absorbed) |
| `CAND-46` | `AUDIT-06` (`6a589fdb`) | **Medium** | `Security/Privacy` | `Percolator.Infrastructure/Transport/Endpoints/AnonymousGroupRelayEndpoint.cs:39,64-129,169-264` | Missing per-field ciphertext ceilings, member-count cap, `< 64` proof guard on create/commit, and `MutationLocks` eviction. Violates `SYS-PRE-CRYPTO-INGRESS-PROTECTION` | `Accepted -> FIX-32` |
| `CAND-47` | `AUDIT-06` (`6a589fdb`) | **Low** | `Lazy-AI` | `Percolator.Infrastructure/Transport/GrpcProfileDeliveryClient.cs:69` | `response.Revision == 0` accepted without validation | `Accepted -> FIX-15` |
| `CAND-48` | `AUDIT-06` (`6a589fdb`) | **Medium** | `Tests/QMS` | `Percolator.Infrastructure.Tests/Serialization/ProtobufGroupWireCodecTests.cs` | Missing per-field codec AAD/padding/tamper tests and endpoint authorization/signature tests | `Accepted -> FIX-33` |
| `CAND-49` | `AUDIT-06` (`6a589fdb`) | — | `Security/Privacy` | `RelayGroupLedger.cs:292-301` | `ModifyMemberProfile` role-set isolation | `Dismissed` — role sets preserved; slot isolation addressed by `FIX-02A` |
| `CAND-50` | `AUDIT-06` (`6a589fdb`) | — | `DDD/Hex` | `InfrastructureServiceCollectionExtensions.cs:333` | `IGroupStateSynchronizer` `AddScoped` lifetime | `Dismissed` — matches sibling scoped pipeline registrations |
| `CAND-51` | `AUDIT-07` (`bdeae42c`+`bdb459b5`) | **Medium** | `Lazy-AI` | `Percolator.Infrastructure/Transport/Workers/GroupRosterProfileSyncHost.cs:36-43` | Silent `GetService<>()` null-drop and unhandled exceptions escaping `OnEventAsync` into `IEventSubscriber` | `Accepted -> FIX-34` |
| `CAND-52` | `AUDIT-07` (`bdeae42c`+`bdb459b5`) | **Medium** | `Lazy-AI` | `SqliteChannelRepository.cs:303-314`; `SqliteIdentityProfileRepository.cs:44,61` | Silent credential drop on partial rows and `Math.Max(1u, ...)` clamps masking corrupt revisions | `Accepted -> FIX-30` |
| `CAND-53` | `AUDIT-07` (`bdeae42c`+`bdb459b5`) | **High** | `DDD/Hex` | `Percolator.Infrastructure/Persistence/SqliteDatabaseMigrator.cs:31-51` | `CREATE TABLE IF NOT EXISTS` no-ops on added columns and restructured tables in existing vaults. Violates `DEP-INFRA-VAULT-SCHEMA-MIGRATION` | `Accepted -> FIX-35` |
| `CAND-54` | `AUDIT-07` (`bdeae42c`+`bdb459b5`) | — | `Security/Privacy` | `SqliteChannelRepository.cs:272-279,354-367` | Credential scrubbing on member removal/demotion | `Dismissed` — verified row deletion and nulling of credential columns |
| `CAND-55` | `AUDIT-07` (`bdeae42c`+`bdb459b5`) | **Low** | `Tests/QMS` | `Percolator.Infrastructure.Tests/Persistence/Vault/` | Missing `SqliteChannelRepository` credential and `SqliteRelayLedgerRepository` structured-entry round-trip tests | `Accepted -> FIX-33` |
| `CAND-56` | `AUDIT-08` (`8fd281e3`) | **High** | `Lazy-AI` | `Percolator.Simulator/Features/Topology/SimulatedPersonaHost.cs:502-507` | `PublishProfileAsync` calls `IdentityProfile.Create(...)` (`ProfileRevision = 1`), clobbering persisted revisions | `Accepted -> FIX-37` (`FIX-36` absorbed) |
| `CAND-57` | `AUDIT-08` (`8fd281e3`) | **High** | `Lazy-AI` | `ProfileSyncWorkflow.cs`; `SimulatedPersonaHost.cs:354-507`; `PersonaDirectoryService.cs:111-130` | No production workflow owns profile revision progression + relay upload + contact/group broadcast | `Accepted -> FIX-28` (workflow) + `FIX-37` (Desktop/Simulator wiring) |
| `CAND-58` | `AUDIT-08` (`8fd281e3`) | — | `DDD/Hex` | `SimulatedPersonaHost.cs:378-385` | Simulator backdoor `while` loop mutating `IdentityProfile` directly | `Accepted -> FIX-37` |
| `CAND-59` | `AUDIT-08` (`8fd281e3`) | — | `Lazy-AI` | `PersonaNodeFacade.cs:843-880` | Facade methods return `DomainResult` without redundant logging | `Dismissed` — matches `EvictGroupMemberAsync` facade convention |
| `CAND-60` | `Ledger-Review` | — | `Security/Privacy` | `ZkgroupCryptographyService.cs:160-208`; `AnonymousGroupRelayEndpoint.cs:138-156` | ZK presentation replay window | `Dismissed` — verified `VerifyPresentation` enforces 24–48h UTC-midnight `redemption_time` (tighter than Signal's `[-1d,+2d]`); pre-crypto length check stays in `FIX-32` |
| `CAND-61` | `Ledger-Review` | — | `Security/Privacy` | `AnonymousGroupRelayEndpoint.cs:266-282` | GSE endorsement TTL on eviction | `Dismissed` — 25–49h UTC-day-aligned TTL with zero group/epoch binding matches `libsignal` `endorsement_expiration.rs` by design; removal defense is sender-key rotation (`FIX-02D`, `FIX-18`) |
| `CAND-62` | `Ledger-Review` | — | `Lazy-AI` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:33,276-350,429-495,827-900` | Suspected missing `EPOCH_CONFLICT` retry loop | `Dismissed` — verified in source: `CommitGroupMutationAsync`, `AcceptGroupInvitationAsync`, and `DeclineGroupInvitationAsync` all loop up to `MaxEpochConflictRetries = 3`, calling `ReconcileFromRelayAsync` on `EPOCH_CONFLICT` |

---

## Architecture

| Layer | Type | Location | Lifetime |
| :--- | :--- | :--- | :--- |
| `Domain` | `EncryptedFieldBytes` | `source/Percolator.Domain/Delivery/ValueObjects/EncryptedFieldBytes.cs` | Value Object |
| `Domain` | `RelayMemberEntry` | `source/Percolator.Domain/Delivery/Hosting/RelayGroupLedgerModels.cs` | Value Object |
| `Domain` | `RelayPendingMemberEntry` | `source/Percolator.Domain/Delivery/Hosting/RelayGroupLedgerModels.cs` | Value Object |
| `Domain` | `RelayMutationDelta` (+ 8 sealed variants) | `source/Percolator.Domain/Delivery/Hosting/RelayGroupLedgerModels.cs` | Value Object |
| `Domain` | `RelayAppliedMutation` | `source/Percolator.Domain/Delivery/Hosting/RelayGroupLedgerModels.cs` | Value Object |
| `Domain` | `MemberProfileUpdatedEvent` | `source/Percolator.Domain/Channels/Events/MemberProfileUpdatedEvent.cs` | Domain Event |
| `Application` | `IGroupReconcileGate` / `GroupReconcileGate` | `source/Percolator.Application/Groups/GroupReconcileGate.cs` | `Singleton` |
| `Application` | `IGroupStatePersistenceUnit` | `source/Percolator.Application/Ports/IGroupStatePersistenceUnit.cs` | `Scoped` |
| `Application` | `IdentityPinOutcome` / `IPeerIdentityKeyPinStore` | `source/Percolator.Application/Ports/IPeerIdentityKeyPinStore.cs` | `Scoped` |
| `Apps.Chat` | `PublishOwnProfileCommand` | `source/Percolator.Apps.Chat/Features/Profiles/IProfileSyncWorkflow.cs` | Command Record |
| `Infrastructure` | `RelayLedgerActiveMemberEntity` | `source/Percolator.Infrastructure/Persistence/Entities/RelayEntities.cs` | EF Entity |
| `Infrastructure` | `RelayLedgerPendingMemberEntity` | `source/Percolator.Infrastructure/Persistence/Entities/RelayEntities.cs` | EF Entity |
| `Infrastructure` | `PeerIdentityKeyPinEntity` | `source/Percolator.Infrastructure/Persistence/Entities/CoreEntities.cs` | EF Entity |
| `Infrastructure` | `SqliteGroupStatePersistenceUnit` | `source/Percolator.Infrastructure/Persistence/Repositories/SqliteGroupStatePersistenceUnit.cs` | `Scoped` |
| `Infrastructure` | `SqlitePeerIdentityKeyPinStore` | `source/Percolator.Infrastructure/Persistence/Repositories/SqlitePeerIdentityKeyPinStore.cs` | `Scoped` |

---

## Tickets

### FIX-01 ✅ — Domain: `GroupMemberProfileCredential` Secret Zeroization, Stack Signing & Fixed-Time Equality

- **Addresses Findings:** `CAND-01`
- **Files:**
  - `Modify` `source/Percolator.Domain/Channels/ValueObjects/GroupMemberProfileCredential.cs` (implement `ISensitiveSecret` + `IEquatable<GroupMemberProfileCredential>`, zero-heap signing payload)
  - `Modify` `source/Percolator.Domain/Channels/Model/ChannelMember.cs` (`MarkInvited` L54, `MarkDeclined` L66, `MarkExpired` L78, `SetProfileCredential` L93-102: zeroize replaced credential)
  - `Modify` `source/Percolator.Domain/Channels/Model/GroupChannel.cs` (`RemoveMember` L341: zeroize removed member credential)
- **Contract / Mechanism:**
  ```csharp
  public sealed class GroupMemberProfileCredential : ISensitiveSecret, IEquatable<GroupMemberProfileCredential>
  {
      public const int SigningPayloadLength = 92; // 24B "PercolatorGroupProfileV1" + 16B ChannelId + 16B MemberId + 32B ProfileKey + 4B BE Revision
      private static ReadOnlySpan<byte> DomainSeparator => "PercolatorGroupProfileV1"u8;

      private readonly byte[] _profileKeyBytes;
      private readonly byte[] _signatureBytes;
      private bool _disposed;

      public IdentityKey IdentityPublicKey { get; }
      public uint ProfileRevision { get; }
      public bool IsDisposed => _disposed;
      public ReadOnlySpan<byte> ProfileKeySpan { get { ObjectDisposedException.ThrowIf(_disposed, this); return _profileKeyBytes; } }
      public ReadOnlySpan<byte> CredentialSignatureSpan { get { ObjectDisposedException.ThrowIf(_disposed, this); return _signatureBytes; } }

      public static void WriteSigningPayload(
          ChannelId channelId,
          PublicIdentityId memberId,
          ReadOnlySpan<byte> profileKey32,
          uint profileRevision,
          Span<byte> destination92);

      public void Zeroize(); // CryptographicOperations.ZeroMemory(_profileKeyBytes); CryptographicOperations.ZeroMemory(_signatureBytes); _disposed = true;
      public void Dispose(); // Zeroize();
      public bool Equals(GroupMemberProfileCredential? other); // FixedTimeEquals on _profileKeyBytes and _signatureBytes + IdentityPublicKey.Equals + ProfileRevision ==
  }
  ```
  1. Remove heap-allocating `BuildSigningPayload`; in `CreateSigned` and `VerifySignature`, allocate `Span<byte> payload = stackalloc byte[SigningPayloadLength];` and clear `CryptographicOperations.ZeroMemory(payload)` inside a `finally` block. Also zeroize the 16-byte `memberIdBytes` temporary (`Span<byte> memberBytes = stackalloc byte[16]` via `memberId.TryWriteBytes(memberBytes)`).
  2. In `ChannelMember.SetProfileCredential`, `MarkInvited`, `MarkDeclined`, and `MarkExpired`, if `ProfileCredential is not null && !ReferenceEquals(ProfileCredential, next)`, call `ProfileCredential.Zeroize()` before assigning `next` (`null` or replacement). In `GroupChannel.RemoveMember`, call `memberToRemove.ProfileCredential?.Zeroize()`.
- **Verify:** `dotnet test source/Percolator.Domain.Tests --no-restore --filter "FullyQualifiedName~GroupChannel"`
- **Verified:** `dotnet test source/Percolator.Domain.Tests --no-restore --filter "FullyQualifiedName~GroupChannel"` — Passed: 42, Failed: 0, Skipped: 0.
- **QMS:** `SYS-DETERMINISTIC-ZEROIZATION`, `INV-SECRET-ZEROIZATION`, `HAZ-POST-LOCK-MEMORY-RESIDUE`

---

### FIX-02A ⬜ — Domain: Signal-V2 Structured `RelayGroupLedger` State, Provenance & Per-Delta Authorization

- **Addresses Findings:** `CAND-02` (Domain), `CAND-15` (provenance), `CAND-36` (per-member slot isolation)
- **Files:**
  - `Create` `source/Percolator.Domain/Delivery/ValueObjects/EncryptedFieldBytes.cs`
  - `Create` `source/Percolator.Domain/Delivery/Hosting/RelayGroupLedgerModels.cs`
  - `Modify` `source/Percolator.Domain/Delivery/Hosting/RelayGroupLedger.cs` (replace monolithic `EncryptedRosterBlob` + caller role-set replacement with structured fields and typed delta application)
  - `Modify` `source/Percolator.Domain/Delivery/ValueObjects/EncryptedEntriesBlob.cs` (`Delete` once `FIX-02D` removes final references; keep untouched in `FIX-02A` only if still referenced by `Application`/`Infrastructure` until `FIX-02D`)
  - `Modify` `source/Percolator.Domain.Tests/Delivery/RelayGroupLedgerTests.cs`
- **Contract / Mechanism:**
  ```csharp
  namespace Percolator.Domain.Delivery.ValueObjects;

  public sealed class EncryptedFieldBytes : IEquatable<EncryptedFieldBytes>
  {
      public int Length => _bytes.Length;
      public ReadOnlySpan<byte> Span => _bytes;
      public static EncryptedFieldBytes FromSpan(ReadOnlySpan<byte> bytes); // throws ArgumentException if empty
      public bool Equals(EncryptedFieldBytes? other);
  }
  ```
  ```csharp
  namespace Percolator.Domain.Delivery.Hosting;

  public sealed record RelayMemberEntry(
      UuidCiphertextBytes UuidCiphertext,
      ChannelRole Role,
      EpochNumber JoinedAtEpoch,
      DateTimeOffset JoinedAtUtc,
      EncryptedFieldBytes? EncryptedProfileCredential);

  public sealed record RelayPendingMemberEntry(
      UuidCiphertextBytes UuidCiphertext,
      ChannelRole Role,
      UuidCiphertextBytes AddedByCiphertext,
      DateTimeOffset InvitedAtUtc);

  public abstract record RelayMutationDelta(GroupLedgerMutationKind Kind)
  {
      public sealed record AddPending(UuidCiphertextBytes TargetCiphertext, ChannelRole Role)
          : RelayMutationDelta(GroupLedgerMutationKind.AddPending);
      public sealed record PromotePending(EncryptedFieldBytes? EncryptedProfileCredential)
          : RelayMutationDelta(GroupLedgerMutationKind.PromotePending);
      public sealed record DeletePending(UuidCiphertextBytes TargetCiphertext)
          : RelayMutationDelta(GroupLedgerMutationKind.DeletePending);
      public sealed record DeleteMember(UuidCiphertextBytes TargetCiphertext)
          : RelayMutationDelta(GroupLedgerMutationKind.DeleteMember);
      public sealed record ModifyRole(UuidCiphertextBytes TargetCiphertext, ChannelRole NewRole)
          : RelayMutationDelta(GroupLedgerMutationKind.ModifyRole);
      public sealed record SetTitle(EncryptedFieldBytes EncryptedTitle)
          : RelayMutationDelta(GroupLedgerMutationKind.ModifyTitle);
      public sealed record SetDisappearingTimer(EncryptedFieldBytes EncryptedDisappearingTimer)
          : RelayMutationDelta(GroupLedgerMutationKind.ModifyTimer);
      public sealed record SetOwnProfileCredential(EncryptedFieldBytes? EncryptedProfileCredential)
          : RelayMutationDelta(GroupLedgerMutationKind.ModifyMemberProfile);
  }

  public sealed record RelayAppliedMutation(
      GroupLedgerMutationKind Kind,
      EpochNumber BaseEpoch,
      EpochNumber NewEpoch,
      UuidCiphertextBytes ActorCiphertext,
      UuidCiphertextBytes? TargetCiphertext = null,
      ChannelRole? NewRole = null);
  ```
  1. `RelayGroupLedger` properties: `EncryptedFieldBytes EncryptedTitle`, `EncryptedFieldBytes EncryptedDisappearingTimer`, `IReadOnlyDictionary<UuidCiphertextBytes, RelayMemberEntry> ActiveMembers`, `IReadOnlyDictionary<UuidCiphertextBytes, RelayPendingMemberEntry> PendingMembers`, plus derived sets `AdminUuidCiphertexts`, `ActiveUuidCiphertexts`, `PendingUuidCiphertexts`.
  2. `CreateGenesis(ChannelId channelId, PublicIdentityId relayIdentityId, EncryptedFieldBytes encryptedTitle, EncryptedFieldBytes encryptedDisappearingTimer, EncryptedFieldBytes? creatorEncryptedProfile, IReadOnlyList<(UuidCiphertextBytes InviteeCiphertext, ChannelRole Role)> initialPendingMembers, ZkGroupPublicParams publicParams, ZkPresentationBytes creatorPresentation, ServerSecretParamsBytes serverSecretParams, IZkGroupVerifier zkVerifier, IDateTimeProvider timeProvider)`:
     - Verifies `creatorPresentation` → `creatorAciCiphertext`.
     - Seeds `ActiveMembers` with **only** `creatorAciCiphertext` (`ChannelRole.Admin`, `EpochNumber.Genesis`, `timeProvider.UtcNow`, `creatorEncryptedProfile`). Rejects any `initialPendingMembers` entry whose ciphertext equals `creatorAciCiphertext` (`CREATOR_CANNOT_BE_PENDING`) or duplicates another pending entry (`DUPLICATE_PENDING_MEMBER`), or exceeds `GroupChannel.MaxGroupMembers` (`MAX_GROUP_CAPACITY_EXCEEDED`).
  3. `CommitMutation(EpochNumber baseEpoch, RelayMutationDelta delta, ZkPresentationBytes presentation, ServerSecretParamsBytes serverSecretParams, IZkGroupVerifier zkVerifier, IDateTimeProvider timeProvider)` returns `DomainResult<RelayAppliedMutation>`:
     - `baseEpoch != CurrentEpoch` → `EPOCH_CONFLICT`.
     - Verifies `presentation` → `presenter`.
     - `AddPending(target, role)`: requires `presenter` is active `Admin` (`UNAUTHORIZED_MUTATION`), `target` not in `ActiveMembers` or `PendingMembers` (`MEMBER_ALREADY_EXISTS`), total `ActiveMembers.Count + PendingMembers.Count < GroupChannel.MaxGroupMembers` (`MAX_GROUP_CAPACITY_EXCEEDED`). Inserts `RelayPendingMemberEntry(target, role, presenter, timeProvider.UtcNow)`. Returns `RelayAppliedMutation` with `TargetCiphertext = target`, `NewRole = role`.
     - `PromotePending(encCred)`: requires `PendingMembers.TryGetValue(presenter, out var pending)` (`UNAUTHORIZED_MUTATION`). Removes from `PendingMembers`, inserts `RelayMemberEntry(presenter, pending.Role, CurrentEpoch.Next(), timeProvider.UtcNow, encCred)` — **preserving `pending.Role`** (no self-escalation to `Admin`). Returns `RelayAppliedMutation` with `TargetCiphertext = presenter`, `NewRole = pending.Role`.
     - `DeletePending(target)`: requires `PendingMembers.ContainsKey(target)` (`MEMBER_NOT_FOUND`) and (`target.Equals(presenter)` or `presenter` is active `Admin`, else `UNAUTHORIZED_MUTATION`). Removes `target` from `PendingMembers`. Returns `RelayAppliedMutation` with `TargetCiphertext = target`, `NewRole = null`.
     - `DeleteMember(target)`: requires `ActiveMembers.TryGetValue(target, out var victim)` (`MEMBER_NOT_FOUND`), (`target.Equals(presenter)` or `presenter` is active `Admin`, else `UNAUTHORIZED_MUTATION`), and if `victim.Role == ChannelRole.Admin`, remaining active admin count `>= 1` (`CANNOT_REMOVE_LAST_ADMIN`). Removes `target` from `ActiveMembers`. Returns `RelayAppliedMutation` with `TargetCiphertext = target`, `NewRole = null`.
     - `ModifyRole(target, newRole)`: requires `presenter` is active `Admin` (`UNAUTHORIZED_MUTATION`), `ActiveMembers.TryGetValue(target, out var targetEntry)` (`MEMBER_NOT_ACTIVE`), and if `targetEntry.Role == ChannelRole.Admin && newRole != ChannelRole.Admin`, remaining active admin count `>= 1` (`LAST_ADMIN_CANNOT_BE_DEMOTED`). Updates `targetEntry` with `Role = newRole`. Returns `RelayAppliedMutation` with `TargetCiphertext = target`, `NewRole = newRole`.
     - `SetTitle(encTitle)`: requires `presenter` is active `Admin` (`UNAUTHORIZED_MUTATION`); replaces `EncryptedTitle` only. Returns `RelayAppliedMutation` with `TargetCiphertext = null`, `NewRole = null`.
     - `SetDisappearingTimer(encTimer)`: requires `presenter` is active `Admin` (`UNAUTHORIZED_MUTATION`); replaces `EncryptedDisappearingTimer` only. Returns `RelayAppliedMutation` with `TargetCiphertext = null`, `NewRole = null`.
     - `SetOwnProfileCredential(encCred)`: requires `ActiveMembers.TryGetValue(presenter, out var ownEntry)` (`UNAUTHORIZED_MUTATION`); updates **only** `ActiveMembers[presenter]` with `EncryptedProfileCredential = encCred`. Returns `RelayAppliedMutation` with `TargetCiphertext = presenter`, `NewRole = null`.
  4. `Rehydrate(ChannelId channelId, PublicIdentityId relayIdentityId, EpochNumber epoch, EncryptedFieldBytes encryptedTitle, EncryptedFieldBytes encryptedDisappearingTimer, ZkGroupPublicParams publicParams, IEnumerable<RelayMemberEntry> activeMembers, IEnumerable<RelayPendingMemberEntry> pendingMembers, DateTimeOffset lastUpdatedUtc)` validates at least one active admin and disjoint active/pending keys.
  5. **Scoped build rule (`FIX-02A` .. `FIX-02C`):** Run `dotnet test` ONLY against `Percolator.Domain.Tests` (and `Application.Tests` in `FIX-02B`, `Apps.Chat.Tests` in `FIX-02C`). Do **not** edit `Percolator.Infrastructure` or run full-solution `Percolator.sln` builds until `FIX-02D` updates the Infrastructure adapters.
- **Verify:** `RelayGroupLedgerTests.cs` — `dotnet test source/Percolator.Domain.Tests --no-restore --filter "FullyQualifiedName~RelayGroupLedger"`
- **QMS:** `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `SYS-GROUP-REMOVAL-KEY-ROTATION`, `HAZ-REMOVED-MEMBER-EAVESDROPPING`, `DEC-PARTITIONED-RELAY-LEDGER`, `INV-AGGREGATE-ENCAPSULATION`

---

### FIX-02B ⬜ — Application: Per-Field `IGroupWireCodec`, Structured Relay Client Port & `GroupStateSynchronizer` (absorbs `FIX-13`)

- **Addresses Findings:** `CAND-02` (Application), `CAND-15` (provenance — absorbs `FIX-13`)
- **Dependencies:** `FIX-02A`
- **Files:**
  - `Modify` `source/Percolator.Application/Ports/IGroupWireCodec.cs` (replace monolithic `EncryptRoster`/`DecryptRoster` with epoch-independent, padded, slot-AAD-bound per-field operations)
  - `Modify` `source/Percolator.Application/Ports/IAnonymousGroupRelayClient.cs` (structured genesis, typed delta commit, structured snapshot)
  - `Modify` `source/Percolator.Application/Groups/GroupStateSynchronizer.cs` (inject `IZkGroupCryptoOperations` + `ICryptoEngine`; decrypt structured snapshot and `UuidCiphertextBytes` with real provenance)
  - `Modify` `source/Percolator.Application.Tests/Ingress/AppHostPipelineTests.cs` (update `GroupStateSynchronizer` / fake codec / fake relay client setups if instantiated directly)
- **Contract / Mechanism:**
  ```csharp
  namespace Percolator.Application.Ports;

  public sealed record GroupChangeActionsDocument(
      GroupLedgerMutationKind MutationKind,
      EpochNumber BaseRevision,
      EpochNumber NewRevision,
      UuidCiphertextBytes ActorCiphertext,
      UuidCiphertextBytes? TargetCiphertext = null,
      ChannelRole? NewRole = null);

  public interface IGroupWireCodec
  {
      EncryptedFieldBytes EncryptTitle(string title, BlobKey blobKey, ChannelId channelId);
      DomainResult<string> DecryptTitle(EncryptedFieldBytes ciphertext, BlobKey blobKey, ChannelId channelId);

      EncryptedFieldBytes EncryptDisappearingTimer(uint? timerSeconds, BlobKey blobKey, ChannelId channelId);
      DomainResult<uint?> DecryptDisappearingTimer(EncryptedFieldBytes ciphertext, BlobKey blobKey, ChannelId channelId);

      EncryptedFieldBytes EncryptMemberProfile(
          GroupMemberProfileCredential credential,
          BlobKey blobKey,
          ChannelId channelId,
          UuidCiphertextBytes memberCiphertext);

      DomainResult<GroupMemberProfileCredential> DecryptMemberProfile(
          EncryptedFieldBytes ciphertext,
          BlobKey blobKey,
          ChannelId channelId,
          UuidCiphertextBytes memberCiphertext);

      GroupChangeActionsBytes SerializeChangeActions(RelayAppliedMutation applied);
      DomainResult<GroupChangeActionsDocument> DeserializeChangeActions(GroupChangeActionsBytes actions);
      DomainResult<GroupChangeActionsDocument> DeserializeSignedChangeActions(SignedGroupChangeBytes signedChange);
      DomainResult<GroupChangeActionsDocument> VerifyAndDeserializeSignedChangeActions(
          SignedGroupChangeBytes signedChange,
          ChannelId channelId,
          IdentityKey relaySigningPublicKey,
          ICryptoEngine cryptoEngine);
  }
  ```
  ```csharp
  namespace Percolator.Application.Ports;

  public sealed record CreateGroupRelayRequest(
      ChannelId ChannelId,
      RelayEndpoint RelayEndpoint,
      ZkGroupPublicParams PublicParams,
      ZkPresentationBytes AuthPresentation,
      EncryptedFieldBytes EncryptedTitle,
      EncryptedFieldBytes EncryptedDisappearingTimer,
      EncryptedFieldBytes? CreatorEncryptedProfile,
      IReadOnlyList<(UuidCiphertextBytes InviteeCiphertext, ChannelRole Role)> InitialPendingMembers);

  public sealed record ApplyGroupChangeRelayRequest(
      ChannelId ChannelId,
      RelayEndpoint RelayEndpoint,
      EpochNumber ExpectedRevision,
      ZkPresentationBytes AuthPresentation,
      RelayMutationDelta Delta);

  public sealed record GroupStateRelaySnapshot(
      EpochNumber Revision,
      ZkGroupPublicParams PublicParams,
      EncryptedFieldBytes EncryptedTitle,
      EncryptedFieldBytes EncryptedDisappearingTimer,
      IReadOnlyList<RelayMemberEntry> ActiveMembers,
      IReadOnlyList<RelayPendingMemberEntry> PendingMembers,
      GroupSendEndorsementsResponseBytes? GroupSendEndorsements);
  ```
  1. Remove `RosterMembershipStatus` and `RosterEntry` from `IGroupWireCodec.cs`.
  2. Add `IZkGroupCryptoOperations zkGroupCrypto` and `ICryptoEngine cryptoEngine` to `GroupStateSynchronizer` constructor.
  3. Add static/instance helper `HydrateMembersFromSnapshot(ChannelId channelId, GroupMasterKey masterKey, BlobKey blobKey, GroupStateRelaySnapshot snapshot, IZkGroupCryptoOperations zkGroupCrypto, IGroupWireCodec wireCodec, ICryptoEngine cryptoEngine)` returning `DomainResult<(string Title, uint? TimerSeconds, IReadOnlyList<ChannelMember> Members)>`:
     - Decrypts `EncryptedTitle` (`DecryptTitle`) and `EncryptedDisappearingTimer` (`DecryptDisappearingTimer`).
     - For each `RelayMemberEntry` in `snapshot.ActiveMembers`: calls `zkGroupCrypto.DecryptAci(masterKey, entry.UuidCiphertext)` (fail closed on failure); if `entry.EncryptedProfileCredential is not null`, calls `wireCodec.DecryptMemberProfile(..., entry.UuidCiphertext)` (fail closed on decode failure) and verifies `cred.VerifySignature(channelId, memberId, cryptoEngine)` (if invalid signature, zeroizes `cred` and returns `DomainError("INVALID_MEMBER_CREDENTIAL", ...)`). Constructs `new ChannelMember(memberId, entry.Role, new MembershipState.Active(entry.JoinedAtEpoch, entry.JoinedAtUtc), cred)`.
     - For each `RelayPendingMemberEntry` in `snapshot.PendingMembers`: calls `zkGroupCrypto.DecryptAci(masterKey, pending.UuidCiphertext)` (fail closed on `IsFailure`) and `var inviterResult = zkGroupCrypto.DecryptAci(masterKey, pending.AddedByCiphertext)` (returning `DomainError("INVALID_INVITER_ID", ...)` if `inviterResult.IsFailure || !inviterResult.Value.IsValid`), then constructs `new ChannelMember(inviteeId, pending.Role, new MembershipState.Invited(inviterResult.Value, pending.InvitedAtUtc))`.
  4. **Scoped build rule:** Run `dotnet test` ONLY against `Percolator.Application.Tests` until `FIX-02D`.
- **Verify:** `dotnet test source/Percolator.Application.Tests --no-restore`
- **QMS:** `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `INV-AGGREGATE-ENCAPSULATION`, `SYS-RESULT-DRIVEN-INGRESS`

---

### FIX-02C ⬜ — Apps.Chat: `GroupLifecycleService` Commits Structured Per-Field Deltas

- **Addresses Findings:** `CAND-02` (Apps.Chat)
- **Dependencies:** `FIX-02A`, `FIX-02B`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`CreateGroupAsync` L151-175, `AcceptGroupInvitationAsync` L276-350, `DeclineGroupInvitationAsync` L429-496, `EvictGroupMemberAsync` L520-536, `RenameGroupAsync` L550-566, `SetGroupDisappearingTimerAsync` L576-595, `ChangeMemberRoleAsync` L629-645, `InviteGroupMemberAsync` L677-689, `UpdateOwnMemberProfileAsync` L710-735, `CommitGroupMutationAsync` L804-920; delete `BuildRoleCiphertextSets` and `RoleCiphertextSets`)
  - `Modify` `source/Percolator.Apps.Chat.Tests/TestDoubles/FakeAnonymousGroupRelayClient.cs` (use `RelayGroupLedger` in-memory with `FakeZkGroupVerifier` + `ServerSecretParamsBytes.FromSpan(new byte[64])` to enforce real structured deltas in unit tests)
  - `Modify` `source/Percolator.Apps.Chat.Tests/TestDoubles/GroupLifecycleTestDoubles.cs` (`FakeGroupWireCodec` implementing per-field `IGroupWireCodec` with AAD checks; update `FakeZkProofEngine` + add `FakeZkGroupVerifier : IZkGroupVerifier`)
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs`
- **Contract / Mechanism:**
  1. **Test doubles (`GroupLifecycleTestDoubles.cs` & `FakeAnonymousGroupRelayClient.cs`):**
     - In `FakeZkProofEngine.ReceiveAuthCredential` (L95): write `aci.TryWriteBytes(bytes.AsSpan(32, 16))` (matching `FakeZkGroupCryptoOperations.EncryptAci` L57).
     - In `FakeZkProofEngine.PresentAuthCredential` (L100-111): write `bytes[0] = 0x01`, `credential.Span.Slice(32, 16)` to `bytes[1..17]`, and `groupMasterKey.Span.Slice(0, 16)` to `bytes[17..33]` so `bytes[0..65]` matches `FakeZkGroupCryptoOperations.EncryptAci(groupMasterKey, aci)` byte-for-byte.
     - Add `public sealed class FakeZkGroupVerifier : IZkGroupVerifier` in `GroupLifecycleTestDoubles.cs` whose `VerifyPresentation` validates `presentation.Length >= 65 && presentation.Span[0] == 0x01` and returns `UuidCiphertextBytes.FromSpan(presentation.Span.Slice(0, 65))`, and pass it with `ServerSecretParamsBytes.FromSpan(new byte[64])` to `RelayGroupLedger.CreateGenesis` / `CommitMutation` inside `FakeAnonymousGroupRelayClient`.
  2. `CreateGroupAsync`: encrypts `EncryptedTitle = _wireCodec.EncryptTitle(group.Name, material.BlobKey, channelId)`, `EncryptedDisappearingTimer = _wireCodec.EncryptDisappearingTimer(group.DisappearingMessageTimerSeconds, material.BlobKey, channelId)`, optional `CreatorEncryptedProfile` (bound to `_zkGroupCrypto.EncryptAci(material.MasterKey, command.CreatorId)`), and builds `InitialPendingMembers` from `group.PendingMembers` (`(_zkGroupCrypto.EncryptAci(material.MasterKey, m.Id), m.Role)`).
  3. `AcceptGroupInvitationAsync`: hydrates group from `FetchGroupStateAsync` via `GroupStateSynchronizer.HydrateMembersFromSnapshot`, calls `group.PromotePendingMember(...)`, encrypts only `accepterCredential` (if non-null) bound to `_zkGroupCrypto.EncryptAci(masterKey, command.AccepterId)`, and sends `new RelayMutationDelta.PromotePending(encCred)`.
  4. `DeclineGroupInvitationAsync`: computes `selfCiphertext = _zkGroupCrypto.EncryptAci(masterKey, command.DeclinerId)` and sends `new RelayMutationDelta.DeletePending(selfCiphertext)`.
  5. `CommitGroupMutationAsync`: change signature to accept `Func<GroupChannel, GroupMasterKey, BlobKey, DomainResult<RelayMutationDelta>> mutateAndBuildDelta`:
     - `EvictGroupMemberAsync` → `new RelayMutationDelta.DeleteMember(_zkGroupCrypto.EncryptAci(mk, command.TargetMemberId))`
     - `RenameGroupAsync` → `new RelayMutationDelta.SetTitle(_wireCodec.EncryptTitle(g.Name, bk, g.Id))`
     - `SetGroupDisappearingTimerAsync` → `new RelayMutationDelta.SetDisappearingTimer(_wireCodec.EncryptDisappearingTimer(g.DisappearingMessageTimerSeconds, bk, g.Id))`
     - `ChangeMemberRoleAsync` → `new RelayMutationDelta.ModifyRole(_zkGroupCrypto.EncryptAci(mk, command.TargetMemberId), command.NewRole)`
     - `InviteGroupMemberAsync` → `new RelayMutationDelta.AddPending(_zkGroupCrypto.EncryptAci(mk, command.InviteeId), command.Role)`
     - `UpdateOwnMemberProfileAsync` → `new RelayMutationDelta.SetOwnProfileCredential(_wireCodec.EncryptMemberProfile(cred, bk, g.Id, _zkGroupCrypto.EncryptAci(mk, command.ActorId)))`
  6. **Scoped build rule:** Run `dotnet test` ONLY against `Percolator.Apps.Chat.Tests` until `FIX-02D`.
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`
- **QMS:** `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `INV-AGGREGATE-ENCAPSULATION`

---

### FIX-02D ⬜ — Infrastructure: Structured Protos, Padded/Zeroized Per-Field Codec, Relay Notary Signing & Relational SQLite Ledger (absorbs `FIX-29`, `FIX-31`)

- **Addresses Findings:** `CAND-02` (Infrastructure), `CAND-43` (codec zeroization — absorbs `FIX-29`), `CAND-44` (wire fail-loud), `CAND-45` (relay notary signature — absorbs `FIX-31`)
- **Dependencies:** `FIX-02A`, `FIX-02B`, `FIX-02C`
- **Files:**
  - `Delete` `source/Percolator.Domain/Delivery/ValueObjects/EncryptedEntriesBlob.cs`
  - `Modify` `source/Percolator.Infrastructure/Protos/anonymous_group.proto`
  - `Modify` `source/Percolator.Infrastructure/Protos/group_wire.proto`
  - `Modify` `source/Percolator.Infrastructure/Serialization/ProtobufGroupWireCodec.cs`
  - `Modify` `source/Percolator.Infrastructure/Transport/Endpoints/AnonymousGroupRelayEndpoint.cs`
  - `Modify` `source/Percolator.Infrastructure/Transport/GrpcAnonymousGroupRelayClient.cs`
  - `Modify` `source/Percolator.Infrastructure/Persistence/Entities/RelayEntities.cs` (`RelayLedgerEpochEntity`, replace `RelayLedgerRoleCiphertextEntity` with `RelayLedgerActiveMemberEntity` & `RelayLedgerPendingMemberEntity`)
  - `Modify` `source/Percolator.Infrastructure/Persistence/PercolatorDbContext.cs` (L46-47, L382-402)
  - `Modify` `source/Percolator.Infrastructure/Persistence/Repositories/SqliteRelayLedgerRepository.cs`
  - `Modify` `source/Percolator.ApplicationIntegrationTests/Harness/TestRelayServer.cs` (if referencing `RelayGroupLedger` / `AnonymousGroupRelayEndpoint`)
  - `Modify` `source/Percolator.Infrastructure.Tests/Serialization/ProtobufGroupWireCodecTests.cs`
  - `Modify` `source/Percolator.Infrastructure.Tests/Transport/Endpoints/AnonymousGroupRelayEndpointTests.cs`
- **Contract / Mechanism:**
  1. **`ProtobufGroupWireCodec` per-field binary/AEAD layout (Signal `encrypt_blob_with_padding` parity + epoch-independent slot-bound AAD + deterministic zeroization):**
     - Wire ciphertext format for all 3 fields: `nonce12 || aes256GcmCiphertext || tag16` where `nonce12` is filled via `RandomNumberGenerator.Fill(nonce)` on every call (never deterministic).
     - **AAD layout (epoch-independent so untouched fields survive subsequent epoch bumps):**
       - Title (`17` bytes): `channelIdBytes16 || 0x01`
       - DisappearingTimer (`17` bytes): `channelIdBytes16 || 0x02`
       - MemberProfile (`82` bytes): `channelIdBytes16 || 0x03 || memberUuidCiphertext65`
     - **Title plaintext (Signal `encrypt_blob_with_padding` 4-byte BE padding header, bucketed to 256-byte multiples, max padded plaintext `2048` bytes / max UTF-8 `2044` bytes → ciphertext range `284..2076` bytes):** UTF-8 encode `title`; compute `paddedContentLen = ((4 + utf8Len + 255) / 256) * 256`, `paddingLen = (uint)(paddedContentLen - 4 - utf8Len)`; write `[u32_be paddingLen || utf8Bytes || zeroPadding]`. Zeroize plaintext buffer in `finally` on both encrypt and decrypt. Reject invalid `paddingLen` or empty/whitespace decoded title with `TITLE_DECODE_FAILED`.
     - **DisappearingTimer plaintext (constant 5 bytes → constant 33-byte ciphertext, leaking zero enabled/disabled state):** `[0x00, 0, 0, 0, 0]` when `null`; `[0x01, u32_le seconds]` when `HasValue` (reject flag `> 1`, non-zero trailing bytes when flag `0`, or invalid `DisappearingMessageTimerRules` on decrypt with `TIMER_DECODE_FAILED`). Zeroize `stackalloc`/temporary buffer in `finally`.
     - **MemberProfile plaintext (constant 132 bytes → constant 160-byte ciphertext, zero protobuf heap copies):** `profileKey32 (0..32) || identityPublicKey32 (32..64) || u32_le profileRevision (64..68) || credentialSignature64 (68..132)`. On decrypt, require exact decrypted length `== 132` and `profileRevision >= 1` (no `Math.Max` clamping; return `MEMBER_PROFILE_DECODE_FAILED` on any violation). Zeroize decrypted `byte[]` in `finally` immediately after constructing `GroupMemberProfileCredential`.
     - **`VerifyAndDeserializeSignedChangeActions`:** parses `GroupChange`, requires `change.ServerSignature.Length == 64`, decodes `GroupChangeActions` (`doc`), builds `payload = channelId16 || u32_le doc.NewRevision.Value || change.Actions.Span`, and verifies `cryptoEngine.VerifyEd25519Signature(relaySigningPublicKey, payload, change.ServerSignature.Span)` — returning `DomainError("INVALID_SERVER_SIGNATURE", "GroupChange relay notary signature failed verification.")` on mismatch.
  2. **`group_wire.proto` (`GroupChangeActions` & `GroupChange`):**
     ```protobuf
     message GroupChangeActions {
       int32 mutation_kind = 1;
       uint32 base_revision = 2;
       uint32 new_revision = 3;
       bytes actor_uuid_ciphertext = 4;  // 65 bytes
       bytes target_uuid_ciphertext = 5; // 65 bytes when TargetCiphertext != null, else empty
       int32 new_role = 6;               // (int)NewRole when NewRole.HasValue, else 0; bool has_new_role = 7
       bool has_new_role = 7;
     }
     message GroupChange {
       bytes actions = 1;
       bytes server_signature = 2; // 64-byte Relay Ed25519 signature over (channelId16 || u32_le new_revision || actions)
     }
     ```
  3. **`anonymous_group.proto`, `AnonymousGroupRelayEndpoint` & `GrpcAnonymousGroupRelayClient`:**
     ```protobuf
     message GenesisPendingMemberProto {
       bytes uuid_ciphertext = 1; // 65 bytes
       int32 role = 2;            // server stamps AddedBy = verified creator ciphertext & InvitedAtUtc = server clock
     }
     message ActiveMemberProto {
       bytes uuid_ciphertext = 1;
       int32 role = 2;
       uint32 joined_at_epoch = 3;
       int64 joined_at_unix_ms = 4;
       bytes encrypted_profile_credential = 5; // empty or 160 bytes
     }
     message PendingMemberProto {
       bytes uuid_ciphertext = 1;
       int32 role = 2;
       bytes added_by_uuid_ciphertext = 3;
       int64 invited_at_unix_ms = 4;
     }
     message CreateGroupRequest {
       bytes conversation_id = 1;
       bytes zk_public_params = 2;
       bytes zk_presentation_proof = 3;
       bytes encrypted_title = 4;
       bytes encrypted_disappearing_timer = 5;
       bytes creator_encrypted_profile = 6;
       repeated GenesisPendingMemberProto initial_pending_members = 7;
     }
     message CreateGroupResponse {
       bool created = 1;
       uint32 current_epoch = 2;
       bytes group_send_endorsements_response = 3;
     }
     message CommitRosterMutationRequest {
       bytes conversation_id = 1;
       uint32 base_epoch = 2;
       bytes zk_presentation_proof = 3;
       GroupMutationAction mutation_action = 4;
       bytes target_uuid_ciphertext = 5; // 65 bytes for AddPending/DeletePending/DeleteMember/ModifyRole; empty otherwise
       int32 role = 6;                   // ChannelRole for AddPending/ModifyRole
       bytes encrypted_field = 7;        // Title/Timer/Profile ciphertext for ModifyTitle/ModifyTimer/PromotePending/ModifyMemberProfile
     }
     message CommitRosterMutationResponse {
       bool committed = 1;
       uint32 new_revision = 2;
       bytes change_actions = 3;                  // server-constructed serialized GroupChangeActions
       bytes server_signature = 4;                // 64-byte Ed25519 signature over (channelId16 || u32_le new_revision || change_actions)
       bytes group_send_endorsements_response = 5;
     }
     message FetchGroupStateResponse {
       uint32 current_epoch = 1;
       bytes zk_public_params = 2;
       bytes encrypted_title = 3;
       bytes encrypted_disappearing_timer = 4;
       repeated ActiveMemberProto active_members = 5;
       repeated PendingMemberProto pending_members = 6;
       bytes group_send_endorsements_response = 7;
     }
     ```
     - `AnonymousGroupRelayEndpoint` injects `IGroupWireCodec`, translates `CommitRosterMutationRequest` to `RelayMutationDelta` (**empty-bytes mapping:** `creator_encrypted_profile.IsEmpty ? null : EncryptedFieldBytes.FromSpan(...)` in `CreateGroup`, and `encrypted_field.IsEmpty ? null : EncryptedFieldBytes.FromSpan(...)` for `PromotePending` / `ModifyMemberProfile`; require non-empty `encrypted_title`/`encrypted_disappearing_timer` on `CreateGroup` and non-empty `encrypted_field` on `ModifyTitle`/`ModifyTimer`, rejecting missing required fields or unexpected non-empty `target_uuid_ciphertext`/`encrypted_field` with `StatusCode.InvalidArgument`), calls `ledger.CommitMutation(...)` → `applied`, serializes `changeActions = _wireCodec.SerializeChangeActions(applied).Span.ToArray()`, signs `channelId16 || u32_le applied.NewEpoch.Value || changeActions` via `SignGroupChangeAsync`, and returns `CommitRosterMutationResponse`.
     - `GrpcAnonymousGroupRelayClient.ApplyGroupChangeAsync` packs `new GroupChange { Actions = response.ChangeActions, ServerSignature = response.ServerSignature }.ToByteArray()` into `SignedGroupChangeBytes` (matching existing L122-134).
     - *(Atomic ticket note: `ProtobufGroupWireCodec`, `AnonymousGroupRelayEndpoint`, `GrpcAnonymousGroupRelayClient`, and `SqliteRelayLedgerRepository` all live in `Percolator.Infrastructure.csproj` and must update together so the assembly compiles and tests pass.)*
  4. **Relational SQLite schema (`DEC-RELATIONAL-OVER-JSON`):**
     - `RelayLedgerEpochEntity` (`relay_ledger_epochs`): replace `EncryptedRosterBlob` with `byte[] EncryptedTitle` and `byte[] EncryptedDisappearingTimer`.
     - Replace `RelayLedgerRoleCiphertextEntity` (`relay_ledger_role_ciphertexts`) with:
       - `RelayLedgerActiveMemberEntity` (`relay_ledger_active_members`, PK `(ChannelId, UuidCiphertext)`): `Guid ChannelId`, `byte[] UuidCiphertext` (65B), `int Role`, `uint JoinedAtEpoch`, `DateTimeOffset JoinedAtUtc`, `byte[]? EncryptedProfileCredential`.
       - `RelayLedgerPendingMemberEntity` (`relay_ledger_pending_members`, PK `(ChannelId, UuidCiphertext)`): `Guid ChannelId`, `byte[] UuidCiphertext` (65B), `int Role`, `byte[] AddedByCiphertext` (65B), `DateTimeOffset InvitedAtUtc`.
     - Inject `IGroupWireCodec` into `AnonymousGroupRelayEndpoint` (already registered as `AddSingleton<IGroupWireCodec, ProtobufGroupWireCodec>()`).
- **Verify:** `dotnet build source/Percolator.sln --no-restore` and `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~AnonymousGroupRelayEndpoint|FullyQualifiedName~ProtobufGroupWireCodec"`
- **QMS:** `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `SYS-GROUP-REMOVAL-KEY-ROTATION`, `SYS-DETERMINISTIC-ZEROIZATION`, `SYS-PAYLOAD-LENGTH-PADDING`, `INV-CHAT-SENDER-AUTH`, `DEC-RELATIONAL-OVER-JSON`

---

### FIX-03 ⬜ — Domain: Verify Credential Signature, Actor Binding & Anti-Rollback on `GroupChannel`

- **Addresses Findings:** `CAND-03`
- **Dependencies:** `FIX-02B`, `FIX-02C`
- **Files:**
  - `Modify` `source/Percolator.Domain/Channels/Model/GroupChannel.cs` (`CreateGenesis` L67-109, `PromotePendingMember` L238-266, `UpdateMemberProfileCredential` L459-474, `Rebase` L515-603)
  - `Modify` `source/Percolator.Application/Groups/GroupStateSynchronizer.cs` (`Rebase` call site — pass `_cryptoEngine`)
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`CreateGroupAsync`, `AcceptGroupInvitationAsync`, `UpdateOwnMemberProfileAsync` call sites — pass `_cryptoEngine`)
  - `Modify` `source/Percolator.Domain.Tests/Channels/GroupChannelTests.cs`
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Profiles/GroupRosterProfileSyncServiceTests.cs`
- **Contract / Mechanism:**
  ```csharp
  public static DomainResult<GroupChannel> CreateGenesis(
      ChannelId id,
      PublicIdentityId creatorId,
      string name,
      IDateTimeProvider timeProvider,
      RelayEndpoint? relayEndpoint = null,
      IEnumerable<PublicIdentityId>? initialInvitees = null);

  public static DomainResult<GroupChannel> CreateGenesis(
      ChannelId id,
      PublicIdentityId creatorId,
      string name,
      GroupMemberProfileCredential creatorProfileCredential,
      ICryptoEngine cryptoEngine,
      IDateTimeProvider timeProvider,
      RelayEndpoint? relayEndpoint = null,
      IEnumerable<PublicIdentityId>? initialInvitees = null);

  public DomainResult PromotePendingMember(
      PublicIdentityId memberId,
      IDateTimeProvider timeProvider);

  public DomainResult PromotePendingMember(
      PublicIdentityId memberId,
      GroupMemberProfileCredential profileCredential,
      ICryptoEngine cryptoEngine,
      IDateTimeProvider timeProvider);

  public DomainResult UpdateMemberProfileCredential(
      PublicIdentityId actorId,
      GroupMemberProfileCredential credential,
      ICryptoEngine cryptoEngine,
      IDateTimeProvider timeProvider);

  public DomainResult Rebase(
      EpochNumber newEpoch,
      IEnumerable<ChannelMember> currentMembers,
      ICryptoEngine cryptoEngine,
      IDateTimeProvider timeProvider,
      string? title = null,
      bool updateDisappearingTimer = false,
      uint? disappearingMessageTimerSeconds = null);
  ```
  1. Zero nullable `ICryptoEngine?` parameters: every overload accepting a `GroupMemberProfileCredential` (and `Rebase`) takes a required non-null `ICryptoEngine` (`ArgumentNullException.ThrowIfNull(cryptoEngine)`) and verifies `cred.VerifySignature(Id, memberId, cryptoEngine)`, returning `DomainResult.Failure(new DomainError("INVALID_CREDENTIAL_SIGNATURE", "Member profile credential signature verification failed."))` before mutating state.
  2. In `UpdateMemberProfileCredential`, if `member.ProfileCredential is { } existing && credential.ProfileRevision < existing.ProfileRevision`, return `DomainResult.Failure(new DomainError("STALE_PROFILE_REVISION", "Cannot downgrade member profile credential revision."))`.
- **Verify:** `GroupChannelTests.cs` — `dotnet test source/Percolator.Domain.Tests --no-restore --filter "FullyQualifiedName~GroupChannel"`
- **QMS:** `HAZ-KEY-SUBSTITUTION-MITM`, `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `INV-AGGREGATE-ENCAPSULATION`

---

### FIX-04 ⬜ — Domain: `IdentityProfile` Required `Rehydrate` Revision, `Rename` Mutator & `AdvanceProfileRevision`

- **Addresses Findings:** `CAND-05`
- **Files:**
  - `Modify` `source/Percolator.Domain/Identities/Model/IdentityProfile.cs` (L34-55, L115)
  - `Modify` `source/Percolator.Infrastructure/Persistence/Repositories/SqliteIdentityProfileRepository.cs` (L37-44, L54-61)
  - `Modify` `source/Percolator.Desktop/Common/Services/PersonaDirectoryService.cs` (`RenameAsync` L125-129: replace `IdentityProfile.Rehydrate` with `existing.Rename(trimmed)`)
  - `Modify` `source/Percolator.Desktop/Common/Services/ExchangeDirectoryService.cs` (`RenameAsync` L141-145: replace `IdentityProfile.Rehydrate` with `existing.Rename(trimmed)`)
  - `Modify` `source/Percolator.Simulator/Features/Topology/SimulatedPersonaHost.cs` (L382: call `AdvanceProfileRevision()`)
  - `Modify` `source/Percolator.Desktop.Tests/Common/DirectoryServiceTests.cs` (L34: pass `profileRevision: 1`)
  - `Modify` `source/Percolator.Infrastructure.Tests/Architecture/ArchitectureBoundaryTests.cs` (L84-97: pass `profileRevision: 1`)
  - `Modify` `source/Percolator.Domain.Tests/Identities/IdentityProfileTests.cs`
- **Contract / Mechanism:**
  ```csharp
  [EditorBrowsable(EditorBrowsableState.Never)]
  public static IdentityProfile Rehydrate(
      PublicIdentityId id,
      string displayName,
      IdentityRole role,
      IdentityState state,
      DateTimeOffset createdAtUtc,
      DateTimeOffset? disabledAtUtc,
      uint profileRevision);

  public DomainResult Rename(string newDisplayName); // fails INVALID_DISPLAY_NAME if null/whitespace; trims and sets DisplayName without resetting ProfileRevision
  public uint AdvanceProfileRevision() => ++ProfileRevision;
  ```
- **Verify:** `dotnet test source/Percolator.Domain.Tests --no-restore --filter "FullyQualifiedName~IdentityProfile"` and `dotnet test source/Percolator.Desktop.Tests --no-restore --filter "FullyQualifiedName~DirectoryService"`
- **QMS:** `INV-AGGREGATE-ENCAPSULATION`, `SYS-ATOMIC-STATE-PERSISTENCE`

---

### FIX-05 ⬜ — Domain: Emit `MemberProfileUpdatedEvent` from `GroupChannel.UpdateMemberProfileCredential`

- **Addresses Findings:** `CAND-06`
- **Dependencies:** `FIX-03`
- **Files:**
  - `Create` `source/Percolator.Domain/Channels/Events/MemberProfileUpdatedEvent.cs`
  - `Modify` `source/Percolator.Domain/Channels/Model/GroupChannel.cs` (`UpdateMemberProfileCredential` ~L472)
  - `Modify` `source/Percolator.Domain.Tests/Channels/GroupChannelTests.cs`
- **Contract / Mechanism:**
  ```csharp
  namespace Percolator.Domain.Channels.Events;

  public sealed record MemberProfileUpdatedEvent(
      ChannelId ChannelId,
      PublicIdentityId MemberId,
      uint ProfileRevision,
      EpochNumber Epoch,
      DateTimeOffset OccurredOnUtc) : IDomainEvent;
  ```
  1. In `GroupChannel.UpdateMemberProfileCredential`, after `CurrentEpoch = CurrentEpoch.Next(); LastActivityUtc = timeProvider.UtcNow;`, call `AddDomainEvent(new MemberProfileUpdatedEvent(Id, actorId, credential.ProfileRevision, CurrentEpoch, LastActivityUtc));`.
- **Verify:** `GroupChannelTests.cs` — `dotnet test source/Percolator.Domain.Tests --no-restore --filter "FullyQualifiedName~GroupChannel"`
- **QMS:** `DEC-AGGREGATE-EVENTS`, `INV-RECORD-EVENT-ENFORCEMENT`, `INV-AGGREGATE-ENCAPSULATION`

---

### FIX-06 ⬜ — Domain: Authoritative `GroupChannel.Rebase` Credentials & Duplicate-Member Rejection

- **Addresses Findings:** `CAND-07`
- **Dependencies:** `FIX-03`
- **Files:**
  - `Modify` `source/Percolator.Domain/Channels/Model/GroupChannel.cs` (`Rebase` L537-589)
  - `Modify` `source/Percolator.Domain.Tests/Channels/GroupChannelTests.cs`
- **Contract / Mechanism:**
  1. Validate `rosterList.Count <= MaxGroupMembers` (`MAX_GROUP_CAPACITY_EXCEEDED`) and check for duplicate `member.Id` across `rosterList` **before** mutating `_members`, returning `DomainResult.Failure(new DomainError("DUPLICATE_MEMBER", $"Duplicate member {member.Id} in rebased roster."))` on any duplicate.
  2. Remove `previousCredentials` resurrection completely: Signal's relay member slot is authoritative. Before clearing `_members`, zeroize any existing `ProfileCredential` instances that are not reference-equal to the incoming member's `ProfileCredential`, then populate `_members` and `_membersById` verbatim from `rosterList`.
- **Verify:** `GroupChannelTests.cs` — `dotnet test source/Percolator.Domain.Tests --no-restore --filter "FullyQualifiedName~GroupChannel"`
- **QMS:** `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `SYS-DETERMINISTIC-ZEROIZATION`, `INV-AGGREGATE-ENCAPSULATION`

---

### FIX-07 ⬜ — Domain: `ChannelMember` Non-Active Credential Guard & Checked `SetProfileCredential`

- **Addresses Findings:** `CAND-08`
- **Dependencies:** `FIX-03`
- **Files:**
  - `Modify` `source/Percolator.Domain/Channels/Model/ChannelMember.cs` (ctor L22-33)
  - `Modify` `source/Percolator.Domain/Channels/Model/GroupChannel.cs` (`PromotePendingMember` L255-258, `UpdateMemberProfileCredential` L470)
  - `Modify` `source/Percolator.Domain.Tests/Channels/GroupChannelTests.cs`
- **Contract / Mechanism:**
  1. In `ChannelMember` constructor: if `profileCredential is not null && state is not MembershipState.Active`, throw `new ArgumentException("Only active members may carry a profile credential.", nameof(profileCredential))`.
  2. In `GroupChannel.PromotePendingMember` and `GroupChannel.UpdateMemberProfileCredential`: check `var setCred = member.SetProfileCredential(...); if (setCred.IsFailure) return setCred;`.
- **Verify:** `GroupChannelTests.cs` — `dotnet test source/Percolator.Domain.Tests --no-restore --filter "FullyQualifiedName~GroupChannel"`
- **QMS:** `INV-AGGREGATE-ENCAPSULATION`

---

### FIX-08 ⬜ — Domain.Tests: `GroupMemberProfileCredential` Tamper Matrix (`[TestCase]`)

- **Addresses Findings:** `CAND-10`
- **Files:**
  - `Create` `source/Percolator.Domain.Tests/Channels/GroupMemberProfileCredentialTests.cs`
- **Contract / Mechanism:**
  1. Following `source/Percolator.Domain.Tests/unit-testing.md` Rule A, write one `[Test]` round-trip verification and one `[TestCase]` tamper matrix (`WrongChannelId`, `WrongMemberId`, `MutatedProfileKey`, `MutatedRevision`, `MutatedSignature`) asserting `VerifySignature(...)` returns `false`, plus one `[Test]` asserting `Zeroize()` clears key bytes and throws `ObjectDisposedException` on `ProfileKeySpan`. Zero constructor/getter tests.
- **Verify:** `dotnet test source/Percolator.Domain.Tests --no-restore --filter "FullyQualifiedName~GroupMemberProfileCredentialTests"`
- **QMS:** `HAZ-KEY-SUBSTITUTION-MITM`, `SYS-DETERMINISTIC-ZEROIZATION`

---

### FIX-09 ⬜ — Application: Coalesced & Cooldown-Bounded Pending-Author Reconcile in `InboundIngressPipeline`

- **Addresses Findings:** `CAND-11`, `CAND-16`, `CAND-18`
- **Files:**
  - `Create` `source/Percolator.Application/Groups/GroupReconcileGate.cs`
  - `Modify` `source/Percolator.Application/Ingress/InboundIngressPipeline.cs` (ctor + `ProcessGroupAsync` L608-616: inject `IGroupReconcileGate` and `ILogger<InboundIngressPipeline>`)
  - `Modify` `source/Percolator.Infrastructure/DependencyInjection/InfrastructureServiceCollectionExtensions.cs` (`AddTransportInfrastructure` ~L333: `services.AddSingleton<IGroupReconcileGate, GroupReconcileGate>();`)
  - `Modify` `source/Percolator.Application.Tests/Ingress/AppHostPipelineTests.cs`
- **Contract / Mechanism:**
  ```csharp
  namespace Percolator.Application.Groups;

  public interface IGroupReconcileGate
  {
      ValueTask<DomainResult> ExecuteCoalescedAsync(
          ChannelId channelId,
          PublicIdentityId localOwnerId,
          Func<CancellationToken, ValueTask<DomainResult>> reconcileAction,
          CancellationToken ct = default);
  }
  ```
  1. `GroupReconcileGate` takes `IDateTimeProvider` and optional `TimeSpan? attemptCooldown = null` (defaults to `TimeSpan.FromSeconds(5)`). Keyed by `(ChannelId, PublicIdentityId)`:
     - Coalesces concurrent in-flight calls onto the single active `Task<DomainResult>`.
     - Stamps `lastCompletedAtUtc = _timeProvider.UtcNow` in `finally` on **every** completed reconcile attempt (both `IsSuccess` and `IsFailure`), suppressing any further pending-author catch-up attempts for `(ChannelId, PublicIdentityId)` while `_timeProvider.UtcNow < lastCompletedAtUtc + _cooldown` and returning `DomainResult.Failure(new DomainError("RECONCILE_COOLDOWN_ACTIVE", "Pending-author group reconcile is in cooldown."))`. (If the reconcile promoted the author to `Active`, subsequent frames pass the `ActiveMembers` check at `InboundIngressPipeline.cs:611` without entering the pending-author branch; if the author is still `Pending` on the relay, gating every attempt prevents `N` sequential pending frames from forcing `N` relay fetches.)
  2. In `InboundIngressPipeline.ProcessGroupAsync`: call `_groupReconcileGate.ExecuteCoalescedAsync(group.ChannelId, group.RecipientIdentityId, token => _groupStateSynchronizer.ReconcileFromRelayAsync(group.ChannelId, group.RecipientIdentityId, token), ct)`. If `reconcileResult.IsFailure && reconcileResult.Error.Code != "RECONCILE_COOLDOWN_ACTIVE"`, log `_logger.LogWarning("Pending-author group reconcile failed for channel {ChannelId}: {ErrorCode} - {ErrorDescription}", group.ChannelId, reconcileResult.Error.Code, reconcileResult.Error.Description)`. Reload `groupChannel` only when `reconcileResult.IsSuccess`.
- **Verify:** `AppHostPipelineTests.cs` (coalesced single call during cooldown + failure logged and frame rejected `UNAUTHORIZED_GROUP`) — `dotnet test source/Percolator.Application.Tests --no-restore --filter "FullyQualifiedName~AppHostPipeline"`
- **QMS:** `SYS-PRE-CRYPTO-INGRESS-PROTECTION`, `HAZ-INGRESS-RESOURCE-EXHAUSTION`, `DEC-RESULT-ORIENTED-HOTPATH`

---

### FIX-10 ⬜ — Application: Serialize `GroupStateSynchronizer.ReconcileFromRelayAsync` Under `IChannelLockService`

- **Addresses Findings:** `CAND-12`
- **Files:**
  - `Modify` `source/Percolator.Application/Groups/GroupStateSynchronizer.cs` (ctor + `ReconcileFromRelayAsync` L57-156: inject `IChannelLockService`)
  - `Modify` `source/Percolator.Application.Tests/Ingress/AppHostPipelineTests.cs` (update `GroupStateSynchronizer` ctor call sites)
- **Contract / Mechanism:**
  1. Inject `IChannelLockService channelLockService` into `GroupStateSynchronizer`.
  2. Perform network `AcquireAuthCredentialAsync` and `FetchGroupStateAsync` **before** acquiring the channel lock (using the initial unlocked read of `group.RelayEndpoint` and `credentials`), then acquire `using (await _channelLockService.AcquireLockAsync(channelId, ct).ConfigureAwait(false))` and **re-load** `group` and `credentials` inside the lock. Re-check `if (snapshot.Revision.Value <= group.CurrentEpoch.Value)` inside the lock before hydrating, rebasing, and persisting.
- **Verify:** `dotnet test source/Percolator.Application.Tests --no-restore`
- **QMS:** `INV-CHANNEL-SERIALIZATION-GATE`, `SYS-ATOMIC-STATE-PERSISTENCE`

---

### FIX-11 ⬜ — Application: Surface Endorsement-Ingestion Failures in `GroupStateSynchronizer`

- **Addresses Findings:** `CAND-13`
- **Files:**
  - `Modify` `source/Percolator.Application/Groups/GroupStateSynchronizer.cs` (ctor + `TryIngestEndorsementsAsync` L239-263: inject `ILogger<GroupStateSynchronizer>`)
  - `Modify` `source/Percolator.Application.Tests/Ingress/AppHostPipelineTests.cs` (pass `NullLogger<GroupStateSynchronizer>.Instance`)
- **Contract / Mechanism:**
  1. Check `var ingestResult = await _endorsementCoordinator.IngestEndorsementsAsync(...); if (ingestResult.IsFailure) _logger.LogWarning("Group-send endorsement ingestion for group {ChannelId} failed with {ErrorCode}: {ErrorDescription}", groupId, ingestResult.Error.Code, ingestResult.Error.Description);`.
  2. In `catch (Exception ex) when (ex is not OperationCanceledException)`, log `_logger.LogWarning(ex, "Group-send endorsement ingestion for group {ChannelId} failed unexpectedly.", groupId);` (matching `GroupLifecycleService.cs:1011-1025`).
- **Verify:** `dotnet test source/Percolator.Application.Tests --no-restore`
- **QMS:** `SYS-RESULT-DRIVEN-INGRESS`, `DEC-RESULT-ORIENTED-HOTPATH`

---

### FIX-12 ⬜ — Application & Infrastructure: Atomic `(GroupChannel, GroupCredentials)` Persistence Unit & Post-Save Event Ordering

- **Addresses Findings:** `CAND-14`, `CAND-19`
- **Files:**
  - `Create` `source/Percolator.Application/Ports/IGroupStatePersistenceUnit.cs`
  - `Create` `source/Percolator.Infrastructure/Persistence/Repositories/SqliteGroupStatePersistenceUnit.cs`
  - `Modify` `source/Percolator.Infrastructure/DependencyInjection/InfrastructureServiceCollectionExtensions.cs` (`AddAuthenticatedPersistence`: `services.AddSingleton<IGroupStatePersistenceUnit, SqliteGroupStatePersistenceUnit>();`)
  - `Modify` `source/Percolator.Application/Groups/GroupStateSynchronizer.cs` (inject `IGroupStatePersistenceUnit`; persist atomically **before** publishing `GroupMemberRemovedApplicationEvent` and `GroupRosterSynchronizedApplicationEvent`)
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (inject `IGroupStatePersistenceUnit`; replace dual saves at `CreateGroupAsync` L178-179, `AcceptGroupInvitationAsync` L365-373, and `CommitGroupMutationAsync` L908-910)
  - `Modify` `source/Percolator.Application.Tests/Ingress/AppHostPipelineTests.cs` + `source/Percolator.Apps.Chat.Tests/TestDoubles/GroupLifecycleTestDoubles.cs` + `source/Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs` (provide `InMemoryGroupStatePersistenceUnit`)
- **Contract / Mechanism:**
  ```csharp
  namespace Percolator.Application.Ports;

  public interface IGroupStatePersistenceUnit
  {
      Task SaveGroupAndCredentialsAsync(
          GroupChannel group,
          GroupCredentials credentials,
          CancellationToken ct = default);
  }
  ```
  1. `SqliteGroupStatePersistenceUnit` takes `IDbContextFactory<PercolatorDbContext>`, opens a single `PercolatorDbContext`, begins an explicit transaction (`BeginTransactionAsync(ct)`), upserts both the `GroupChannel` entities (`chat_channels`, `chat_channel_members`, `chat_channel_payloads` — sharing internal mapping helper on `SqliteChannelRepository`) and `VaultGroupCredentialEntity` (`vault_group_credentials`), calls `SaveChangesAsync(ct)` + `CommitAsync(ct)`.
  2. In `GroupStateSynchronizer.ReconcileFromRelayAsync`: compute `removedMemberIds` before saving, call `credentials.UpdateEpoch(snapshot.Revision)` + `await _persistenceUnit.SaveGroupAndCredentialsAsync(group, credentials, ct)`, and **only after** `SaveGroupAndCredentialsAsync` succeeds publish `GroupMemberRemovedApplicationEvent` followed by `GroupRosterSynchronizedApplicationEvent`.
- **Verify:** `dotnet test source/Percolator.Application.Tests --no-restore` and `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`
- **QMS:** `SYS-ATOMIC-STATE-PERSISTENCE`, `DEC-OUTBOX-FIRST`, `HAZ-CRASH-STATE-DESYNC`

---

### FIX-13 ⛔ — Absorbed into `FIX-02B`: Roster-Member Provenance

- **Addresses Findings:** `CAND-15`
- **Status:** Absorbed into `FIX-02A` + `FIX-02B` (`RelayMemberEntry` and `RelayPendingMemberEntry` carry relay-authoritative `JoinedAtEpoch`, `JoinedAtUtc`, `AddedByCiphertext`, and `InvitedAtUtc`).
- **QMS:** `SYS-GROUP-MEMBERSHIP-LIFECYCLE`

---

### FIX-14 ⬜ — Application & Apps.Chat: Observable `SignedGroupChange` Fan-Out & Signal GSE Evicted-Member Removal Delivery

- **Addresses Findings:** `CAND-20`
- **Files:**
  - `Modify` `source/Percolator.Application/Services/GroupSendEndorsementCoordinator.cs` (`IngestEndorsementsAsync` L44-113, `PrepareEndorsementsAsync` L184-225: retain non-expired single-member endorsements for recently removed members; add `HasValidSingleMemberEndorsement(ChannelId channelId, PublicIdentityId localOwnerId, PublicIdentityId memberId)`)
  - `Modify` `source/Percolator.Application/Egress/PairwisePayloadSender.cs` (ctor + `SendPairwisePayloadAsync` L97-107: inject `GroupSendEndorsementCoordinator`; permit group-relay 1:1 control route when sender is active in `groupChannel` and either `targetId` is active or `_endorsementCoordinator.HasValidSingleMemberEndorsement(context.ChannelId, context.SenderIdentityId, targetId)`)
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`EvictGroupMemberAsync` L537-547, `FanOutGroupChangeAsync` L948-978)
  - `Modify` `source/Percolator.Application.Tests` / `source/Percolator.Apps.Chat.Tests` (`PairwisePayloadSender` ctor call sites + `GroupLifecycleServiceTests.cs`)
- **Contract / Mechanism:**
  1. Note: `PairwisePayloadSender` already enqueues durable `OutboxJob`s (`DEC-OUTBOX-FIRST`), and `CommitGroupMutationAsync` already implements `MaxEpochConflictRetries = 3` (`CAND-62` dismissed).
  2. **Signal Groups V2 non-contact removal delivery:** In Signal, an evicted member — even a non-contact co-member with no 1:1 `DirectChannel` — receives the `SignedGroupChange` removal notice via the sender's pre-removal `GroupSendEndorsement` (while being excluded from all future `BuildCombinedTokenAsync` group MRM broadcasts and rotated `SenderKey`s).
     - In `GroupSendEndorsementCoordinator`: maintain a per-`(ChannelId, PublicIdentityId OwnerId)` `Dictionary<PublicIdentityId, (GroupSendEndorsementBytes Endorsement, ulong ExpirationEpochSeconds)>` of removed-member endorsements preserved when `IngestEndorsementsAsync` replaces `entry.PerMember`. Prune entries where `ExpirationEpochSeconds <= nowEpochSeconds` on every `IngestEndorsementsAsync` and `PrepareEndorsementsAsync` call, and cap map size per `(ChannelId, OwnerId)` at `GroupChannel.MaxGroupMembers` (`1000`, evicting earliest-expiring entry on overflow). Expose `bool HasValidSingleMemberEndorsement(ChannelId channelId, PublicIdentityId localOwnerId, PublicIdentityId memberId)` and allow `BuildSingleMemberTokenAsync` (1:1 outbox drain only — **never** `BuildCombinedTokenAsync`) to consult that retained endorsement when `entry.PerMember` does not contain `memberId`.
     - In `PairwisePayloadSender.SendPairwisePayloadAsync` (L97-107): allow the non-contact group route when `groupChannel.ActiveMembers.Any(m => m.Id == context.SenderIdentityId) && (groupChannel.ActiveMembers.Any(m => m.Id == targetId) || _endorsementCoordinator.HasValidSingleMemberEndorsement(context.ChannelId, context.SenderIdentityId, targetId))`.
  3. Extend `FanOutGroupChangeAsync(GroupChannel group, PublicIdentityId senderId, SignedGroupChangeBytes signedChange, CancellationToken ct, PublicIdentityId? removedMemberId = null)` to fan out `GroupChangeDto` over `group.Id` (`DeliveryRoute.RelayedOneToOne`, `default(DeviceId)`) to `group.ActiveMembers` **plus** `removedMemberId` (when non-null and `!= senderId`), checking `SendPayloadAsync`'s `DomainResult` and logging `_logger.LogWarning(...)` on any failure.
- **Verify:** `GroupLifecycleServiceTests.cs` (evicting a non-contact member stages `GroupChangeDto` to remaining active members **and** the evicted member + invalidates sender key) — `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`
- **QMS:** `DEC-OUTBOX-FIRST`, `SYS-GROUP-REMOVAL-KEY-ROTATION`, `HAZ-REMOVED-MEMBER-EAVESDROPPING`

---

### FIX-15 ⬜ — Apps.Chat & Infrastructure: Enforce `FetchedProfileSlot.HostedRevision` Anti-Rollback & Floor

- **Addresses Findings:** `CAND-21`, `CAND-47`
- **Files:**
  - `Modify` `source/Percolator.Infrastructure/Transport/GrpcProfileDeliveryClient.cs` (`FetchProfileAsync` L65-70)
  - `Modify` `source/Percolator.Apps.Chat/Ingress/ChatPayloadHandler.cs` (`HandleProfileCapabilityAsync` L310-365)
  - `Modify` `source/Percolator.Apps.Chat.Tests/Ingress/ChatPayloadHandlerTests.cs`
- **Contract / Mechanism:**
  1. In `GrpcProfileDeliveryClient.FetchProfileAsync`: if `response.Revision < 1`, return `DomainResult<FetchedProfileSlot>.Failure(new DomainError("INVALID_PROFILE_REVISION", "Hosted profile slot reported invalid revision 0."))`.
  2. In `ChatPayloadHandler.HandleProfileCapabilityAsync`:
     - Compute `uint minRevision = Math.Max(cached?.Revision ?? 0u, dto.Revision);` and `uint hostedRevision = fetchResult.Value.HostedRevision;`.
     - If `hostedRevision < minRevision`, log `_logger.LogWarning("Rejected profile rollback for {PeerId}: hosted revision {HostedRevision} < minimum expected {MinRevision}.", context.SenderIdentityId, hostedRevision, minRevision)` and return `DomainResult.Success()` (non-fatal skip without overwriting `cached`).
     - Pass `expectedRevision: hostedRevision` to `_profileManager.DecryptProfile(fetchResult.Value.Package, profileKey, _cryptoEngine, hostedRevision)`, verify `decryptResult.Value.Revision == hostedRevision`, and persist `hostedRevision` (relay-authoritative, matching `GroupRosterProfileSyncService`) onto `PeerProfileRecord`.
- **Verify:** `ChatPayloadHandlerTests.cs` — `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~ChatPayloadHandler"`
- **QMS:** `HAZ-KEY-SUBSTITUTION-MITM`, `SYS-RESULT-DRIVEN-INGRESS`

---

### FIX-16 ⬜ — Apps.Chat: Remove Dead `ILocalDeviceContext` Dependency from `GroupLifecycleService`

- **Addresses Findings:** `CAND-22`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (L52, L78, L103)
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs` (update constructor call sites)
- **Contract / Mechanism:**
  1. Delete `_localDeviceContext` field, `ILocalDeviceContext localDeviceContext` constructor parameter, and null-check assignment from `GroupLifecycleService`.
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`
- **QMS:** `INV-AGGREGATE-ENCAPSULATION`

---

### FIX-17 ⬜ — Apps.Chat: Zeroize `GroupMasterKey` Temporaries in `AcceptGroupInvitationAsync`

- **Addresses Findings:** `CAND-23`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`AcceptGroupInvitationAsync` L367-373)
- **Contract / Mechanism:**
  1. Reuse the outer `using var masterKey = GroupMasterKey.FromSpan(invitation.GroupMasterKey);` (at L259) to derive `var persistedBlobKey = _zkGroupCrypto.DeriveBlobKey(masterKey);` instead of allocating an undisposed inline `GroupMasterKey.FromSpan(invitation.GroupMasterKey)` temporary; pass `GroupMasterKey.FromSpan(invitation.GroupMasterKey)` only once as the owned key stored inside `GroupCredentials`.
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`
- **QMS:** `SYS-DETERMINISTIC-ZEROIZATION`, `INV-SECRET-ZEROIZATION`

---

### FIX-18 ⬜ — Apps.Chat: Signal Notary Signature Verification, Pre/Post-Reconcile Diff & Fail-Closed Sender-Key Invalidation

- **Addresses Findings:** `CAND-24`, `CAND-45` (client-side signature verification)
- **Dependencies:** `FIX-02B`, `FIX-02D`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`ApplyInboundGroupChangeAsync` L604-627, `IsRemovalMutation` L1134-1139)
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs`
- **Contract / Mechanism:**
  1. In `ApplyInboundGroupChangeAsync`:
     - Capture `var preActiveIds = group.ActiveMembers.Select(m => m.Id).ToHashSet();` before `_groupStateSynchronizer.ReconcileFromRelayAsync(...)`.
     - Resolve `var relaySigningKey = group.RelayEndpoint is null ? null : (await _relayDirectory.ListAsync(ct)).FirstOrDefault(r => r.Endpoint == group.RelayEndpoint)?.RelaySigningPublicKey;`.
     - After reconcile succeeds, reload `var updatedGroup = await _channelRepo.GetGroupByIdAsync(command.ChannelId, ct);` and compute `bool memberRemoved = updatedGroup is null || preActiveIds.Any(id => !updatedGroup.ActiveMembers.Any(m => m.Id == id));`.
     - Call `InvalidateSenderKeyAsync` whenever `memberRemoved || IsRemovalOrUnverifiedMutation(command.SignedGroupChange, command.ChannelId, relaySigningKey)`.
  2. Replace `IsRemovalMutation` with `IsRemovalOrUnverifiedMutation(SignedGroupChangeBytes signedChange, ChannelId channelId, IdentityKey? relaySigningKey)`:
     - When `relaySigningKey is not null`: call `_wireCodec.VerifyAndDeserializeSignedChangeActions(signedChange, channelId, relaySigningKey, _cryptoEngine)`; if `IsFailure`, log `_logger.LogWarning("SignedGroupChange failed relay notary verification for channel {ChannelId} ({ErrorCode}); rotating sender key defensively.", channelId, actionsResult.Error.Code)` and return `true`.
     - When `relaySigningKey is null`: call `_wireCodec.DeserializeSignedChangeActions(signedChange)`; if `IsFailure`, log `_logger.LogWarning(...)` and return `true`.
     - Return `actionsResult.Value.MutationKind == GroupLedgerMutationKind.DeleteMember`.
- **Verify:** `GroupLifecycleServiceTests.cs` (member removed in reconcile, malformed change bytes, or invalid `ServerSignature` against `RelaySigningPublicKey` → `InvalidateSenderKeyAsync` invoked) — `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`
- **QMS:** `SYS-GROUP-REMOVAL-KEY-ROTATION`, `HAZ-REMOVED-MEMBER-EAVESDROPPING`, `INV-CHAT-SENDER-AUTH`

---

### FIX-19 ⬜ — Apps.Chat: Zeroize `GroupMasterKey` Material & Padded Buffer in `SendGroupInvitationPairwiseAsync`

- **Addresses Findings:** `CAND-25`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`CreateGroupAsync` L215-227, `InviteGroupMemberAsync` L695-707, `SendGroupInvitationPairwiseAsync` L922-946)
- **Contract / Mechanism:**
  1. Note: `PairwisePayloadSender.SendPairwisePayloadAsync` copies `context.Payload.Span` into its own padded outbox buffer synchronously before returning.
  2. Inside `SendGroupInvitationPairwiseAsync`, wrap `_payloadSender.SendPayloadAsync` in `try { ... } finally { CryptographicOperations.ZeroMemory(envelopeBytes); if (dto.GroupMasterKey is not null) CryptographicOperations.ZeroMemory(dto.GroupMasterKey); }`.
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`
- **QMS:** `SYS-DETERMINISTIC-ZEROIZATION`, `INV-SECRET-ZEROIZATION`

---

### FIX-20 ⬜ — Apps.Chat: Enforce Pairwise Consent Gate (`Active` Channel & `Active` Contact) for Group Invites

- **Addresses Findings:** `CAND-28`, `CAND-35`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`CreateGroupAsync` L125-227, `InviteGroupMemberAsync` L655-708)
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs`
- **Contract / Mechanism:**
  1. Add private helper `ValidateInviteeConsentAsync(PublicIdentityId inviterId, PublicIdentityId inviteeId, CancellationToken ct)` returning `DomainResult<DirectChannel>`:
     - Load `contact = await _peerContactRepo.GetByPeerIdAsync(inviterId, inviteeId, ct)`:
       - If `contact?.TrustLevel == PeerTrustLevel.Blocked` → `DomainError("PEER_BLOCKED", "Cannot invite a blocked peer to the group.")`.
       - If `contact is null || contact.State != ContactState.Active` → `DomainError("CONTACT_NOT_ACTIVE", "An active, mutually approved contact is required before inviting a peer to a group.")`.
     - Load `directChannel = await _channelRepo.GetDirectByPeerAsync(inviterId, inviteeId, ct)`:
       - If `directChannel is null` → `DomainError("DIRECT_CHANNEL_REQUIRED", "A pairwise direct channel with the invitee is required.")`.
       - If `directChannel.Status != DirectChannelStatus.Active` → `DomainError("CHANNEL_NOT_ACTIVE", "Pairwise direct channel must be active before sending a group invitation.")`.
  2. In `InviteGroupMemberAsync`: run `ValidateInviteeConsentAsync` **before** `CommitGroupMutationAsync`.
  3. In `CreateGroupAsync`: filter `command.Invitees` through `ValidateInviteeConsentAsync` **before** calling `GroupChannel.CreateGenesis` and `_relayClient.CreateGroupAsync` (logging a warning and skipping non-consenting invitees so unapproved peers never receive `GroupMasterKey` or enter `PendingMembers`).
- **Verify:** `GroupLifecycleServiceTests.cs` (`[TestCase]` covering `PendingAcceptance` channel, `PendingApproval`/`PendingOutbound`/missing contact, and `Blocked` contact → zero relay mutations) — `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`
- **QMS:** `SYS-CONTACT-CONSENT-GATE`, `DEC-PAIRWISE-GROUP-INVITES`, `HAZ-KEY-SUBSTITUTION-MITM`

---

### FIX-21 ⬜ — Apps.Chat: Bind Credential `ProfileRevision` to Relay-Hosted Profile Slot (No Unhosted Revision Fabrication)

- **Addresses Findings:** `CAND-29`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (ctor + `TryBuildLocalProfileCredentialAsync` L738-750: inject `IProfileDeliveryClient`; require hosted slot on `groupRelayEndpoint`)
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs` (pass `FakeProfileDeliveryClient` seeded with owner hosted slots)
- **Contract / Mechanism:**
  1. Inject `IProfileDeliveryClient profileDeliveryClient` into `GroupLifecycleService`.
  2. In `UpdateOwnMemberProfileAsync`: load `var group = await _channelRepo.GetGroupByIdAsync(command.ChannelId, ct)` — if `group is null`, return `DomainError("CHANNEL_NOT_FOUND", ...)`; if `group.RelayEndpoint is null`, return `DomainError("CREDENTIALS_NOT_FOUND", "Group channel has no relay endpoint.")` (matching `CommitGroupMutationAsync` L836-840; all production groups carry a required `CreateGroupCommand.Relay`). Pass `group.RelayEndpoint` into `TryBuildLocalProfileCredentialAsync`.
  3. Update `TryBuildLocalProfileCredentialAsync(ChannelId channelId, RelayEndpoint groupRelayEndpoint, PublicIdentityId ownerId, CancellationToken ct)` returning `Task<DomainResult<GroupMemberProfileCredential>>`:
     - Load `privKey`, `pubKey`, `profileKey` from `_localIdentityKeyStore` (fail `"PROFILE_KEYS_MISSING"` if any is null; dispose keys in `using`).
     - Load `profile = await _identityProfileRepo.GetByIdAsync(ownerId, ct)` (fail `"PROFILE_NOT_INITIALIZED"` if null — delete `?? 1u` fallback).
     - Derive `locator = BlindedProfileLocator.Derive(pubKey, profileKey, _cryptoEngine)` and query `fetchResult = await _profileDeliveryClient.FetchProfileAsync(groupRelayEndpoint.ToUri(), locator, ct)`:
       - If `fetchResult.IsFailure || fetchResult.Value.HostedRevision < profile.ProfileRevision`, return `DomainResult<GroupMemberProfileCredential>.Failure(new DomainError("PROFILE_NOT_HOSTED", $"Owner profile revision {profile.ProfileRevision} is not yet hosted on relay {groupRelayEndpoint.Value}."))`.
     - Sign `fetchResult.Value.HostedRevision` via `GroupMemberProfileCredential.CreateSigned(...)`.
- **Verify:** `GroupLifecycleServiceTests.cs` (missing `IdentityProfile` or unhosted relay slot → `UpdateOwnMemberProfileAsync` fails `PROFILE_NOT_INITIALIZED` / `PROFILE_NOT_HOSTED` with zero relay commits) — `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`
- **QMS:** `HAZ-KEY-SUBSTITUTION-MITM`, `SYS-GROUP-MEMBERSHIP-LIFECYCLE`

---

### FIX-22 ⬜ — Apps.Chat: Observable Cred-Less Join Logging vs Explicit `UpdateOwnMemberProfileAsync` Failure

- **Addresses Findings:** `CAND-30`
- **Dependencies:** `FIX-21`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`CreateGroupAsync` L125, `AcceptGroupInvitationAsync` L310, `UpdateOwnMemberProfileAsync` L714-718)
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs`
- **Contract / Mechanism:**
  1. In `CreateGroupAsync` and `AcceptGroupInvitationAsync`: when `TryBuildLocalProfileCredentialAsync` (`FIX-21`) returns `IsFailure`, log `_logger.LogWarning("Proceeding without group profile credential for {OwnerId} in {ChannelId}: {ErrorCode} - {ErrorDescription}", ownerId, channelId, credResult.Error.Code, credResult.Error.Description)` and use the cred-less `GroupChannel.CreateGenesis` / `PromotePendingMember` overload (`FIX-03`).
  2. In `UpdateOwnMemberProfileAsync`: when `credResult.IsFailure`, return `DomainResult.Failure(credResult.Error)` directly.
- **Verify:** `GroupLifecycleServiceTests.cs` — `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`
- **QMS:** `SYS-RESULT-DRIVEN-INGRESS`, `SYS-GROUP-MEMBERSHIP-LIFECYCLE`

---

### FIX-23 ⬜ — Apps.Chat: Signal-Style Idempotent Pending Invitation Resend & Failure Propagation

- **Addresses Findings:** `CAND-31`
- **Dependencies:** `FIX-20`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`InviteGroupMemberAsync` L655-708, `SendGroupInvitationPairwiseAsync` L922-946)
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs`
- **Contract / Mechanism:**
  1. Change `SendGroupInvitationPairwiseAsync` return type from `Task` to `Task<DomainResult>`, returning `sendResult` (keeping the warning log on failure; `CreateGroupAsync` continues best-effort across invitees, while `InviteGroupMemberAsync` propagates `sendResult.Error` if failure occurs).
  2. In `InviteGroupMemberAsync`: after `ValidateInviteeConsentAsync` (`FIX-20`), check if `group.PendingMembers.Any(m => m.Id == command.InviteeId)`:
     - If **already `Invited` (pending)** and caller `command.ActorId` is an active admin (`group.ActiveMembers.Any(m => m.Id == command.ActorId && m.Role == ChannelRole.Admin)`): **skip `CommitGroupMutationAsync(AddPending)`** (matching Signal Groups V2 — target is already in `PendingMembers` on the relay, and storing extra `GroupMasterKey` copies in a sender table is avoided) and directly re-send `GroupInvitationDto` via `SendGroupInvitationPairwiseAsync`.
     - If `sendResult.IsFailure`, return `DomainResult<InvitationId>.Failure(sendResult.Error)`.
- **Verify:** `GroupLifecycleServiceTests.cs` (failed pairwise send returns failure; retry on already-`Invited` target re-sends `GroupInvitationDto` with zero additional relay `ApplyGroupChangeAsync` calls) — `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`
- **QMS:** `DEC-PAIRWISE-GROUP-INVITES`, `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `SYS-DETERMINISTIC-ZEROIZATION`

---

### FIX-24 ⬜ — Apps.Chat: Skip No-Op `UpdateOwnMemberProfileAsync` Commits

- **Addresses Findings:** `CAND-32`
- **Dependencies:** `FIX-01` (`GroupMemberProfileCredential.Equals`)
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`UpdateOwnMemberProfileAsync` L710-736)
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs`
- **Contract / Mechanism:**
  1. In `UpdateOwnMemberProfileAsync`, load `group = await _channelRepo.GetGroupByIdAsync(command.ChannelId, ct)`; if `group?.ActiveMembers.FirstOrDefault(m => m.Id == command.ActorId)?.ProfileCredential is { } existing && existing.Equals(cred)`, dispose `cred` (`cred.Zeroize()`) and return `DomainResult.Success()` immediately without committing to the relay or fanning out.
- **Verify:** `GroupLifecycleServiceTests.cs` — `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`
- **QMS:** `DEC-RESULT-ORIENTED-HOTPATH`, `SYS-GROUP-MEMBERSHIP-LIFECYCLE`

---

### FIX-25 ⬜ — Application, Infrastructure & Apps.Chat: Owner-Scoped TOFU Identity-Key Pinning (`IPeerIdentityKeyPinStore`) & Sync Throttling

- **Addresses Findings:** `CAND-36`, `CAND-40`, `CAND-41`
- **Dependencies:** `FIX-02A`..`FIX-02D`
- **Files:**
  - `Create` `source/Percolator.Application/Ports/IPeerIdentityKeyPinStore.cs`
  - `Modify` `source/Percolator.Infrastructure/Persistence/Entities/CoreEntities.cs` (add `PeerIdentityKeyPinEntity`)
  - `Modify` `source/Percolator.Infrastructure/Persistence/PercolatorDbContext.cs` (map `PeerIdentityKeyPinEntity` to `"peer_identity_key_pins"` with composite PK `(OwnerIdentityId, PeerIdentityId)`)
  - `Create` `source/Percolator.Infrastructure/Persistence/Repositories/SqlitePeerIdentityKeyPinStore.cs`
  - `Modify` `source/Percolator.Infrastructure/DependencyInjection/InfrastructureServiceCollectionExtensions.cs` (`AddAuthenticatedPersistence`: `services.AddScoped<IPeerIdentityKeyPinStore, SqlitePeerIdentityKeyPinStore>();`)
  - `Modify` `source/Percolator.Apps.Chat/Features/Profiles/GroupRosterProfileSyncService.cs` (replace `IPeerDeviceRegistrationStore` with `IPeerIdentityKeyPinStore`; add bounded concurrency & per-member fetch cooldown)
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Profiles/GroupRosterProfileSyncServiceTests.cs`
- **Contract / Mechanism:**
  ```csharp
  namespace Percolator.Application.Ports;

  public enum IdentityPinOutcome
  {
      PinnedFirstUse = 0,
      MatchedExisting = 1,
      KeyMismatch = 2
  }

  public interface IPeerIdentityKeyPinStore
  {
      Task<IdentityPinOutcome> VerifyOrPinAsync(
          PublicIdentityId localOwnerId,
          PublicIdentityId peerId,
          IdentityKey observedKey,
          DateTimeOffset observedAtUtc,
          CancellationToken ct = default);
  }
  ```
  1. Mirrors `libsignal` `IdentityKeyStore` (`is_trusted_identity` + `save_identity`, scoped per `localOwnerId`):
     - In `GroupRosterProfileSyncService`, remove `IPeerDeviceRegistrationStore` constructor parameter and inject `IPeerIdentityKeyPinStore identityKeyPinStore`.
     - For each active co-member with a signature-verified `cred`:
       1. Check `contact = await _peerContactRepo.GetByPeerIdAsync(localOwnerId, member.Id, ct)`. If `contact?.PrimaryPublicKey is { } contactKey`: if `!contactKey.Equals(cred.IdentityPublicKey)` → log warning and skip (`HAZ-KEY-SUBSTITUTION-MITM`); else call `await _identityKeyPinStore.VerifyOrPinAsync(localOwnerId, member.Id, contactKey, _timeProvider.UtcNow, ct)` to keep the pin store aligned.
       2. Otherwise (`contact?.PrimaryPublicKey is null` — non-contact group co-member): call `var pinOutcome = await _identityKeyPinStore.VerifyOrPinAsync(localOwnerId, member.Id, cred.IdentityPublicKey, _timeProvider.UtcNow, ct);`. If `pinOutcome == IdentityPinOutcome.KeyMismatch`, log warning (`SYS-KEY-CHANGE-TRUST-HALT`) and skip.
  2. Throttle outbound fetches (`CAND-41`): process up to `MaxConcurrentProfileFetches = 4` (`Parallel.ForEachAsync` or `SemaphoreSlim(4, 4)`) and maintain a `ConcurrentDictionary<(PublicIdentityId OwnerId, PublicIdentityId MemberId, uint Revision), DateTimeOffset>` 30-second failed-fetch cooldown (`_timeProvider.UtcNow`) so repeated roster events do not storm the relay.
- **Verify:** `GroupRosterProfileSyncServiceTests.cs` (TOFU first-use pin, subsequent key mismatch rejected, persona A pin isolated from persona B, failed fetch honors cooldown) — `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupRosterProfileSync"`
- **QMS:** `HAZ-KEY-SUBSTITUTION-MITM`, `SYS-KEY-CHANGE-TRUST-HALT`, `SYS-ISOLATED-PERSONAS`, `HAZ-INGRESS-RESOURCE-EXHAUSTION`

---

### FIX-26 ⬜ — PluginSdk, Application, Infrastructure, Apps.Chat & Simulator: Owner-Scope `IPeerProfileRepository` & `IPeerProfileQueryService`

- **Addresses Findings:** `CAND-37`
- **Files:**
  - `Modify` `source/Percolator.PluginSdk/Profiles/IProfilePorts.cs` (`PeerProfileRecord`, `PeerProfileSourceSnapshot`, `IPeerProfileRepository` L20-50)
  - `Modify` `source/Percolator.Application/Ports/IPeerProfileQueryService.cs` (`GetProfileAsync`, `GetProfilesAsync`)
  - `Modify` `source/Percolator.Application/Profiles/PeerProfileQueryService.cs`
  - `Modify` `source/Percolator.Infrastructure/Persistence/Entities/ChatEntities.cs` (or file defining `PeerProfileEntity` & `PeerProfileSnapshotEntity`: add `Guid OwnerIdentityId`)
  - `Modify` `source/Percolator.Infrastructure/Persistence/PercolatorDbContext.cs` (L428-445: composite PK `(OwnerIdentityId, PeerId)` on `peer_profiles` and `(OwnerIdentityId, PeerId, SourceEndpoint)` on `peer_profile_snapshots`)
  - `Modify` `source/Percolator.Infrastructure/Persistence/Repositories/SqlitePeerProfileRepository.cs`
  - `Modify` `source/Percolator.Apps.Chat/Features/Profiles/GroupRosterProfileSyncService.cs` (L110, L141-155: pass `localOwnerId`)
  - `Modify` `source/Percolator.Apps.Chat/Ingress/ChatPayloadHandler.cs` (L310, L333-365: pass `context.RecipientIdentityId` as `OwnerIdentityId`)
  - `Modify` `source/Percolator.Simulator/Features/Nodes/PersonaNodeFacade.cs` (`GetPeerProfileDisplayNameAsync` L981: pass `PublicIdentityId` as `localOwnerId`)
  - `Modify` `source/Percolator.Application.Tests/TestDoubles/InMemoryPeerProfileRepository.cs`
  - `Modify` `source/Percolator.Apps.Chat.Tests/TestDoubles/InMemoryPeerProfileRepository.cs`
  - `Modify` `source/Percolator.Application.Tests/Profiles/ProfileSecurityAndQueryTests.cs`
  - `Modify` `source/Percolator.Apps.Chat.Tests/Ingress/ChatPayloadHandlerTests.cs`
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Profiles/GroupRosterProfileSyncServiceTests.cs`
- **Contract / Mechanism:**
  ```csharp
  public sealed record PeerProfileRecord(
      PublicIdentityId OwnerIdentityId,
      PublicIdentityId PeerId,
      string DisplayName,
      string? StatusBio,
      BlobReference? AvatarReference,
      uint Revision,
      DateTimeOffset UpdatedAtUtc);

  public sealed record PeerProfileSourceSnapshot(
      PublicIdentityId OwnerIdentityId,
      PublicIdentityId PeerId,
      string SourceEndpoint,
      ProfileSourceType SourceType,
      ProfileMetadata Metadata,
      BlindedProfileLocator BlindedLocator,
      DateTimeOffset LastObservedAtUtc);

  public interface IPeerProfileRepository
  {
      Task SaveAsync(PeerProfileRecord record, CancellationToken ct = default);
      Task<PeerProfileRecord?> GetByPeerIdAsync(PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default);
      Task SaveSourceSnapshotAsync(PeerProfileSourceSnapshot snapshot, int maxSnapshotsPerPeer = 5, CancellationToken ct = default);
      Task<IReadOnlyList<PeerProfileSourceSnapshot>> GetSourceSnapshotsAsync(PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default);
  }

  public interface IPeerProfileQueryService
  {
      Task<PeerProfileReadModel?> GetProfileAsync(PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default);
      Task<IReadOnlyDictionary<PublicIdentityId, PeerProfileReadModel>> GetProfilesAsync(PublicIdentityId ownerIdentityId, IEnumerable<PublicIdentityId> peerIds, CancellationToken ct = default);
  }
  ```
  1. All current callers across the solution were grep-verified above; if any additional compile error surfaces from a newly added call site, thread `ownerIdentityId` (`localOwnerId`) from the calling workflow/context rather than defaulting.
- **Verify:** `dotnet test source/Percolator.Application.Tests --no-restore --filter "FullyQualifiedName~ProfileSecurityAndQuery"` and `dotnet test source/Percolator.Apps.Chat.Tests --no-restore`
- **QMS:** `SYS-ISOLATED-PERSONAS`, `INV-CQRS-SEPARATION`, `INV-AGGREGATE-ENCAPSULATION`

---

### FIX-27 ⬜ — Apps.Chat: Explicit Trusted Avatar Endpoint Validation & Logged Download Failures

- **Addresses Findings:** `CAND-38`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Profiles/GroupRosterProfileSyncService.cs` (L157-168)
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Profiles/GroupRosterProfileSyncServiceTests.cs`
- **Contract / Mechanism:**
  1. Replace the `string.IsNullOrWhiteSpace(avatarRef.RelayEndpointUri)` dead pass-through:
     - If `string.IsNullOrWhiteSpace(avatarRef.RelayEndpointUri)` → log `_logger.LogWarning("Skipped avatar download for {MemberId} in {ChannelId}: avatar RelayEndpointUri was empty.", member.Id, channelId)` and skip.
     - Else require `TrustedEndpointValidator.Validate(avatarRef.RelayEndpointUri, group.RelayEndpoint, linkedRelays) == EndpointValidationResult.AllowedTrusted` (else log warning and skip).
  2. Capture `var downloadResult = await _blobStorage.DownloadBlobAsync(new BlobDownloadRequest(avatarRef), ct: ct);` and log `_logger.LogWarning(...)` on `downloadResult.IsFailure`; in `catch (Exception ex) when (ex is not OperationCanceledException)`, log `_logger.LogWarning(ex, "Avatar download threw unexpectedly for {MemberId} in {ChannelId}.", member.Id, channelId)`.
- **Verify:** `GroupRosterProfileSyncServiceTests.cs` — `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupRosterProfileSync"`
- **QMS:** `SYS-UNTRUSTED-ENDPOINT-SSRF-DENIAL`, `SYS-RESULT-DRIVEN-INGRESS`

---

### FIX-28 ⬜ — Apps.Chat: Production `PublishOwnProfileAsync`, Per-Relay Upload Gating & Single-`ProfileKey` Persona Model

- **Addresses Findings:** `CAND-39`, `CAND-57` (workflow contract & implementation)
- **Dependencies:** `FIX-04`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Profiles/IProfileSyncWorkflow.cs`
  - `Modify` `source/Percolator.Apps.Chat/Features/Profiles/ProfileSyncWorkflow.cs`
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Profiles/ProfileSyncWorkflowTests.cs`
- **Contract / Mechanism:**
  ```csharp
  namespace Percolator.Apps.Chat.Features.Profiles;

  public sealed record PublishOwnProfileCommand(
      PublicIdentityId OwnerId,
      string DisplayName,
      bool UpdateStatusBio = false,
      string? StatusBio = null,
      bool UpdateAvatar = false,
      byte[]? AvatarPngBytes = null,
      bool AdvanceRevision = true);

  public interface IProfileSyncWorkflow
  {
      ValueTask<DomainResult<uint>> PublishOwnProfileAsync(
          PublishOwnProfileCommand command,
          CancellationToken ct = default);

      ValueTask<DomainResult> ShareProfileWithPeerAsync(
          PublicIdentityId ownerId,
          PublicIdentityId peerId,
          uint revision,
          CancellationToken ct = default);

      ValueTask<DomainResult<int>> BroadcastProfileToActiveContactsAsync(
          PublicIdentityId ownerId,
          uint revision,
          CancellationToken ct = default);
  }
  ```
  1. **Protocol Alignment (Signal single `ProfileKey` per persona):** Use the persona's single `ProfileKey` from `ILocalIdentityKeyStore.GetProfileKeyAsync(ownerId)` across relays; cross-relay unlinkability is governed by `SYS-ISOLATED-PERSONAS` and `SYS-RELAY-IDENTITY-ISOLATION-WARNING` (one persona per relay for maximum privacy — zero custom HKDF key derivation).
  2. **Exact `ProfileSyncWorkflow` constructor dependencies (9 existing + 7 added = 16 total):**
     - Existing fields retained (`ProfileSyncWorkflow.cs:21-29`): `IPeerContactRepository _contactRepository`, `IChannelRepository _channelRepository`, `IRelayDirectory _relayDirectory`, `ILocalIdentityKeyStore _identityKeyStore`, `ICryptoEngine _cryptoEngine`, `IChatService _chatService`, `ILocalDeviceContext _localDeviceContext`, `IGroupLifecycleService _groupLifecycleService`, `ILogger<ProfileSyncWorkflow> _logger`.
     - Added fields: `IIdentityProfileRepository _identityProfileRepo`, `IBlobCryptoService _blobCryptoService`, `IRelayBlobClient _relayBlobClient`, `IUploadFormClient _uploadFormClient`, `IProfileManager _profileManager`, `IProfileDeliveryClient _profileDeliveryClient`, `IDateTimeProvider _timeProvider`.
  3. `PublishOwnProfileAsync` (Signal upload-before-advertise ordering + non-destructive field preservation):
     - Loads `IdentityProfile` via `_identityProfileRepo.GetByIdAsync(command.OwnerId, ct)` (fail `"PROFILE_NOT_FOUND"` if null — `IdentityProfile` is always provisioned at persona creation by `PersonaDirectoryService.CreateAsync` L74-99 and `SimulatedPersonaHost.StartAsync` L287-291).
     - Resolves all linked relays for `command.OwnerId` from `_relayDirectory.ListAsync(ct)` where `entry.LinkedOwnerIdentityIds.Contains(command.OwnerId)`. If zero linked relays exist, return `DomainResult<uint>.Failure(new DomainError("NO_LINKED_RELAY", "Cannot publish profile before linking at least one relay."))` — **without** advancing `ProfileRevision`.
     - Computes `uint targetRevision = command.AdvanceRevision ? profile.ProfileRevision + 1u : profile.ProfileRevision;` and `DateTimeOffset expiresAtUtc = _timeProvider.UtcNow.AddDays(30);`.
     - **Per-relay self-contained profile & avatar upload (preserving `SYS-UNTRUSTED-ENDPOINT-SSRF-DENIAL` and non-destructive bio/avatar retention):** For each `relay` in `linkedRelays`:
       1. If `!command.UpdateStatusBio || !command.UpdateAvatar`, query `_profileDeliveryClient.FetchProfileAsync(relay.Endpoint.ToUri(), locator, ct)` and decrypt that relay's existing hosted slot (if found) via `_profileManager.DecryptProfile(slot.Package, profileKey, _cryptoEngine, slot.HostedRevision)`:
          - `effectiveBio = command.UpdateStatusBio ? command.StatusBio : existingDecrypted?.StatusBio;`
          - When `command.UpdateAvatar`: if `command.AvatarPngBytes is { Length: > 0 }`, encrypt `command.AvatarPngBytes` per-relay via `_blobCryptoService.EncryptAndPackageAsync` (producing a distinct `BlobId` and key per relay — zero cross-relay `BlobId` correlation), upload to **`relay.Endpoint.ToUri()`** via `_uploadFormClient.GetUploadFormAsync` + `_relayBlobClient.UploadBlobAsync`, and build `effectiveAvatarRef` with `RelayEndpointUri = relay.Endpoint.ToUri().ToString()` (`ExpiresAtUtc = expiresAtUtc`) so group co-members on `relay` always fetch avatars from `relay` without failing `TrustedEndpointValidator` or leaking IPs to other relays; if `command.AvatarPngBytes is null`, clear `effectiveAvatarRef = null` (`effectiveAvatarBytes = null`).
          - When `!command.UpdateAvatar`: preserve that relay's `existingDecrypted?.AvatarBytes` and `existingDecrypted?.AvatarReference`.
       2. Obtain `MailboxTokenTriad` via `_relayDirectory.GetMailboxTokensAsync(command.OwnerId, _localDeviceContext.LocalDeviceId, relay.RelayIdentityId, ct)`, encrypt `new ProfileMetadata(command.DisplayName.Trim(), effectiveAvatarBytes, effectiveBio, targetRevision, effectiveAvatarRef)` via `_profileManager.EncryptProfile`, acquire a single-use `UploadFormToken` (`Math.Max(profilePkg.Ciphertext.Length + 64L, 2048L)`), and upload via `_profileDeliveryClient.UploadProfileAsync(relay.Endpoint.ToUri(), locator, writeToken, uploadFormToken, profilePkg, targetRevision, expiresAtUtc, ct)` (zeroizing `identityPrivateKey` in `finally`). If any relay upload fails, return that `DomainResult` failure before mutating `IdentityProfile.ProfileRevision`.
     - **Only after relay uploads succeed:** calls `profile.Rename(command.DisplayName)` (fail on error), calls `profile.AdvanceProfileRevision()` when `command.AdvanceRevision` is `true`, saves `profile` via `_identityProfileRepo.SaveAsync(profile, ct)`, invokes `await BroadcastProfileToActiveContactsAsync(command.OwnerId, profile.ProfileRevision, ct)`, and returns `DomainResult<uint>.Success(profile.ProfileRevision)`.
  4. In `BroadcastProfileToActiveContactsAsync`: for each active group with a `RelayEndpoint`, verify the profile slot on `group.RelayEndpoint.ToUri()` via `_profileDeliveryClient.FetchProfileAsync(group.RelayEndpoint.ToUri(), locator, ct)` has `HostedRevision >= revision` (uploading the current `ProfileMetadata` to `group.RelayEndpoint` first if missing/stale, or skipping with `_logger.LogWarning` if upload fails), then call `_groupLifecycleService.UpdateOwnMemberProfileAsync(new UpdateOwnGroupProfileCommand(group.Id, ownerId), ct)` and log `_logger.LogWarning` on failure.
- **Verify:** `ProfileSyncWorkflowTests.cs` — `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~ProfileSyncWorkflow"`
- **QMS:** `SYS-ISOLATED-PERSONAS`, `SYS-RELAY-IDENTITY-ISOLATION-WARNING`, `HAZ-CROSS-RELAY-IDENTITY-CORRELATION`, `SYS-RESULT-DRIVEN-INGRESS`

---

### FIX-29 ⛔ — Absorbed into `FIX-02D`: Per-Field Plaintext Zeroization in `ProtobufGroupWireCodec`

- **Addresses Findings:** `CAND-43`
- **Status:** Absorbed into `FIX-02D` item 1 (all per-field encrypt/decrypt buffers in `ProtobufGroupWireCodec` are zeroized inside `finally` blocks when authored).
- **QMS:** `SYS-DETERMINISTIC-ZEROIZATION`, `INV-SECRET-ZEROIZATION`

---

### FIX-30 ⬜ — Infrastructure: Fail-Loud Malformed Credentials & Revisions in SQLite Repositories

- **Addresses Findings:** `CAND-44` (persistence complement), `CAND-52`
- **Dependencies:** `FIX-04`
- **Files:**
  - `Modify` `source/Percolator.Infrastructure/Persistence/Repositories/SqliteChannelRepository.cs` (`MapMemberToDomain` L303-315)
  - `Modify` `source/Percolator.Infrastructure/Persistence/Repositories/SqliteIdentityProfileRepository.cs` (`GetByIdAsync` L44, `GetAllAsync` L61)
- **Contract / Mechanism:**
  1. In `SqliteChannelRepository.MapMemberToDomain`: check `bool hasAnyCredCol = entity.MemberProfileKey is not null || entity.MemberIdentityPublicKey is not null || entity.MemberProfileRevision.HasValue || entity.MemberProfileSignature is not null;`. When `hasAnyCredCol` is `true`:
     - Require `entity.MembershipStatus == 0` (Active), `entity.MemberProfileKey is { Length: 32 }`, `entity.MemberIdentityPublicKey is { Length: 32 }`, `entity.MemberProfileSignature is { Length: 64 }`, and `entity.MemberProfileRevision is >= 1`; otherwise throw `new InvalidOperationException($"Corrupt profile credential columns for member {entity.MemberIdentityId} in channel {entity.ChannelId}.")`. Remove `Math.Max(1u, ...)`.
  2. In `SqliteIdentityProfileRepository.GetByIdAsync` and `GetAllAsync`: pass `entity.ProfileRevision` directly to `IdentityProfile.Rehydrate(...)` without `Math.Max(1u, ...)` so `Rehydrate` throws on corrupt `< 1` rows.
- **Verify:** `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~IdentityProfileRepository"`
- **QMS:** `INV-ADAPTER-HYDRATION-BOUNDARY`, `SYS-ATOMIC-STATE-PERSISTENCE`

---

### FIX-31 ⛔ — Absorbed into `FIX-02D`: Relay Notary Signature Binds Committed Actions

- **Addresses Findings:** `CAND-45`
- **Status:** Absorbed into `FIX-02D` items 2–3 (`AnonymousGroupRelayEndpoint` serializes `RelayAppliedMutation` via `IGroupWireCodec.SerializeChangeActions` and signs `ChannelId || NewRevision || actions`).
- **QMS:** `SYS-GROUP-REMOVAL-KEY-ROTATION`, `INV-CHAT-SENDER-AUTH`

---

### FIX-32 ⬜ — Infrastructure: `AnonymousGroupRelayEndpoint` Ciphertext Ceilings, Member Caps & Lock Eviction

- **Addresses Findings:** `CAND-46`
- **Dependencies:** `FIX-02D`
- **Files:**
  - `Modify` `source/Percolator.Infrastructure/Transport/Endpoints/AnonymousGroupRelayEndpoint.cs`
- **Contract / Mechanism:**
  1. Enforce explicit pre-crypto size bounds (`RpcException(StatusCode.ResourceExhausted, ...)` or `StatusCode.InvalidArgument`/`PermissionDenied`):
     - `MinEncryptedTitleBytes = 284` (`12` nonce + `256` min padded block + `16` tag), `MaxEncryptedTitleBytes = 2076` (`12` nonce + `2048` max padded plaintext + `16` tag), `ExactEncryptedTimerBytes = 33` (`12 + 5 + 16`), `ExactEncryptedProfileBytes = 160` (`12 + 132 + 16`), `MaxGroupMembers = GroupChannel.MaxGroupMembers` (`1000`).
     - Require `ZkPresentationProof.Length >= 64 && ZkPresentationProof.Length <= 4096` on `CreateGroup`, `FetchGroupState`, and `CommitRosterMutation` (mapping `< 64` or `> 4096` to `StatusCode.PermissionDenied` `"INVALID_ZK_PROOF"` before `ZkPresentationBytes.FromSpan`).
  2. Replace leaked `ConcurrentDictionary<ChannelId, SemaphoreSlim> MutationLocks` with a reference-counted lock entry (`private sealed class RefCountedLock { public readonly SemaphoreSlim Semaphore = new(1, 1); public int RefCount; }`) protected by a lightweight `lock` on acquire/release so entries are removed from `MutationLocks` whenever `RefCount` drops to `0`.
- **Verify:** `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~AnonymousGroupRelayEndpoint"`
- **QMS:** `SYS-PRE-CRYPTO-INGRESS-PROTECTION`, `HAZ-INGRESS-RESOURCE-EXHAUSTION`

---

### FIX-33 ⬜ — Infrastructure.Tests: Structured Codec, Persistence & Endpoint Security Test Matrix

- **Addresses Findings:** `CAND-48`, `CAND-55`
- **Dependencies:** `FIX-02D`, `FIX-30`, `FIX-32`
- **Files:**
  - `Modify` `source/Percolator.Infrastructure.Tests/Serialization/ProtobufGroupWireCodecTests.cs`
  - `Create` `source/Percolator.Infrastructure.Tests/Persistence/Vault/SqliteChannelAndRelayLedgerRepositoryTests.cs`
  - `Modify` `source/Percolator.Infrastructure.Tests/Transport/Endpoints/AnonymousGroupRelayEndpointTests.cs`
- **Contract / Mechanism:**
  1. `ProtobufGroupWireCodecTests`: per-field round-trips; title padding bucket invariance (`"a"` and `"hello world"` both produce identical 256B-bucketed ciphertext lengths); `[TestCase]` AAD cross-context rejection (title ciphertext passed to `DecryptDisappearingTimer`, profile ciphertext swapped to another member's `UuidCiphertextBytes`, wrong `ChannelId`); `profileRevision = 0` raw ciphertext tampering → `MEMBER_PROFILE_DECODE_FAILED`.
  2. `SqliteChannelAndRelayLedgerRepositoryTests`: `SqliteChannelRepository` active member credential round-trip, demotion/removal scrubs credential columns to `NULL`, partial credential row throws `InvalidOperationException`; `SqliteRelayLedgerRepository` structured `ActiveMembers` + `PendingMembers` provenance round-trip.
  3. `AnonymousGroupRelayEndpointTests`: `[TestCase]` authorization denials (non-admin `ModifyRole`/`ModifyTitle`/`DeleteMember(other)` → `PermissionDenied`; pending self-promote preserves invited role; oversized title → `ResourceExhausted`; short proof `< 64` → `PermissionDenied`); notary signature verifies over `channelId16 || u32_le newRevision || response.ChangeActions` under relay `IdentityKey`.
- **Verify:** `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~ProtobufGroupWireCodecTests|FullyQualifiedName~SqliteChannelAndRelayLedgerRepositoryTests|FullyQualifiedName~AnonymousGroupRelayEndpointTests"`
- **QMS:** `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `SYS-PAYLOAD-LENGTH-PADDING`, `DEC-RELATIONAL-OVER-JSON`

---

### FIX-34 ⬜ — Infrastructure: `GroupRosterProfileSyncHost` Required Resolution & Fault Isolation

- **Addresses Findings:** `CAND-51`
- **Files:**
  - `Modify` `source/Percolator.Infrastructure/Transport/Workers/GroupRosterProfileSyncHost.cs`
  - `Create` `source/Percolator.Infrastructure.Tests/Transport/Workers/GroupRosterProfileSyncHostTests.cs`
- **Contract / Mechanism:**
  1. Inject `ILogger<GroupRosterProfileSyncHost> logger` into `GroupRosterProfileSyncHost`.
  2. Inside `OnEventAsync`: wrap body in `try { using var scope = _scopeFactory.CreateScope(); var sync = scope.ServiceProvider.GetRequiredService<IGroupRosterProfileSyncService>(); await sync.SyncGroupMemberProfilesAsync(ev.ChannelId, ev.LocalOwnerId, ct).ConfigureAwait(false); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { } catch (Exception ex) { _logger.LogError(ex, "Unhandled fault while syncing group roster profiles for channel {ChannelId}.", ev.ChannelId); }`.
  3. Note: `GroupRosterProfileSyncHost` is registered exclusively in `AddChatInfrastructure()` (Stage-2 post-unlock host paired with `AddChatApp()`), preserving `INV-STAGE2-HOST-ISOLATION`.
- **Verify:** `GroupRosterProfileSyncHostTests.cs` (missing registration logs error without crashing `IEventPublisher`; throwing sync service is caught and subsequent events still dispatch) — `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~GroupRosterProfileSyncHostTests"`
- **QMS:** `SYS-RESULT-DRIVEN-INGRESS`, `DEC-OUT-OF-BAND-FAULT-ISOLATION`, `INV-STAGE2-HOST-ISOLATION`

---

### FIX-35 ⬜ — Infrastructure: Idempotent `SqliteDatabaseMigrator` Column & Table Schema Evolution

- **Addresses Findings:** `CAND-53`
- **Dependencies:** `FIX-02D`, `FIX-25`, `FIX-26`
- **Files:**
  - `Modify` `source/Percolator.Infrastructure/Persistence/SqliteDatabaseMigrator.cs`
  - `Create` `source/Percolator.Infrastructure.Tests/Persistence/Core/SqliteDatabaseMigratorSchemaEvolutionTests.cs`
- **Contract / Mechanism:**
  1. In `SqliteDatabaseMigrator.MigrateAsync`:
     - Before `GenerateCreateScript()`, drop retired/restructured pre-release tables whose primary keys or required columns changed (`relay_peer_directory`, `relay_rendezvous_entries`, `relay_ledger_role_ciphertexts`; and if `PRAGMA table_info("relay_ledger_epochs")` still contains legacy `EncryptedRosterBlob`, drop `relay_ledger_epochs` so `CREATE TABLE IF NOT EXISTS` recreates the structured schema; if `PRAGMA table_info("peer_profiles")` lacks `OwnerIdentityId`, drop rebuildable cache tables `peer_profiles` and `peer_profile_snapshots` so composite-PK `(OwnerIdentityId, PeerId)` tables are created cleanly). **Pre-release cutover note:** dropping legacy `relay_ledger_epochs` discards pre-release hosted groups under the explicit pre-release schema-cutover clause of `SYS-VAULT-UPGRADE-DATA-PRESERVATION` (`SystemRequirements.md:41`), whereas `EnsureMissingColumnsAsync` below establishes non-destructive additive column migration for `DEP-INFRA-VAULT-SCHEMA-MIGRATION`.
     - Execute the idempotent `CREATE (UNIQUE INDEX|INDEX|TABLE) IF NOT EXISTS` DDL script (creates `relay_ledger_active_members`, `relay_ledger_pending_members`, `peer_identity_key_pins`, etc.).
     - Run an EF-model-driven additive column pass (`EnsureMissingColumnsAsync(ct)`): iterate `_dbContext.Model.GetEntityTypes()`, query `PRAGMA table_info("<table>")`, and for any model column absent from the existing SQLite table, execute `ALTER TABLE "<table>" ADD COLUMN "<col>" <sqlType> <nullOrDefaultClause>;` (covering `chat_channel_members` `MemberProfileKey`/`MemberIdentityPublicKey`/`MemberProfileRevision`/`MemberProfileSignature`, `identity_profiles.ProfileRevision DEFAULT 1`, and any future additive columns).
- **Verify:** `SqliteDatabaseMigratorSchemaEvolutionTests.cs` (seed legacy SQLite database without `chat_channel_members` credential columns, without `identity_profiles.ProfileRevision`, and with legacy `relay_ledger_epochs`/`peer_profiles`, run `MigrateAsync`, then round-trip `SqliteChannelRepository`, `SqliteIdentityProfileRepository`, `SqliteRelayLedgerRepository`, `SqlitePeerProfileRepository`, and `SqlitePeerIdentityKeyPinStore`) — `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~SqliteDatabaseMigratorSchemaEvolutionTests"`
- **QMS:** `DEP-INFRA-VAULT-SCHEMA-MIGRATION`, `SYS-VAULT-UPGRADE-DATA-PRESERVATION`, `HAZ-VAULT-SCHEMA-EVOLUTION-INCOMPATIBILITY`, `DEC-RELATIONAL-OVER-JSON`

---

### FIX-36 ⛔ — Absorbed into `FIX-37`: Simulator `PublishProfileAsync` Revision Clobber

- **Addresses Findings:** `CAND-56`
- **Status:** Absorbed into `FIX-37` (`SimulatedPersonaHost` delegates profile publication and revision progression to `IProfileSyncWorkflow.PublishOwnProfileAsync`, deleting both the shadow catch-up loop and the `IdentityProfile.Create` reset).
- **QMS:** `SYS-ATOMIC-STATE-PERSISTENCE`

---

### FIX-37 ⬜ — Desktop & Simulator: Route Profile Edits & Publication Through `IProfileSyncWorkflow.PublishOwnProfileAsync`

- **Addresses Findings:** `CAND-56`, `CAND-57`, `CAND-58`
- **Dependencies:** `FIX-04`, `FIX-28`
- **Files:**
  - `Modify` `source/Percolator.Desktop/Common/Services/PersonaDirectoryService.cs` (ctor + `RenameAsync` L111-130: inject required `IProfileSyncWorkflow` and `IRelayDirectory` — zero nullable `= null` defaults)
  - `Modify` `source/Percolator.Desktop.Tests/Common/DirectoryServiceTests.cs` (supply test doubles for `IProfileSyncWorkflow` and `IRelayDirectory`)
  - `Modify` `source/Percolator.Simulator/Features/Topology/SimulatedPersonaHost.cs` (`StartAsync` L325, `UpdateProfile` L354-360, `PublishProfileAsync` L361-516)
  - `Modify` `source/Percolator.Simulator/Features/Nodes/PersonaNodeFacade.cs` (`RerollProfileAsync` L957-975)
- **Contract / Mechanism:**
  1. **Desktop (`PersonaDirectoryService`):** Inject non-nullable `IProfileSyncWorkflow profileSyncWorkflow` and `IRelayDirectory relayDirectory` (both are registered in the Stage-2 container where `PersonaDirectoryService` lives). In `RenameAsync`:
     - Check `(await _relayDirectory.ListAsync(ct)).Any(r => r.LinkedOwnerIdentityIds.Contains(identityId))`:
       - If linked to at least one relay: call `var publishRes = await _profileSyncWorkflow.PublishOwnProfileAsync(new PublishOwnProfileCommand(identityId, trimmed, UpdateStatusBio: false, UpdateAvatar: false, AdvanceRevision: true), ct)` (preserves existing hosted bio/avatar, uploads new versioned profile to relays first, advances `ProfileRevision`, and broadcasts to contacts + groups); throw `InvalidOperationException(publishRes.Error.Description)` on failure.
       - If not yet linked to any relay (pre-registration local persona): load `existing`, call `existing.Rename(trimmed)` (keeping `ProfileRevision = 1` until initial relay publication), and save via `_profiles.SaveAsync(existing, ct)`.
  2. **Simulator (`SimulatedPersonaHost` & `PersonaNodeFacade`):**
     - **Keep `SimulatedPersonaHost.StartAsync` L285-291 (`IdentityProfile.Create` + `SaveAsync` initial provisioning) and `RotateProfileKey()` L334-353 (which already persists rotated `ProfileKey` via `ILocalIdentityKeyStore.RotateProfileKeyAsync`) intact.** Delete only manual `ProfileRevision++` in `UpdateProfile` (`L358`), the repository backdoor catch-up loop in `PublishProfileAsync` (`L378-385`), and the revision-clobbering `IdentityProfile.Create(...)` at the end of `PublishProfileAsync` (`L502-507`).
     - `SimulatedPersonaHost.PublishProfileAsync(bool advanceRevision = false, CancellationToken ct = default)` (called at startup `L325` with `advanceRevision: false` and on updates with `advanceRevision: true`): provisions the primary mailbox on the linked relay, invokes `IProfileSyncWorkflow.PublishOwnProfileAsync(new PublishOwnProfileCommand(PublicIdentityId, DisplayName, UpdateStatusBio: true, StatusBio: $"Status bio for {DisplayName}", UpdateAvatar: true, AvatarPngBytes: IdenticonPng, AdvanceRevision: advanceRevision), ct)`, updates `ProfileRevision = publishResult.Value` from the domain-owned revision, and mirrors the slot into local `IRelayProfileRepository` for simulator inspection.
     - `PersonaNodeFacade.RerollProfileAsync`: calls `_personaHost.RotateProfileKey()`, updates `DisplayName`, and calls `_personaHost.PublishProfileAsync(advanceRevision: true, ct)` (which broadcasts inside `PublishOwnProfileAsync`).
- **Verify:**
  - `dotnet test source/Percolator.Desktop.Tests --no-restore --filter "FullyQualifiedName~DirectoryService"`
  - `dotnet test source/Percolator.Simulator.Tests --no-restore`
  - `dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay Scenarios`
- **QMS:** `SYS-ATOMIC-STATE-PERSISTENCE`, `SYS-ISOLATED-PERSONAS`, `SYS-RESULT-DRIVEN-INGRESS`

---

### FIX-GATE-01 ⬜ — Full-Solution Build, Test Suite, Simulator Replay & QMS Compliance Gate

- **Dependencies:** `FIX-01` .. `FIX-37` all `✅` (or `⛔`)
- **Files:**
  - `Modify` `source/plan-refactor.md` (~L3: record completion of `fix-implementation.md` prerequisite gate)
- **Verification Steps:**
  1. `dotnet build source/Percolator.sln --no-restore`
  2. `dotnet test source/Percolator.sln --no-build --verbosity minimal`
  3. `dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay Scenarios`
  4. `pwsh -File source/.gemini/skills/qms-implementation-review-cycle/scripts/validate-qms-compliance.ps1`
- **Verify:** All 4 commands exit `0` (`0` warnings/errors, `0` failed tests, all Simulator scenarios pass, QMS compliance validator green).
- **QMS:** `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `SYS-GROUP-REMOVAL-KEY-ROTATION`, `SYS-DETERMINISTIC-ZEROIZATION`, `SYS-UNTRUSTED-ENDPOINT-SSRF-DENIAL`, `SYS-ISOLATED-PERSONAS`, `DEP-INFRA-SEGREGATION-ROLE`
