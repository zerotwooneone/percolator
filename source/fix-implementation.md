# Missing Features Critical Review & Remediation Plan (`fix-implementation.md`)

Spec: [implementation-plan-spec](spec/implementation-plan.spec.md) — read this spec before modifying this document.

Status: `✅ done` · `🚧 in progress` · `⬜ not started`

**Scope & Execution Rules:**
- **Phase 1 (`AUDIT-01` .. `AUDIT-09`) — Read-Only Critical Investigation:** Inspect each commit from the `missing-features` implementation (`fd112044` through `1fa560f7` — 10 commits across 9 review tickets, combining both `FEAT-INFRA-02` commits into `AUDIT-07`). **Do NOT modify production or test C# code during Phase 1.** Each `AUDIT-*` ticket records concrete candidate findings in Section 2 (`## Candidate Findings Ledger`) and synthesizes/updates concrete executable remediation tickets in Section 3 (`## Remediation Tickets`).
- **Forward Propagation Rule:** Any candidate finding or architectural impact discovered during an `AUDIT-*` ticket **MUST** be written immediately into Section 2 and reflected in the affected `FIX-*` tickets in Section 3 before marking that `AUDIT-*` ticket `✅`.
- **Phase 2 (`FIX-*`) — Ordered Remediation & Verification Gate:** Execute only after all `AUDIT-01` .. `AUDIT-09` tickets are `✅` and reviewed. Any `FIX-*` ticket touching `Percolator.Simulator` **MUST** run `dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay Scenarios` before completion.

```mermaid
flowchart LR
    subgraph P1["Phase 1: Commit-by-Commit Read-Only Critical Audit (Zero Code Edits)"]
        A1["AUDIT-01<br/>fd112044 (FEAT-DOM-01)"]
        A2["AUDIT-02<br/>d73f7dd9 (FEAT-APP-01)"]
        A3["AUDIT-03<br/>5523f198 (FEAT-CHAT-01A)"]
        A4["AUDIT-04<br/>01532e70 (FEAT-CHAT-01B)"]
        A5["AUDIT-05<br/>f5d7872f (FEAT-CHAT-02)"]
        A6["AUDIT-06<br/>6a589fdb (FEAT-INFRA-01)"]
        A7["AUDIT-07<br/>bdeae42c + bdb459b5 (FEAT-INFRA-02)"]
        A8["AUDIT-08<br/>8fd281e3 (FEAT-GATE-01)"]
        A9["AUDIT-09<br/>1fa560f7 (Plan Retirement & QMS Drift)"]
        A1 --> A2 --> A3 --> A4 --> A5 --> A6 --> A7 --> A8 --> A9
    end
    subgraph P2["Phase 2: Remediation & Gate"]
        F0["FIX-01..FIX-NN<br/>Synthesized Remediation Slices"]
        FG["FIX-GATE-01<br/>Full-Solution, Simulator & QMS Gate"]
        F0 --> FG
    end
    P1 --> P2
```

---

## Standard Critical Review Rubric (Applied by Every `AUDIT-*` Prompt)

Every `AUDIT-*` ticket evaluates both the commit diff (`git show <sha>`) **and** the full surrounding files on disk (to catch hidden coupling, duplicate paths, or broken invariants outside diff hunks) across four strict lenses:

1. **Strict DDD & Hexagonal / Onion Architecture (`implementation-plan.spec.md` §4):**
   - Dependency direction (`Domain` $\leftarrow$ `PluginSdk` / `Application` $\leftarrow$ `Apps.*` $\leftarrow$ `Infrastructure` $\leftarrow$ `Desktop` / `Simulator`); zero outward references or feature-plugin types leaked into inner layers or shared infrastructure adapters where an inner port belongs.
   - Aggregate encapsulation (`INV-AGGREGATE-ENCAPSULATION`, `INV-INTERNAL-REHYDRATION`): no public `Rehydrate` or anemic state mutation; domain invariants enforced inside aggregate roots; child collections exposed read-only.
   - Pure ports & boundary mapping (`INV-PURE-DOMAIN-PORTS`, `INV-ADAPTER-HYDRATION-BOUNDARY`): zero Protobuf, EF Core, or transport DTO leakage across port signatures.
   - CQRS separation (`INV-CQRS-SEPARATION`, `INV-CHAT-CQRS-AUTHORITY`): zero write-side aggregate repository hydration on read-only paths; per-channel concurrency serialization (`INV-CHANNEL-SERIALIZATION-GATE`) respected around state read-modify-write flows.
   - Identity as call parameter (never captured in shared service state).
2. **Lazy-AI & Anti-Shortcut Patterns (`implementation-plan.spec.md` §3 & `anti-shortcut-discipline` Rules 1–16):**
   - Primitive obsession (`byte[]`, `Guid`, `string`, `uint`, or raw tuples crossing domain/port boundaries where `[ByteArray]` / `[GuidId]` / domain VOs belong) and sentinel ambiguity (`default`, `(0, 0)`, nullable doublets, boolean control flags).
   - Nullable required constructor parameters (`= null`), service-locator usage (`IServiceProvider` / `GetService<T>()`), or captive scope facades.
   - Silent error swallowing (`catch { }` without logging/telemetry), thrown exceptions on predictable validation hot paths instead of `DomainResult<T>` (`DEC-RESULT-ORIENTED-HOTPATH`), or direct network dispatch bypassing durable `OutboxJob` staging (`DEC-OUTBOX-FIRST`).
   - Duplicate logic left behind after refactors, unanchored reactive subscriptions, or coordinator/harness state backdoors (`SimulatePersonaHost` mutating repositories directly instead of calling domain/application workflows).
3. **Security, Cryptography & Privacy Posture (`RiskRegister.md` & `SystemRequirements.md`):**
   - **Memory zeroization (`SYS-DETERMINISTIC-ZEROIZATION`, `INV-SECRET-ZEROIZATION`):** zero unzeroized heap `byte[]` copies of `ProfileKey`, `IdentityPrivateKey`, `GroupMasterKey`, or signing buffers; `CryptographicOperations.ZeroMemory` on all transient secret spans/buffers; `IDisposable` secret ownership.
   - **Group V2 & Relay Privacy (`SYS-GROUP-REMOVAL-KEY-ROTATION`, `SYS-BLINDED-RELAY-ENVELOPES`, `HAZ-REMOVED-MEMBER-EAVESDROPPING`, `HAZ-KEY-SUBSTITUTION-MITM`):** cryptographic binding of `GroupMemberProfileCredential` (domain separation, channel binding, member ID binding, key-substitution / TOFU / pinned `IdentityKey` checks, monotonic revision rollback defense, admin-subset-of-active ledger invariant, pending-vs-active authorization boundaries, evicted-member exclusion).
   - **SSRF & Untrusted Endpoint Protection (`SYS-UNTRUSTED-ENDPOINT-SSRF-DENIAL`, `SYS-UNTRUSTED-ENDPOINT-CONSENT`, `HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK`):** strict validation of `RelayEndpointUri` / avatar blob endpoints (including empty/null URI fallbacks, scheme/host matching against trusted conversation relays, and relay-only cloaking).
   - **Pre-crypto & DoS bounds (`SYS-PRE-CRYPTO-INGRESS-PROTECTION`, `HAZ-INGRESS-RESOURCE-EXHAUSTION`):** bounded ingress catch-up (cannot trigger repeated relay fetches per spoofed/replayed packet), bounded wire field lengths before allocation.
4. **Unit Test Quality (`unit-testing.md`) & QMS Alignment (`qms-spec.md`):**
   - High-value behavioral/invariant tests (`[TestCase]` matrices, black-box assertions, deterministic time) vs. banned low-value constructor/getter/mock-wiring bloat; zero in-code QMS tags (`// Implements ...`).

---

## Architecture

No production types are introduced during Phase 1 (`AUDIT-01` .. `AUDIT-09`). Types, ports, or relocations required to resolve accepted findings are cataloged below as `AUDIT-*` tickets populate Phase 2:

| Layer | Type | Location | Lifetime / Action |
| :--- | :--- | :--- | :--- |
| *Pending Phase 1 Audit* | *Populated by `AUDIT-01` .. `AUDIT-09`* | *Exact repo-relative path* | *Modify / Move / Create / Delete* |

---

## Phase 1 Tickets — Commit-by-Commit Critical Review (Locate Candidates Only)

### AUDIT-01 ✅ — Critical Review of `fd112044` (`FEAT-DOM-01`: Domain & `PluginSdk` Ledger Mutations, `GroupMemberProfileCredential`, `IdentityProfile.ProfileRevision` & `FetchedProfileSlot`)

**Verified:** `git show fd112044` (10 files, +309/−8) + full file reads of `GroupMemberProfileCredential`, `GroupChannel`, `ChannelMember`, `IdentityProfile`, `RelayGroupLedger`, `MembershipState`, `ICryptoEngine`, `ProfileKey`, `IProfilePorts`, `GuidIdGenerator` (endianness check). 10 candidates recorded (`CAND-01`..`CAND-10`: 7 accepted → `FIX-01`..`FIX-08`; `CAND-04` + `CAND-09` dismissed with rationale). Only `fix-implementation.md` modified.

- **Target Commit:** `fd112044aca4ce5267ac63cb7fe18349f75f88a6`
- **Files in Commit:**
  - `source/Percolator.Domain/Channels/Model/ChannelMember.cs`
  - `source/Percolator.Domain/Channels/Model/GroupChannel.cs`
  - `source/Percolator.Domain/Channels/ValueObjects/GroupMemberProfileCredential.cs`
  - `source/Percolator.Domain/Delivery/Hosting/GroupLedgerMutationKind.cs`
  - `source/Percolator.Domain/Delivery/Hosting/RelayGroupLedger.cs`
  - `source/Percolator.Domain/Identities/Model/IdentityProfile.cs`
  - `source/Percolator.PluginSdk/Events/GroupRosterSynchronizedApplicationEvent.cs`
  - `source/Percolator.PluginSdk/Profiles/IProfilePorts.cs`
  - `source/Percolator.Domain.Tests/Channels/GroupChannelTests.cs`
  - `source/Percolator.Domain.Tests/Delivery/RelayGroupLedgerTests.cs`
- **Execution Prompt:**
  > Critically review commit `fd112044aca4ce5267ac63cb7fe18349f75f88a6` (`FEAT-DOM-01`) by inspecting `git show fd112044aca4ce5267ac63cb7fe18349f75f88a6` and reading the full current contents of every touched file. Look for violations of our strict DDD hexagonal architecture, lazy AI patterns, and any potential weakening or bypassing of our security or privacy features — specifically checking: (1) secret zeroization and raw `byte[]` retention inside `GroupMemberProfileCredential` (`_profileKeyBytes`, `BuildSigningPayload` heap allocations, missing `IDisposable` or VO encapsulation, `TryWriteBytes` endianness consistency vs `ToByteArray()`), (2) `IdentityProfile.Rehydrate` visibility (`public` vs `internal` per `INV-INTERNAL-REHYDRATION`) and primitive `uint` revision usage, (3) `GroupChannel` role/invite/profile mutation invariants (e.g., `ModifyMemberProfile` authorization, demoting the last admin, `Invited` member credential stripping, `Rebase` validation), (4) `RelayGroupLedger` authorization invariants for `ModifyRole` and `ModifyMemberProfile` (e.g., whether an active non-admin `ModifyMemberProfile` commit could alter `EncryptedStateBlob`, `Title`, timer, or epoch metadata unchecked on the relay), and (5) `PluginSdk` port/event purity and `unit-testing.md` compliance. **Do NOT fix any code.** Record every candidate issue with exact `file:line` citations, severity, and violated rule/QMS ID in Section 2 (`## Candidate Findings Ledger`), and draft/update corresponding `FIX-*` tickets in Section 3.
- **Verify:** `git status --porcelain` shows only `source/fix-implementation.md` modified; candidate findings for `AUDIT-01` recorded in Section 2.
- **QMS:** `INV-AGGREGATE-ENCAPSULATION`, `INV-INTERNAL-REHYDRATION`, `INV-PURE-DOMAIN-PORTS`, `INV-SECRET-ZEROIZATION`, `SYS-DETERMINISTIC-ZEROIZATION`, `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `SYS-GROUP-REMOVAL-KEY-ROTATION`, `HAZ-REMOVED-MEMBER-EAVESDROPPING`, `HAZ-KEY-SUBSTITUTION-MITM`

---

### AUDIT-02 ✅ — Critical Review of `d73f7dd9` (`FEAT-APP-01`: `RosterEntry` Credential, `GroupStateSynchronizer` & Ingress Pending-Author Catch-Up)

**Verified:** `git show d73f7dd9` (6 files, +368/−3) + full reads of `GroupStateSynchronizer` (265 lines), `InboundIngressPipeline` (726 lines), `IGroupWireCodec`, `IGroupStateSynchronizer`, `IChannelLockService`, `KeyedSemaphoreLockService` refs, and `AppHostPipelineTests` diff. 8 candidates recorded (`CAND-11`..`CAND-18`: 6 accepted → `FIX-09`..`FIX-13`; `CAND-17` dismissed — pre-existing ctor pattern). Only `fix-implementation.md` modified.

- **Target Commit:** `d73f7dd942a90d7b2129d404733b71bcfcf94155`
- **Files in Commit:**
  - `source/Percolator.Application/DependencyInjection/ApplicationServiceCollectionExtensions.cs`
  - `source/Percolator.Application/Groups/GroupStateSynchronizer.cs`
  - `source/Percolator.Application/Ingress/InboundIngressPipeline.cs`
  - `source/Percolator.Application/Ports/IGroupStateSynchronizer.cs`
  - `source/Percolator.Application/Ports/IGroupWireCodec.cs`
  - `source/Percolator.Application.Tests/Ingress/AppHostPipelineTests.cs`
- **Execution Prompt:**
  > Critically review commit `d73f7dd942a90d7b2129d404733b71bcfcf94155` (`FEAT-APP-01`) by inspecting `git show d73f7dd942a90d7b2129d404733b71bcfcf94155` and reading the full current contents of every touched file. Look for violations of our strict DDD hexagonal architecture, lazy AI patterns, and any potential weakening or bypassing of our security or privacy features — specifically checking: (1) concurrency serialization (`INV-CHANNEL-SERIALIZATION-GATE`) when `GroupStateSynchronizer.ReconcileFromRelayAsync` reads, rebases, and saves `GroupChannel` + `GroupCredentials` (and whether `InboundIngressPipeline.ProcessGroupAsync` already holds or deadlocks on the channel lock), (2) silent exception swallowing (`catch (Exception)` in `TryIngestEndorsementsAsync`), sentinel fallbacks (`group.Members.FirstOrDefault()?.Id ?? default` in `BuildMembersFromRoster`, resetting `MembershipState.Active` joined-at/epoch to `EpochNumber.Genesis` + `UtcNow` on every rebase), (3) remote DoS / amplification risk in `InboundIngressPipeline.ProcessGroupAsync` if a pending or spoofed sender triggers unthrottled relay `FetchGroupStateAsync` network round-trips on every inbound frame, (4) `InboundIngressPipeline`'s 21-parameter constructor bloat and responsibility boundaries, and (5) `RosterEntry` optional `null` defaults and `AppHostPipelineTests` test quality. **Do NOT fix any code.** Record every candidate issue with exact `file:line` citations, severity, and violated rule/QMS ID in Section 2, and draft/update corresponding `FIX-*` tickets in Section 3.
- **Verify:** `git status --porcelain` shows only `source/fix-implementation.md` modified; candidate findings for `AUDIT-02` recorded in Section 2.
- **QMS:** `INV-CHANNEL-SERIALIZATION-GATE`, `INV-PAYLOAD-OPACITY`, `INV-APP-EVENT-BUS-DECOUPLING`, `DEC-RESULT-ORIENTED-HOTPATH`, `SYS-PRE-CRYPTO-INGRESS-PROTECTION`, `SYS-GROUP-REMOVAL-KEY-ROTATION`, `HAZ-INGRESS-RESOURCE-EXHAUSTION`, `HAZ-REMOVED-MEMBER-EAVESDROPPING`

---

### AUDIT-03 ✅ — Critical Review of `5523f198` (`FEAT-CHAT-01A`: `FetchedProfileSlot` Alignment, `CommitGroupMutationAsync` & Non-Contact Fan-Out Fix)

**Verified:** `git show 5523f198` (5 files, +245/−599) + full reads of `GroupLifecycleService` (1159 lines) and `ChatPayloadHandler` (key sections), all touched test doubles, and `PairwiseSessionEstablishment`/`_localDeviceContext` usage greps. 9 candidates recorded (`CAND-19`..`CAND-27`: 6 accepted → `FIX-14`..`FIX-19` + `FIX-12`/`FIX-13` scope extensions; `CAND-26`/`CAND-27` dismissed). Only `fix-implementation.md` modified.

- **Target Commit:** `5523f198d5d94c170873b0e1ddcc6451c20a447b`
- **Files in Commit:**
  - `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs`
  - `source/Percolator.Apps.Chat/Ingress/ChatPayloadHandler.cs`
  - `source/Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs`
  - `source/Percolator.Apps.Chat.Tests/TestDoubles/FakeProfileDeliveryClient.cs`
  - `source/Percolator.Apps.Chat.Tests/TestDoubles/GroupLifecycleTestDoubles.cs`
- **Execution Prompt:**
  > Critically review commit `5523f198d5d94c170873b0e1ddcc6451c20a447b` (`FEAT-CHAT-01A`) by inspecting `git show 5523f198d5d94c170873b0e1ddcc6451c20a447b` and reading the full current contents of every touched file. Look for violations of our strict DDD hexagonal architecture, lazy AI patterns, and any potential weakening or bypassing of our security or privacy features — specifically checking: (1) `CommitGroupMutationAsync` atomicity and crash-safety (`SYS-ATOMIC-STATE-PERSISTENCE`, `DEC-OUTBOX-FIRST`) between relay ledger commit, local `GroupChannel`/`GroupCredentials` persistence, SenderKey invalidation, and `SignedGroupChange` MRM / pairwise outbox fan-out, (2) non-contact fan-out privacy and routing (`SYS-BLINDED-RELAY-ENVELOPES`, `GroupSendFullToken` / MRM `0x23` vs pairwise fallback, ensuring non-contacts do not fail silently or leak metadata), (3) whether refactoring to `IGroupStateSynchronizer` dropped any subtle authorization, epoch-regression, `SignedGroupChange` signature/author validation (`INV-CHAT-SENDER-AUTH`), or SenderKey rotation guarantees previously present in `GroupLifecycleService`, (4) `FetchedProfileSlot` revision handling in `ChatPayloadHandler` (rollback checks against `HostedRevision` vs inner encrypted `ProfileMetadata.Revision`), and (5) leftover dead helpers or shortcut test doubles. **Do NOT fix any code.** Record every candidate issue with exact `file:line` citations, severity, and violated rule/QMS ID in Section 2, and draft/update corresponding `FIX-*` tickets in Section 3.
- **Verify:** `git status --porcelain` shows only `source/fix-implementation.md` modified; candidate findings for `AUDIT-03` recorded in Section 2.
- **QMS:** `INV-CHAT-CQRS-AUTHORITY`, `INV-CHAT-SENDER-AUTH`, `DEC-OUTBOX-FIRST`, `SYS-ATOMIC-STATE-PERSISTENCE`, `SYS-BLINDED-RELAY-ENVELOPES`, `SYS-GROUP-REMOVAL-KEY-ROTATION`, `HAZ-CRASH-STATE-DESYNC`, `HAZ-REMOVED-MEMBER-EAVESDROPPING`, `HAZ-RELAY-HEADER-CORRELATION`

---

### AUDIT-04 ✅ — Critical Review of `01532e70` (`FEAT-CHAT-01B`: `ChangeMemberRoleAsync`, `InviteGroupMemberAsync`, `UpdateOwnMemberProfileAsync` & Credential Signing)

**Verified:** `git show 01532e70` (5 files, +252/−2) + cross-verification against `GroupChannel.InviteMember`/`ChangeMemberRole`/`PromotePendingMember` domain guards, `RelayGroupLedger` admin/member mutation rules, `DirectChannelStatus`, and `PeerContact` trust/state enums. 8 candidates recorded (`CAND-28`..`CAND-35`: 5 accepted → `FIX-20`..`FIX-24`; `CAND-33`/`CAND-34` dismissed). Only `fix-implementation.md` modified.

- **Target Commit:** `01532e70736c4324bdb86f803c8447aabc7308e1`
- **Files in Commit:**
  - `source/Percolator.Apps.Chat/Features/Groups/GroupCommands.cs`
  - `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs`
  - `source/Percolator.Apps.Chat/Features/Groups/IGroupLifecycleService.cs`
  - `source/Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs`
  - `source/Percolator.Apps.Chat.Tests/TestDoubles/FakeGroupLifecycleService.cs`
- **Execution Prompt:**
  > Critically review commit `01532e70736c4324bdb86f803c8447aabc7308e1` (`FEAT-CHAT-01B`) by inspecting `git show 01532e70736c4324bdb86f803c8447aabc7308e1` and reading the full current contents of every touched file. Look for violations of our strict DDD hexagonal architecture, lazy AI patterns, and any potential weakening or bypassing of our security or privacy features — specifically checking: (1) private identity key and `ProfileKey` zeroization during `GroupMemberProfileCredential.CreateSigned` inside `CreateGroupAsync`, `AcceptGroupInvitationAsync`, and `UpdateOwnMemberProfileAsync` (`SYS-DETERMINISTIC-ZEROIZATION`), (2) `InviteGroupMemberAsync` security & consent gates (`DEC-PAIRWISE-GROUP-INVITES`, `SYS-CONTACT-CONSENT-GATE` — verifying an active 1:1 `DirectChannel` on the **same** relay exists before adding `Pending` to the relay ledger and transmitting `GroupInvitationDto`, handling re-invites or inviting blocked/unapproved peers, and SenderKey / epoch impact), (3) `ChangeMemberRoleAsync` authorization & edge cases (promoted admin promoting/demoting others, self-demotion of sole admin, pending member target rejection, `AdminUuidCiphertexts` parity with `GroupChannel` roles), (4) whether existing members' `ProfileCredential`s are preserved losslessly when any member commits a roster mutation (`ModifyRole`, `AddPending`, `PromotePending`, `DeleteMember`, `ModifyMemberProfile`), and (5) `UpdateOwnMemberProfileAsync` revision consistency when no profile has been uploaded to the group's relay yet. **Do NOT fix any code.** Record every candidate issue with exact `file:line` citations, severity, and violated rule/QMS ID in Section 2, and draft/update corresponding `FIX-*` tickets in Section 3.
- **Verify:** `git status --porcelain` shows only `source/fix-implementation.md` modified; candidate findings for `AUDIT-04` recorded in Section 2.
- **QMS:** `DEC-PAIRWISE-GROUP-INVITES`, `DEC-OUTBOX-FIRST`, `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `SYS-CONTACT-CONSENT-GATE`, `SYS-DETERMINISTIC-ZEROIZATION`, `HAZ-KEY-SUBSTITUTION-MITM`, `HAZ-REMOVED-MEMBER-EAVESDROPPING`

---

### AUDIT-05 ✅ — Critical Review of `f5d7872f` (`FEAT-CHAT-02`: `GroupRosterProfileSyncService` & `ProfileSyncWorkflow` Group Update)

**Verified:** `git show f5d7872f` (6 files, +397/−1, full 486-line diff) + `ProfileSyncWorkflow.cs` (161 lines) + cross-verification against `IPeerProfileRepository`/`IBlobStorageService`/`BlobStorageService` ports and `GroupRosterProfileSyncHost` call site. 7 candidates recorded (`CAND-36`..`CAND-42`: 6 accepted → `FIX-25`..`FIX-28`; `CAND-42` dismissed as layer-unverifiable, cross-ref `AUDIT-07`). Only `fix-implementation.md` modified.

- **Target Commit:** `f5d7872f1b2998ba5a84c958932703428c31339f`
- **Files in Commit:**
  - `source/Percolator.Apps.Chat/DependencyInjection/ServiceCollectionExtensions.cs`
  - `source/Percolator.Apps.Chat/Features/Profiles/GroupRosterProfileSyncService.cs`
  - `source/Percolator.Apps.Chat/Features/Profiles/ProfileSyncWorkflow.cs`
  - `source/Percolator.Apps.Chat.Tests/Features/Profiles/GroupRosterProfileSyncServiceTests.cs`
  - `source/Percolator.Apps.Chat.Tests/Features/Profiles/ProfileSyncWorkflowTests.cs`
  - `source/Percolator.Apps.Chat.Tests/TestDoubles/InMemoryChannelRepository.cs`
- **Execution Prompt:**
  > Critically review commit `f5d7872f1b2998ba5a84c958932703428c31339f` (`FEAT-CHAT-02`) by inspecting `git show f5d7872f1b2998ba5a84c958932703428c31339f` and reading the full current contents of every touched file (plus `IBlobStorageService` / `IPeerProfileRepository` implementations for context). Look for violations of our strict DDD hexagonal architecture, lazy AI patterns, and any potential weakening or bypassing of our security or privacy features — specifically checking: (1) **Identity-key pinning & cross-persona / non-contact spoofing (`HAZ-KEY-SUBSTITUTION-MITM`):** in `GroupRosterProfileSyncService`, when `pinnedKey` is `null` for a non-contact co-member, does accepting `cred.IdentityPublicKey` self-signed inside the group roster allow a malicious group admin/member to overwrite `IPeerProfileRepository` (keyed only by `member.Id` without `localOwnerId`?) or poison identity trust across personas/groups?, (2) **Multi-persona tenant isolation (`SYS-ISOLATED-PERSONAS`):** check whether `IPeerProfileRepository.GetByPeerIdAsync(member.Id)` / `SaveAsync` and `_deviceRegistrationStore.GetIdentityKeyAsync(member.Id)` are scoped to `localOwnerId` or leak profile/key state across isolated local personas in the same vault, (3) **SSRF & untrusted avatar endpoint validation (`SYS-UNTRUSTED-ENDPOINT-SSRF-DENIAL`, `SYS-UNTRUSTED-ENDPOINT-CONSENT`, `HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK`):** inspect lines 157–167 where `string.IsNullOrWhiteSpace(avatarRef.RelayEndpointUri)` unconditionally passes into `_blobStorage.DownloadBlobAsync(new BlobDownloadRequest(avatarRef))` (what endpoint does `DownloadBlobAsync` contact when `RelayEndpointUri` is empty, or does `linkedRelays` allow cross-relay correlation?), plus silent `catch (Exception)` swallowing on line 165, (4) **Authenticated vs unauthenticated profile/avatar fetch privacy (`HAZ-RELAY-HEADER-CORRELATION`):** verify whether `FetchProfileAsync` and `DownloadBlobAsync` reveal the fetching member's identity to the relay, and (5) **`ProfileSyncWorkflow` group fan-out:** check whether updating a local profile automatically uploads to every group relay and rotates/commits `UpdateOwnMemberProfileAsync` across active groups or risks cross-relay `ProfileKey` / `IdentityId` correlation (`HAZ-CROSS-RELAY-IDENTITY-CORRELATION`). **Do NOT fix any code.** Record every candidate issue with exact `file:line` citations, severity, and violated rule/QMS ID in Section 2, and draft/update corresponding `FIX-*` tickets in Section 3.
- **Verify:** `git status --porcelain` shows only `source/fix-implementation.md` modified; candidate findings for `AUDIT-05` recorded in Section 2.
- **QMS:** `SYS-ISOLATED-PERSONAS`, `SYS-UNTRUSTED-ENDPOINT-SSRF-DENIAL`, `SYS-UNTRUSTED-ENDPOINT-CONSENT`, `SYS-BLINDED-RELAY-ENVELOPES`, `HAZ-KEY-SUBSTITUTION-MITM`, `HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK`, `HAZ-CROSS-RELAY-IDENTITY-CORRELATION`, `HAZ-RELAY-HEADER-CORRELATION`

---

### AUDIT-06 ✅ — Critical Review of `6a589fdb` (`FEAT-INFRA-01`: Protos, `ProtobufGroupWireCodec`, `GrpcProfileDeliveryClient` & Transport DI)

**Verified:** `git show 6a589fdb` (9 files, +74/−16) + full reads of `ProtobufGroupWireCodec.cs` (249 lines), `AnonymousGroupRelayEndpoint.cs` (327 lines), `GrpcProfileDeliveryClient.cs` (240 lines), `ProtobufGroupWireCodecTests.cs` (179 lines — no credential round-trip coverage confirmed), `profile.proto`, `group_wire.proto`, `anonymous_group.proto`, and `RelayGroupLedger` ModifyMemberProfile role-set semantics. 8 candidates recorded (`CAND-43`..`CAND-50`: 6 accepted → `FIX-29`..`FIX-33` + `FIX-15` extension; `CAND-49`/`CAND-50` dismissed). Only `fix-implementation.md` modified.

- **Target Commit:** `6a589fdb37a61032ed5a2f8cb7c92ca42def2d17`
- **Files in Commit:**
  - `source/Percolator.Infrastructure/DependencyInjection/InfrastructureServiceCollectionExtensions.cs`
  - `source/Percolator.Infrastructure/Protos/anonymous_group.proto`
  - `source/Percolator.Infrastructure/Protos/group_wire.proto`
  - `source/Percolator.Infrastructure/Serialization/ProtobufGroupWireCodec.cs`
  - `source/Percolator.Infrastructure/Transport/Endpoints/AnonymousGroupRelayEndpoint.cs`
  - `source/Percolator.Infrastructure/Transport/GrpcAnonymousGroupRelayClient.cs`
  - `source/Percolator.Infrastructure/Transport/GrpcProfileDeliveryClient.cs`
  - `source/Percolator.Infrastructure.Tests/Transport/Endpoints/AnonymousGroupRelayEndpointTests.cs`
  - `source/Percolator.Infrastructure.Tests/Transport/GrpcProfileDeliveryClientTests.cs`
- **Execution Prompt:**
  > Critically review commit `6a589fdb37a61032ed5a2f8cb7c92ca42def2d17` (`FEAT-INFRA-01`) by inspecting `git show 6a589fdb37a61032ed5a2f8cb7c92ca42def2d17` and reading the full current contents of every touched file (plus `ProtobufGroupWireCodecTests.cs`). Look for violations of our strict DDD hexagonal architecture, lazy AI patterns, and any potential weakening or bypassing of our security or privacy features — specifically checking: (1) `ProtobufGroupWireCodec` bounds validation before allocation (`DEC-RESULT-ORIENTED-HOTPATH` — malformed `IdentityKey` / 32-byte `ProfileKey` / 64-byte `Signature` / `ProfileRevision == 0` in `group_wire.proto` throwing exceptions instead of returning `DomainResult.Failure`, and zeroization of decrypted roster plaintext & `ProfileKey` bytes), (2) `AnonymousGroupRelayEndpoint` handling of `ModifyRole` and `ModifyMemberProfile` (verifying ZK presentation, rate limiting, frame size ceilings, and ensuring an active non-admin calling `ModifyMemberProfile` cannot hijack group state or bypass admin-only fields on the relay), (3) `GrpcProfileDeliveryClient.FetchProfileAsync` (`HostedRevision` validation when `0`, SSRF/scheme validation, unauthenticated vs bearer channel usage, exception-to-`DomainResult` mapping), (4) DI lifetime correctness in `InfrastructureServiceCollectionExtensions`, and (5) whether `ProtobufGroupWireCodecTests.cs` actually received the round-trip tests promised by `missing-features.md` (note its absence from `git show --stat 6a589fdb`!). **Do NOT fix any code.** Record every candidate issue with exact `file:line` citations, severity, and violated rule/QMS ID in Section 2, and draft/update corresponding `FIX-*` tickets in Section 3.
- **Verify:** `git status --porcelain` shows only `source/fix-implementation.md` modified; candidate findings for `AUDIT-06` recorded in Section 2.
- **QMS:** `INV-ADAPTER-HYDRATION-BOUNDARY`, `DEC-RESULT-ORIENTED-HOTPATH`, `SYS-RESULT-DRIVEN-INGRESS`, `SYS-PRE-CRYPTO-INGRESS-PROTECTION`, `SYS-DETERMINISTIC-ZEROIZATION`, `HAZ-INGRESS-RESOURCE-EXHAUSTION`

---

### AUDIT-07 ✅ — Critical Review of `bdeae42c` + `bdb459b5` (`FEAT-INFRA-02`: SQLite Columns, Repositories & `GroupRosterProfileSyncHost`)

**Verified:** `git show` on both commits (8 files, +151/−4) + full reads of `SqliteChannelRepository` member mapping, `GroupRosterProfileSyncHost.cs`, `SqliteDatabaseMigrator.cs` (no EF migrations → `CREATE IF NOT EXISTS` no-op confirmed), `SqlCipherSchemaMigrator.cs`, and `SqliteIdentityProfileRepository` clamps; test-coverage grep confirmed missing `ProfileCredential` round-trip. 5 candidates recorded (`CAND-51`..`CAND-55`: 4 accepted → `FIX-34`/`FIX-35` + `FIX-30`/`FIX-33` extensions; `CAND-54` dismissed — purge verified). Only `fix-implementation.md` modified.

- **Target Commits (Combined into Single Ticket):**
  - `bdeae42c9ea98758828a5f3d3cffdab2ffa0195f` (`FEAT-INFRA-02 — Infrastructure Persistence & Event Worker: SQLite Columns & GroupRosterProfileSyncHost`)
  - `bdb459b5f6b27cc2d089272c9763724e0858c541` (`more FEAT-INFRA-02 — Infrastructure Persistence & Event Worker: SQLite Columns & GroupRosterProfileSyncHost`)
- **Files Across Both Commits:**
  - `source/Percolator.Infrastructure/DependencyInjection/InfrastructureServiceCollectionExtensions.cs`
  - `source/Percolator.Infrastructure/Persistence/Entities/ChannelEntities.cs`
  - `source/Percolator.Infrastructure/Persistence/Entities/IdentityProfileEntities.cs`
  - `source/Percolator.Infrastructure/Persistence/PercolatorDbContext.cs`
  - `source/Percolator.Infrastructure/Persistence/Repositories/SqliteChannelRepository.cs`
  - `source/Percolator.Infrastructure/Persistence/Repositories/SqliteIdentityProfileRepository.cs`
  - `source/Percolator.Infrastructure/Transport/Workers/GroupRosterProfileSyncHost.cs`
  - `source/Percolator.Infrastructure.Tests/Persistence/Vault/SqliteIdentityProfileRepositoryTests.cs`
- **Execution Prompt:**
  > Critically review commits `bdeae42c9ea98758828a5f3d3cffdab2ffa0195f` and `bdb459b5f6b27cc2d089272c9763724e0858c541` (`FEAT-INFRA-02`) together by inspecting `git show bdeae42c9ea98758828a5f3d3cffdab2ffa0195f bdb459b5f6b27cc2d089272c9763724e0858c541` and reading the full current contents of every touched file (plus `Percolator.Infrastructure.csproj` and `SqliteChannelRepositoryTests.cs`). Look for violations of our strict DDD hexagonal architecture, lazy AI patterns, and any potential weakening or bypassing of our security or privacy features — specifically checking: (1) **Hexagonal / Layering violation in `GroupRosterProfileSyncHost.cs`:** verify why `Percolator.Infrastructure` directly imports `using Percolator.Apps.Chat.Features.Profiles;` (`IGroupRosterProfileSyncService`) and uses service-locator `scope.ServiceProvider.GetService<IGroupRosterProfileSyncService>()` (`anti-shortcut-discipline` Rule 9) instead of hosting the subscriber in `Apps.Chat` or behind an inner `PluginSdk`/`Application` port, plus check `INV-STAGE2-HOST-ISOLATION` (ensuring `GroupRosterProfileSyncHost` is never started pre-unlock and tears down cleanly on vault lock), (2) **Nullable quartet / sentinel clamping in SQLite persistence:** check the 4 nullable columns on `ChatChannelMemberEntity` (`MemberProfileKey`, `MemberIdentityPublicKey`, `MemberProfileRevision`, `MemberProfileSignature`), partial/corrupt column silent drop vs detection in `SqliteChannelRepository.MapMemberToDomain`, and `Math.Max(1u, ...)` clamping in `SqliteChannelRepository` / `SqliteIdentityProfileRepository`, (3) **Retention & Tombstone Scrubbing (`SYS-RETENTION-PURGE`):** verify that when a member leaves/is evicted or a group/persona is deleted, `MemberProfileKey` and signature blobs are purged from `chat_channel_members`, and (4) **Missing promised round-trip test:** check whether `SqliteChannelRepositoryTests.cs` actually received the `ChannelMember.ProfileCredential` round-trip test required by `missing-features.md` (note its absence from both commits!). **Do NOT fix any code.** Record every candidate issue with exact `file:line` citations, severity, and violated rule/QMS ID in Section 2, and draft/update corresponding `FIX-*` tickets in Section 3.
- **Verify:** `git status --porcelain` shows only `source/fix-implementation.md` modified; candidate findings for `AUDIT-07` recorded in Section 2.
- **QMS:** `DEP-INFRA-SEGREGATION-ROLE`, `INV-STAGE2-HOST-ISOLATION`, `INV-ADAPTER-HYDRATION-BOUNDARY`, `DEC-NO-DOUBLE-ENCRYPTION`, `DEC-RELATIONAL-OVER-JSON`, `SYS-RETENTION-PURGE`, `SYS-LOCK-TEARDOWN-AND-ZEROIZATION`

---

### AUDIT-08 ✅ — Critical Review of `8fd281e3` (`FEAT-GATE-01`: Simulator Surface Alignment & Full-Solution Gate)

**Verified:** `git show 8fd281e3` (3 files, +52) + full read of `SimulatedPersonaHost.cs` (869 lines) + `PersonaNodeFacade.cs` facade region + grep-verified `IncrementProfileRevision`/`BroadcastProfileToActiveContactsAsync` have **zero production callers** (tests + simulator only). 4 candidates recorded (`CAND-56`..`CAND-59`: 3 accepted → `FIX-36`/`FIX-37`; `CAND-59` dismissed — matches existing `EvictGroupMemberAsync` convention). Only `fix-implementation.md` modified.

- **Target Commit:** `8fd281e39520ec7ddca67f2d39a9fde606d254a8`
- **Files in Commit:**
  - `source/Percolator.Simulator/Features/Nodes/IPersonaNodeFacade.cs`
  - `source/Percolator.Simulator/Features/Nodes/PersonaNodeFacade.cs`
  - `source/Percolator.Simulator/Features/Topology/SimulatedPersonaHost.cs`
- **Execution Prompt:**
  > Critically review commit `8fd281e39520ec7ddca67f2d39a9fde606d254a8` (`FEAT-GATE-01`) by inspecting `git show 8fd281e39520ec7ddca67f2d39a9fde606d254a8` and reading the full current contents of every touched file (plus checking `Percolator.Desktop` for parity). Look for violations of our strict DDD hexagonal architecture, lazy AI patterns, and any potential weakening or bypassing of our security or privacy features — specifically checking: (1) **Coordinator / Harness State Backdoor (`anti-shortcut-discipline` Rules 3, 9, 14):** inspect `SimulatedPersonaHost.PublishProfileAsync` (`while (identityProfile.ProfileRevision < ProfileRevision) identityProfile.IncrementProfileRevision();` mutating `IIdentityProfileRepository` directly from the simulator host instead of the production profile-upload workflow owning `IdentityProfile.ProfileRevision` progression — which would mean `Percolator.Desktop` or real clients never increment `IdentityProfile.ProfileRevision`!), (2) **`PersonaNodeFacade` scope/service-locator & observability (`anti-shortcut-discipline` Rules 6 & 9):** inspect `ChangeGroupMemberRoleAsync`, `InviteGroupMemberAsync`, and `UpdateOwnGroupProfileAsync` for failure logging/signaling on `ISimulatorLogSink` / `ISimulatorStateBus`, (3) **Desktop / Production Parity:** verify whether real production callers (`ProfileSyncWorkflow` or `Percolator.Desktop` profile edit flows) actually increment `IdentityProfile.ProfileRevision` and call `UpdateOwnMemberProfileAsync` when a user updates their display name, bio, or avatar, or if the feature only works when `SimulatedPersonaHost` manually bumps it. **Do NOT fix any code.** Record every candidate issue with exact `file:line` citations, severity, and violated rule/QMS ID in Section 2, and draft/update corresponding `FIX-*` tickets in Section 3.
- **Verify:** `git status --porcelain` shows only `source/fix-implementation.md` modified; candidate findings for `AUDIT-08` recorded in Section 2.
- **QMS:** `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `INV-AGGREGATE-ENCAPSULATION`

---


---

## Candidate Findings Ledger (Populated During `AUDIT-01` .. `AUDIT-09`)

Each candidate located during Phase 1 MUST be appended to this table immediately upon completing its `AUDIT-*` ticket. Do **not** delete rejected candidates — mark their disposition (`Accepted -> FIX-NN` or `Dismissed (rationale)`).

| Finding ID | Source Ticket (`Commit`) | Severity (`Critical` / `High` / `Medium` / `Low`) | Category (`DDD/Hex` · `Lazy-AI` · `Security/Privacy` · `Tests/QMS`) | Exact Location (`path:lines`) | Candidate Issue & Violated Invariant / Hazard | Disposition / Target `FIX-*` |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `CAND-01` | `AUDIT-01` (`fd112044`) | **High** | `Security/Privacy` | `Percolator.Domain/Channels/ValueObjects/GroupMemberProfileCredential.cs:12-34,39-68` | `ProfileKey`-grade secret material retained as plain `byte[] _profileKeyBytes` with no `IDisposable`/zeroization (peer VO `ProfileKey` implements `ISensitiveSecret` + `Zeroize()` — the credential holds equivalent capability); `BuildSigningPayload` heap buffer (contains 32B `profileKey32`) abandoned unzeroized in both `CreateSigned` and `VerifySignature`. Violates `SYS-DETERMINISTIC-ZEROIZATION`, `INV-SECRET-ZEROIZATION` | `Accepted -> FIX-01` |
| `CAND-02` | `AUDIT-01` (`fd112044`) | **High** | `Security/Privacy` | `Percolator.Domain/Delivery/Hosting/RelayGroupLedger.cs:209-212,292-301,307` | `CommitMutation` accepts caller-supplied `EncryptedEntriesBlob` for non-admin self-service mutations (`ModifyMemberProfile`; also pre-existing `PromotePending`/`DeletePending`). The blob is opaque to the relay, so **any active member can commit `ModifyMemberProfile` with a fully rewritten roster** — title, timer, and rendered member entries/roles — while ledger role ciphertext sets stay intact. Client-side `GroupChannel.Rebase` consumes that roster, so admin-only invariants are bypassable in the member-visible view. Weakens `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `SYS-GROUP-REMOVAL-KEY-ROTATION`, `HAZ-REMOVED-MEMBER-EAVESDROPPING` | `Accepted -> FIX-02A..D` (architectural; `DEC-*` gate — Signal-V2 structured relay state, split inward-out) |
| `CAND-03` | `AUDIT-01` (`fd112044`) | **Medium** | `Security/Privacy` | `Percolator.Domain/Channels/Model/GroupChannel.cs:459-474,67-108,238-266` | `UpdateMemberProfileCredential`, `CreateGenesis` (`creatorProfileCredential`), and `PromotePendingMember` (`profileCredential`) store credentials without verifying the signature or binding the credential to the actor (`VerifySignature` requires `ICryptoEngine`, available as a domain port). Readers verify downstream so integrity holds at read path, but the aggregate persists/propagates unverifiable material. Weakens `HAZ-KEY-SUBSTITUTION-MITM` defense-in-depth | `Accepted -> FIX-03` |
| `CAND-04` | `AUDIT-01` (`fd112044`) | — | `DDD/Hex` | `Percolator.Domain/Identities/Model/IdentityProfile.cs:33-55` | `Rehydrate` is `public` vs `INV-INTERNAL-REHYDRATION` (`internal` + `[InternalsVisibleTo]`) | `Dismissed` — pre-existing repo-wide convention (`GroupChannel.Rehydrate`, `RelayGroupLedger.Rehydrate` are also `public` + `[EditorBrowsable(Never)]`); not introduced by this commit. Track as separate design-drift remediation, not here |
| `CAND-05` | `AUDIT-01` (`fd112044`) | **Low** | `Lazy-AI` | `Percolator.Domain/Identities/Model/IdentityProfile.cs:16,41,115` | `ProfileRevision` is bare `uint` (primitive obsession, consistent w/ `ProfileMetadata.Revision` convention → noted only); `Rehydrate` default `profileRevision = 1` silently masks an unpersisted column (revision silently rolls back to 1); `IncrementProfileRevision()` is a public unguarded mutator callable outside any profile-upload flow — enables harness-side spoofing (see `AUDIT-08`) | `Accepted -> FIX-04` (required param + mutator discipline) |
| `CAND-06` | `AUDIT-01` (`fd112044`) | **Low** | `DDD/Hex` | `Percolator.Domain/Channels/Model/GroupChannel.cs:459-474` | `UpdateMemberProfileCredential` bumps `CurrentEpoch` but emits **no domain event**, unlike every sibling mutation (`MemberInvitedEvent`, `MemberJoinedEvent`, `ChannelMemberRoleChangedEvent`, `GroupRenamedEvent`) — event-driven projections/consumers cannot observe the credential change | `Accepted -> FIX-05` |
| `CAND-07` | `AUDIT-01` (`fd112044`) | **Medium** | `Security/Privacy` | `Percolator.Domain/Channels/Model/GroupChannel.cs:571-588` | `Rebase` silently restores the previous credential when a rebased active member lacks one — masks deliberate credential removal/replacement, propagates stale `ProfileRevision`/`IdentityPublicKey` forward indefinitely, and silently dedups duplicate member IDs (`TryAdd` skip) instead of failing | `Accepted -> FIX-06` |
| `CAND-08` | `AUDIT-01` (`fd112044`) | **Low** | `Lazy-AI` | `Percolator.Domain/Channels/Model/ChannelMember.cs:32`; `GroupChannel.cs:255-258,470` | `ChannelMember` ctor silently drops `profileCredential` for non-`Active` states (silent data loss on bad input); `SetProfileCredential`'s `DomainResult` ignored at both call sites (benign today — guarded `IsActive` — but brittle under future precondition changes) | `Accepted -> FIX-07` |
| `CAND-09` | `AUDIT-01` (`fd112044`) | — | `Security/Privacy` | `Percolator.Domain/Channels/ValueObjects/GroupMemberProfileCredential.cs:48-49` | Suspected `channelId.TryWriteBytes` vs `memberId.ToByteArray()` endianness mismatch in signing payload | `Dismissed` — `GuidIdGenerator.cs:227-229` emits `bigEndian: true` for both; payload layout is consistent and self-verifying |
| `CAND-10` | `AUDIT-01` (`fd112044`) | **Medium** | `Tests/QMS` | `Percolator.Domain.Tests/Channels/GroupChannelTests.cs:586-627`; `Percolator.Domain.Tests/Delivery/RelayGroupLedgerTests.cs:558-638` | Plan-required tests missing: `GroupMemberProfileCredential.CreateSigned`→`VerifySignature` tamper rejection (wrong `channelId`/`memberId`/`profileKey`/signature → `false`) and `CreateGenesis` `ADMIN_NOT_ACTIVE` disjoint-set update | `Accepted -> FIX-08` |
| `CAND-11` | `AUDIT-02` (`d73f7dd9`) | **High** | `Security/Privacy` | `Percolator.Application/Ingress/InboundIngressPipeline.cs:609-616` | Pending-author catch-up fires `_groupStateSynchronizer.ReconcileFromRelayAsync` (auth-credential issuance + `FetchGroupStateAsync` round-trip + roster decrypt + rebase + saves + events) **on every inbound frame** whose author is `Pending` — no rate-limit, no dedup/in-flight coalescing, no per-channel cooldown. A pending member (or spoofed author reaching this branch pre-decryption) can force repeated outbound network trips + DB writes per inbound frame; if reconcile fails, *every* subsequent frame retries. Violates `SYS-PRE-CRYPTO-INGRESS-PROTECTION`, `HAZ-INGRESS-RESOURCE-EXHAUSTION` | `Accepted -> FIX-09` |
| `CAND-12` | `AUDIT-02` (`d73f7dd9`) | **High** | `DDD/Hex` | `Percolator.Application/Groups/GroupStateSynchronizer.cs:57-156`; `Percolator.Application/Ingress/InboundIngressPipeline.cs:614,630` | `ReconcileFromRelayAsync` reads `GroupChannel`, rebases it, and saves `GroupCredentials`+`GroupChannel` **without acquiring `IChannelLockService`** — concurrent reconciles (two pending-author frames) or a local `GroupChannel` mutation can interleave read/rebase/save → lost updates / stale rebase. (`ProcessGroupAsync` at :614 correctly calls it *before* taking the lock at :630, so no deadlock — but the reconcile itself is unguarded.) Violates `INV-CHANNEL-SERIALIZATION-GATE` | `Accepted -> FIX-10` |
| `CAND-13` | `AUDIT-02` (`d73f7dd9`) | **Medium** | `Lazy-AI` | `Percolator.Application/Groups/GroupStateSynchronizer.cs:251-262` | `catch (Exception) when (ex is not OperationCanceledException) {}` — **empty body, no logging**. Best-effort endorsement ingestion failures are invisible (no counter, no log, no `DomainResult` propagation). Violates `anti-shortcut-discipline` explicit-error-signaling rule | `Accepted -> FIX-11` |
| `CAND-14` | `AUDIT-02` (`d73f7dd9`) | **Medium** | `Security/Privacy` | `Percolator.Application/Groups/GroupStateSynchronizer.cs:129-153` | `GroupMemberRemovedApplicationEvent` is published **before** `credentials.SaveAsync`/`SaveGroupAsync` — a crash/failure between publish and persist emits a member-removal event for state that was never saved (`DEC-OUTBOX-FIRST` ordering violated; note `GroupRosterSynchronizedApplicationEvent` *is* published after saves — inconsistent ordering within one method). Also two independent repo saves (`_credentialsRepo.SaveAsync` then `_channelRepo.SaveGroupAsync`) are non-atomic → `credentials.Epoch` can advance past the persisted group epoch. Violates `SYS-ATOMIC-STATE-PERSISTENCE`, `HAZ-CRASH-STATE-DESYNC` | `Accepted -> FIX-12` |
| `CAND-15` | `AUDIT-02` (`d73f7dd9`) | **Medium** | `Lazy-AI` | `Percolator.Application/Groups/GroupStateSynchronizer.cs:116,166-173` | `BuildMembersFromRoster` uses `group.Members.FirstOrDefault()?.Id ?? default` as `fallbackInviterId` — attributes `Invited` entries lacking `InvitedBy` to an **arbitrary first member** (or an invalid `default` `PublicIdentityId`); and rebuilds `MembershipState.Active`/`Invited` with `EpochNumber.Genesis` + `UtcNow` on **every** rebase, destroying real `JoinedAtEpoch`/`InvitedAtUtc` provenance (members appear to "re-join" at each sync). Also `_ => null` silently drops `Declined`/`Expired`/`Unknown` entries from the member list | `Accepted -> FIX-02B` (absorbed — `RelayGroupLedger` entries now carry `JoinedAtEpoch`/`InvitedAtUtc`/`AddedByCiphertext`; heuristics obsolete) |
| `CAND-16` | `AUDIT-02` (`d73f7dd9`) | **Medium** | `Lazy-AI` | `Percolator.Application/Ingress/InboundIngressPipeline.cs:614` | `ReconcileFromRelayAsync`'s `DomainResult` is **discarded** — reconcile failures (relay down, `CREDENTIALS_NOT_FOUND`, decrypt failure) produce no log/metric; the legit pending member's frame then fails `UNAUTHORIZED_GROUP` with no diagnostic trail, and retries forever per frame (compounds `CAND-11`) | `Accepted -> FIX-09` (folded into catch-up redesign) |
| `CAND-17` | `AUDIT-02` (`d73f7dd9`) | — | `Lazy-AI` | `Percolator.Application/Ingress/InboundIngressPipeline.cs:54-103` | 21-parameter constructor (now 22 with `IGroupStateSynchronizer`) | `Dismissed` — pre-existing growing-ctor pattern across the pipeline; single added param follows convention. Track as separate cohesion refactor if desired |
| `CAND-18` | `AUDIT-02` (`d73f7dd9`) | **Low** | `Tests/QMS` | `Percolator.Application.Tests/Ingress/AppHostPipelineTests.cs:464-531` | New test covers only the happy-path reconcile trigger + skip-for-outsider; no coverage of reconcile-failure path (result discarded — `CAND-16`), no assertion that reconcile failure still drops the frame, no in-flight dedup/rate-limit test (`CAND-11`). `result.Error.Code.Should().NotBe("UNAUTHORIZED_GROUP")` asserts on a *failure* code loosely rather than the intended outcome | `Accepted -> FIX-09` (tests land with the redesign) |
| `CAND-19` | `AUDIT-03` (`5523f198`) | **Medium** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:908-910`; `Percolator.Application/Groups/GroupStateSynchronizer.cs:139-141` | `CommitGroupMutationAsync` persists `SaveGroupAsync` **then** `credentials.SaveAsync` — the **opposite ordering** of `GroupStateSynchronizer.ReconcileFromRelayAsync` (credentials→group, `CAND-14`). Two independent repo saves with no shared transaction means one ordering is provably wrong under crash: group epoch advanced w/o credentials (commit path) or credentials epoch advanced w/o group (reconcile path). Violates `SYS-ATOMIC-STATE-PERSISTENCE`, `HAZ-CRASH-STATE-DESYNC` | `Accepted -> FIX-12` (extended to unify ordering + atomicity across both writers) |
| `CAND-20` | `AUDIT-03` (`5523f198`) | **Medium** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:948-978` | `FanOutGroupChangeAsync` ignores `SendPayloadAsync`'s `DomainResult` entirely — no log, no metric (inconsistent: `SendGroupInvitationPairwiseAsync` logs failures at :939-945). `SignedGroupChange` fan-out has **no durable outbox** — a dropped send is permanently lost. Additionally the loop iterates post-mutation `ActiveMembers`, so an **evicted member is never sent their own removal notice** (pre-existing), and delivery to non-contact members now depends on the egress `RelayedOneToOne`/`default(DeviceId)` account-resolution path — unverifiable within this diff. Violates `DEC-OUTBOX-FIRST`, `HAZ-REMOVED-MEMBER-EAVESDROPPING` | `Accepted -> FIX-14` |
| `CAND-21` | `AUDIT-03` (`5523f198`) | **Medium** | `Security/Privacy` | `Percolator.Apps.Chat/Ingress/ChatPayloadHandler.cs:310-339` | `FetchedProfileSlot.HostedRevision` is **never read** — the fetch-decision, decrypt binding, and `PeerProfileRecord.Revision` all use sender-claimed `dto.Revision` only. The relay-authoritative slot revision added in `FEAT-DOM-01` is dead at its primary consumer: a relay serving a stale slot, or a `HostedRevision`≠`dto.Revision` mismatch (tamper/rollback signal), goes undetected and unrecorded | `Accepted -> FIX-15` |
| `CAND-22` | `AUDIT-03` (`5523f198`) | **Low** | `Lazy-AI` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:52,78,103` | `_localDeviceContext` is a dead injected dependency after `EnsurePairwiseSessionAsync` removal — field assigned, ctor param retained, zero usages | `Accepted -> FIX-16` |
| `CAND-23` | `AUDIT-03` (`5523f198`) | **Low** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:367-373` | `AcceptGroupInvitationAsync` constructs `GroupCredentials` with a second `GroupMasterKey.FromSpan(invitation.GroupMasterKey)` temporary passed inline to `DeriveBlobKey` — abandoned unzeroized heap copy of the group master key (the outer `using var masterKey` at :259 is disposed; this inner one is not). Violates `SYS-DETERMINISTIC-ZEROIZATION` | `Accepted -> FIX-17` |
| `CAND-24` | `AUDIT-03` (`5523f198`) | **Low** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:1134-1139` | `IsRemovalMutation` **fails open**: undecodable `SignedGroupChange` actions → treated as non-removal → sender keys left un-invalidated after a reconcile that may have removed members. Worst-case comment acknowledges staleness but no log/metric marks the event. Weakens `SYS-GROUP-REMOVAL-KEY-ROTATION`, `HAZ-REMOVED-MEMBER-EAVESDROPPING` | `Accepted -> FIX-18` |
| `CAND-25` | `AUDIT-03` (`5523f198`) | **Low** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:215-226,695-706` | `GroupInvitationDto` carries `GroupMasterKey`/`ZkGroupPublicParams` as heap `byte[]` (`material.MasterKey.Span.ToArray()`) serialized into padded envelope bytes — neither the DTO arrays nor the padded buffer are zeroized after send. Secret material survives in GC memory. Violates `SYS-DETERMINISTIC-ZEROIZATION` | `Accepted -> FIX-19` |
| `CAND-26` | `AUDIT-03` (`5523f198`) | — | `Lazy-AI` | `Percolator.Application/Sessions/PairwiseSessionEstablishment.cs` | Suspected orphaned helper after `GroupLifecycleService` dropped all call sites | `Dismissed` — still used by `GroupKeyDistributionService`; not dead code |
| `CAND-27` | `AUDIT-03` (`5523f198`) | — | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:966-976` | Non-contact fan-out via `RelayedOneToOne` + `default(DeviceId)` may still fail to reach members with no pairwise channel/session (delivery depends on egress account-level/GSE-token resolution outside this diff) | `Dismissed as unverifiable-in-diff` — intent is egress-side account resolution; delivery correctness folded into `FIX-14` verification (integration coverage required) |
| `CAND-28` | `AUDIT-04` (`01532e70`) | **High** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:206-213,665-675` | Consent gate checks only channel **existence**, not `DirectChannelStatus == Active` (`PendingAcceptance` channels pass), and only `contact.TrustLevel == Blocked` — a `PendingApproval`/`PendingOutbound`/`Rejected`/non-existent contact is still invitable. `GroupInvitationDto` carries the `GroupMasterKey`, so group key material can be delivered to a peer who has not accepted a pairwise contact. Applies to both `InviteGroupMemberAsync` and the `CreateGroupAsync` invite loop. Violates `SYS-CONTACT-CONSENT-GATE`, `DEC-PAIRWISE-GROUP-INVITES` | `Accepted -> FIX-20` |
| `CAND-29` | `AUDIT-04` (`01532e70`) | **Medium** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:741-749,710-735` | `TryBuildLocalProfileCredentialAsync` signs `revision = profile?.ProfileRevision ?? 1u` with no hosted-revision consultation: when no `IdentityProfile` exists or the profile was never uploaded to the group's relay, `UpdateOwnMemberProfileAsync` publishes a credential advertising `ProfileRevision=1` for a nonexistent/stale hosted slot — peers fetch nothing or hit a `HostedRevision`/metadata mismatch. Credential revision and hosted slot revision are two unsynchronized counters | `Accepted -> FIX-21` |
| `CAND-30` | `AUDIT-04` (`01532e70`) | **Low** | `Lazy-AI` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:125,310-312,714-718` | Inconsistent handling when `TryBuildLocalProfileCredentialAsync` returns `null`: `CreateGroupAsync` and `AcceptGroupInvitationAsync` silently proceed cred-less (member joins without profile credential — invisible degradation), while `UpdateOwnMemberProfileAsync` fails `PROFILE_KEYS_MISSING`. No log distinguishes "keys absent" from "credential omitted intentionally" | `Accepted -> FIX-22` |
| `CAND-31` | `AUDIT-04` (`01532e70`) | **Medium** | `Lazy-AI` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:690-707,922-946` | `InviteGroupMemberAsync` never persists an outbound invitation record — if `SendGroupInvitationPairwiseAsync` fails (logged + swallowed), the invitee is `Pending` on the relay with no resend path: `InviteMember` rejects already-`Invited` targets, so the member is stuck for the 7-day TTL until `ExpireStaleInvitationsAsync` sweeps. New `InvitationId` per call also means the DTO's id can't be reconciled with anything local | `Accepted -> FIX-23` |
| `CAND-32` | `AUDIT-04` (`01532e70`) | **Low** | `Lazy-AI` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:720-726` | `UpdateOwnMemberProfileAsync` uses `allowNoOpWhenEpochUnchanged: false` — every call commits `ModifyMemberProfile` (epoch bump + full roster re-encrypt + fan-out) even when the rebuilt credential is byte-identical; repeated calls burn epochs and trigger unnecessary peer re-sync | `Accepted -> FIX-24` |
| `CAND-33` | `AUDIT-04` (`01532e70`) | — | `Security/Privacy` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs:861` | Whether existing members' `ProfileCredential`s survive `ModifyRole`/`AddPending`/`DeleteMember`/`ModifyMemberProfile` commits | `Dismissed` — `EncryptRoster` serializes the in-memory mutated aggregate which retains all member credentials; fake codec round-trip test confirms shape. Real wire-codec fidelity is `AUDIT-06` scope |
| `CAND-34` | `AUDIT-04` (`01532e70`) | — | `Security/Privacy` | `GroupChannel.cs:352-390`; `RelayGroupLedger.cs:262-290` | `ChangeMemberRoleAsync` authorization parity: promoted admin promoting/demoting, sole-admin self-demotion, pending-member targets | `Dismissed` — domain guards `LAST_ADMIN_CANNOT_BE_DEMOTED` and requires actor-admin; relay `ModifyRole`/`AddPending` require admin presenter — both layers agree, admin-parity is intended |
| `CAND-35` | `AUDIT-04` (`01532e70`) | **Low** | `Tests/QMS` | `Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs:781-864` | New tests cover ModifyRole commit, direct-channel-required guard, AddPending+fan-out, and credential signature — but no coverage for `PendingAcceptance`-channel or non-`Active` contact invites (`CAND-28`), cred-less owner degradation (`CAND-30`), or `HostedRevision` mismatch (`CAND-21`) | `Accepted -> FIX-20` (consent tests) / per-ticket coverage in `FIX-21`..`FIX-24` |
| `CAND-36` | `AUDIT-05` (`f5d7872f`) | **High** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Profiles/GroupRosterProfileSyncService.cs:360-366` | Non-contact co-member credentials are accepted with **no pinning anchor**: `pinnedKey = contact?.PrimaryPublicKey ?? _deviceRegistrationStore.GetIdentityKeyAsync(member.Id)` — when both are null (the normal case for group-only co-members), the `pinnedKey is not null` guard skips the check and `cred.IdentityPublicKey` is trusted purely from the roster. Signature verification is self-referential (verifies against the cred's own key), so a roster-writer (admin, or any active member via `CAND-02`'s blob acceptance) can inject a `GroupMemberProfileCredential` claiming `member.Id` signed under an attacker identity+profile key → `PeerProfileRecord[member.Id]` mints attacker-controlled profile data. `HAZ-KEY-SUBSTITUTION-MITM` | `Accepted -> FIX-02A` (slot binding — only the verified `AuthCredentialWithPni` presenter writes their own credential slot) + `FIX-25` (residual: owner-scoped TOFU pinning) |
| `CAND-37` | `AUDIT-05` (`f5d7872f`) | **Medium** | `DDD/Hex` | `Percolator.Apps.Chat/Features/Profiles/GroupRosterProfileSyncService.cs:399-413`; `Percolator.PluginSdk/Profiles/IProfilePorts.cs:43-50` | `IPeerProfileRepository` is keyed **only by `peerId`** — no `localOwnerId` scoping. The new service writes `PeerProfileRecord`/`PeerProfileSourceSnapshot` for non-contact co-members global to all personas: persona A's roster sync poisons/reads-through persona B's profile cache (and `GroupRosterProfileSyncService`'s `cached` check at :368-372 cross-reads records another persona wrote). Violates `SYS-ISOLATED-PERSONAS` | `Accepted -> FIX-26` |
| `CAND-38` | `AUDIT-05` (`f5d7872f`) | **Low** | `Lazy-AI` | `Percolator.Apps.Chat/Features/Profiles/GroupRosterProfileSyncService.cs:415-425`; `Percolator.Application/Services/BlobStorageService.cs:206-211` | Avatar-fetch guard is **dead defense**: `string.IsNullOrWhiteSpace(avatarRef.RelayEndpointUri)` unconditionally passes into `DownloadBlobAsync`, which itself fails `INVALID_RELAY_URI` on empty URIs (no endpoint contacted — no SSRF, but the branch is dead). `BlobDownloadResult` `DomainResult` is discarded, and `catch (Exception)` has an **empty body** (same anti-shortcut pattern as `CAND-13`) — download failures are invisible | `Accepted -> FIX-27` |
| `CAND-39` | `AUDIT-05` (`f5d7872f`) | **Medium** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Profiles/ProfileSyncWorkflow.cs:142-156` | Group fan-out commits `ModifyMemberProfile` credentials to **every group relay** with the same `ProfileKey`+`IdentityId` → identical `BlindedProfileLocator` across all relays → cross-relay correlation of the persona (`HAZ-CROSS-RELAY-IDENTITY-CORRELATION`; likely inherent to single-profile-per-persona design — needs protocol-level decision). Also the workflow **never uploads the profile package** to the group relays before publishing credentials (amplifies `CAND-29` — peers' sync fetches find no hosted slot), and group-commit failures are silently skipped (no log — inconsistent with contact-loop logging at :134-138) | `Accepted -> FIX-28` (cross-ref `FIX-21`) |
| `CAND-40` | `AUDIT-05` (`f5d7872f`) | **Low** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Profiles/GroupRosterProfileSyncService.cs:360-361` | `_deviceRegistrationStore.GetIdentityKeyAsync(member.Id)` is an unscoped single-arg lookup — no `localOwnerId`; device-registration keys are a weak TOFU anchor whose provenance is network-observed (prekey bundles/handshakes), and the store is shared across personas | `Accepted -> FIX-25` (pinning anchor redesign covers provenance/scoping) |
| `CAND-41` | `AUDIT-05` (`f5d7872f`) | **Low** | `Security/Privacy` | `Percolator.Apps.Chat/Features/Profiles/GroupRosterProfileSyncService.cs:347-427` | Per-sync unbounded fan-out: every roster-sync trigger iterates all cred-bearing members → per-member `FetchProfileAsync` + decrypt + possible avatar download, no throttle/cooldown/dedup. A large group (or a roster writer injecting credentials via `CAND-02`) forces N outbound relay trips per trigger | `Accepted -> FIX-25` (hardening in same service) |
| `CAND-42` | `AUDIT-05` (`f5d7872f`) | — | `Security/Privacy` | `Percolator.Apps.Chat/Features/Profiles/GroupRosterProfileSyncService.cs:376`; `Percolator.Application/Services/BlobStorageService.cs:213` | Whether `FetchProfileAsync`/`RelayBlobClient.DownloadBlobAsync` reveal the fetching member's identity to the relay (authenticated channel vs blinded fetch — `HAZ-RELAY-HEADER-CORRELATION`) | `Dismissed` — resolved in `AUDIT-06`: `GrpcProfileDeliveryClient.FetchProfileAsync` uses `UnauthenticatedDeliveryService` (`GrpcProfileDeliveryClient.cs:44,224-237`) — blinded fetch confirmed. Residual: `RelayBlobClient.DownloadBlobAsync` auth posture never read end-to-end; low residual risk |
| `CAND-43` | `AUDIT-06` (`6a589fdb`) | **Medium** | `Security/Privacy` | `Percolator.Infrastructure/Serialization/ProtobufGroupWireCodec.cs:80,122-127` | Roster plaintext `byte[]` never zeroized: `EncryptRoster` builds `document.ToByteArray()` (all members' `ProfileKey`s + identities) and `DecryptRoster`'s `DecryptAesGcm` result — both abandoned in GC memory after use. Violates `SYS-DETERMINISTIC-ZEROIZATION` | `Accepted -> FIX-29` |
| `CAND-44` | `AUDIT-06` (`6a589fdb`) | **Medium** | `Lazy-AI` | `Percolator.Infrastructure/Serialization/ProtobufGroupWireCodec.cs:134-144` | Malformed wire silently tolerated: `Math.Max(1u, e.ProfileRevision)` clamps `profile_revision=0` (violates the `>= 1` contract declared in `group_wire.proto:87`) instead of failing; length mismatches on `ProfileKey`/`IdentityPublicKey`/`CredentialSignature` silently drop the member's credential rather than rejecting the entry/blob — a malformed roster parses "successfully" with hidden data loss | `Accepted -> FIX-30` |
| `CAND-45` | `AUDIT-06` (`6a589fdb`) | **High** | `Security/Privacy` | `Percolator.Infrastructure/Transport/Endpoints/AnonymousGroupRelayEndpoint.cs:221-256` | Relay signs **caller-supplied** `request.ChangeActions` verbatim (`:247-256`) while ledger authorization keys off `request.MutationAction` (`:176,221`) — the two can diverge: an admin commits `DeleteMember` but the signed actions claim `ModifyTitle`. Fan-out consumers (`IsRemovalMutation`, `GroupLifecycleService.cs:1134-1139`) read the *signed* mutation kind to decide sender-key invalidation → a mislabeled signed change suppresses key rotation for a real removal. The relay's signature must attest what it actually committed (derive `ChangeActions` from `mutationKind` + `baseEpoch`), not echo request bytes. `SYS-GROUP-REMOVAL-KEY-ROTATION`, `HAZ-REMOVED-MEMBER-EAVESDROPPING`, `INV-CHAT-SENDER-AUTH` | `Accepted -> FIX-02D` (relay signs `ChannelId || NewRevision || applied-actions`, per Signal notary binding) |
| `CAND-46` | `AUDIT-06` (`6a589fdb`) | **Medium** | `Security/Privacy` | `Percolator.Infrastructure/Transport/Endpoints/AnonymousGroupRelayEndpoint.cs:171-198,39` | `CommitRosterMutation` hardening gaps: `NewRosterBlob` has **no size ceiling** (only `IsEmpty` — stored + served to all members → storage/bandwidth amplification on a blind relay); `ZkPresentationProof` lacks the `<64` length check `FetchGroupState` has (`FromSpan` may throw unmapped); `request.BaseEpoch`/`ChangeActions` unbounded/unvalidated; `MutationLocks` static `ConcurrentDictionary` never evicts → unbounded growth per channel. `SYS-PRE-CRYPTO-INGRESS-PROTECTION`, `HAZ-INGRESS-RESOURCE-EXHAUSTION` | `Accepted -> FIX-32` |
| `CAND-47` | `AUDIT-06` (`6a589fdb`) | **Low** | `Lazy-AI` | `Percolator.Infrastructure/Transport/GrpcProfileDeliveryClient.cs:69` | `response.Revision` passed to `FetchedProfileSlot` with no floor/sanity — a `0` (or negative if `int32` wraps to huge `uint`) propagates; downstream rollback checks defend only where `minRevision >= 1` is enforced (`CAND-21` consumer gap remains) | `Accepted -> FIX-15` (producer-side floor added to ticket) |
| `CAND-48` | `AUDIT-06` (`6a589fdb`) | **Medium** | `Tests/QMS` | `Percolator.Infrastructure.Tests/Serialization/ProtobufGroupWireCodecTests.cs` | New `group_wire.proto` credential fields (5-8) got **zero round-trip tests** — no coverage for `ProfileCredential` serialization, malformed-length skip behavior, or `ProfileRevision=0` clamp; the commit stat confirms no test file touched (plan-promised codec tests missing). Endpoint tests add happy-path `CommitRosterMutation` for ModifyRole/ModifyMemberProfile but no authorization-failure cases (non-admin ModifyRole → denied, non-member ModifyMemberProfile → denied, oversized blob) | `Accepted -> FIX-33` |
| `CAND-49` | `AUDIT-06` (`6a589fdb`) | — | `Security/Privacy` | `Percolator.Infrastructure/Transport/Endpoints/AnonymousGroupRelayEndpoint.cs:207-231`; `RelayGroupLedger.cs:292-300` | Whether an active non-admin's `ModifyMemberProfile` can hijack role sets / admin-only fields on the relay | `Dismissed` — `RelayGroupLedger` ignores supplied role sets for `ModifyMemberProfile` (keeps current Admin/Active/Pending) and requires active-presenter; blob-swap risk is `CAND-02`/`FIX-02` scope |
| `CAND-50` | `AUDIT-06` (`6a589fdb`) | — | `DDD/Hex` | `Percolator.Infrastructure/DependencyInjection/InfrastructureServiceCollectionExtensions.cs:333` | `IGroupStateSynchronizer` registered `AddScoped` — whether lifetime is correct | `Dismissed` — scoped matches sibling registrations (`IInboundIngressPipeline`, `HandshakeInitiator`) and per-scope DbContext usage |
| `CAND-51` | `AUDIT-07` (`bdeae42c`+`bdb459b5`) | **Medium** | `Lazy-AI` | `Percolator.Infrastructure/Transport/Workers/GroupRosterProfileSyncHost.cs:36-54` | `GroupRosterProfileSyncHost` resolves `IGroupRosterProfileSyncService` via service-locator `scope.ServiceProvider.GetService<>()` — when unregistered (missing `AddChatApp` / DI ordering), events are **silently dropped forever** (`if (sync is not null)` — no log, no error). `OnEventAsync` has no try/catch: any sync exception propagates into `IEventSubscriber` dispatch, potentially poisoning the bus or the subscription. `anti-shortcut-discipline` Rule 9 (service locator is a latent-failure pattern here) | `Accepted -> FIX-34` |
| `CAND-52` | `AUDIT-07` (`bdeae42c`+`bdb459b5`) | **Medium** | `Lazy-AI` | `Percolator.Infrastructure/Persistence/Repositories/SqliteChannelRepository.cs:303-311`; `SqliteIdentityProfileRepository.cs:43,60` | Persisted-credential silent-drop + sentinel clamps: `MapMemberToDomain` requires all-4 nullable columns well-formed else `cred = null` — a partial/corrupt row (e.g. signature truncated, revision missing) hydrates a cred-less member **silently** (same shape as `CAND-44` wire-side). `Math.Max(1u, ...)` clamps appear twice: `MemberProfileRevision ?? 1u`→≥1 and `entity.ProfileRevision`→≥1 — corrupt persisted revisions are masked instead of surfaced | `Accepted -> FIX-30` (extended to persistence mappers — same fail-loud policy at every hydration boundary) |
| `CAND-53` | `AUDIT-07` (`bdeae42c`+`bdb459b5`) | **High** | `DDD/Hex` | `Percolator.Infrastructure/Persistence/SqliteDatabaseMigrator.cs:31-48`; `ChannelEntities.cs:26-33`; `IdentityProfileEntities.cs:13` | Schema-evolution gap: commit adds 4 columns to `chat_channel_members` + `ProfileRevision` to `identity_profiles`, but `SqliteDatabaseMigrator` only runs `GetMigrations()`/`MigrateAsync` (no EF migrations exist — verified) or `GenerateCreateScript` + `CREATE ... IF NOT EXISTS` — a **no-op on existing tables**. An existing vault upgraded to this build gets `no such column: MemberProfileKey` on every `GetGroupByIdAsync`/`GetByIdAsync`/`GetAllAsync` — **total vault breakage** post-upgrade | `Accepted -> FIX-35` |
| `CAND-54` | `AUDIT-07` (`bdeae42c`+`bdb459b5`) | — | `Security/Privacy` | `Percolator.Infrastructure/Persistence/Repositories/SqliteChannelRepository.cs:272-279,352-367` | Retention/tombstone scrubbing of `MemberProfileKey`+signature on member removal/demotion (`SYS-RETENTION-PURGE`) | `Dismissed` — verified clean: `SaveGroupAsync` deletes dropped member rows outright (:272-279) and `MapMemberToEntity` nulls the whole credential quartet for non-active/cred-less members (:352-367). Vault is SQLCipher-keyed so plaintext BLOBs are at-rest-protected |
| `CAND-55` | `AUDIT-07` (`bdeae42c`+`bdb459b5`) | **Low** | `Tests/QMS` | `Percolator.Infrastructure.Tests/Persistence/Vault/` | Promised `SqliteChannelRepositoryTests` `ChannelMember.ProfileCredential` round-trip test **absent** — only `SqliteIdentityProfileRepositoryTests` (ProfileRevision) was added; no partial-column hydration test, no demotion→null-quartet test | `Accepted -> FIX-33` (extended to persistence round-trip coverage) |
| `CAND-56` | `AUDIT-08` (`8fd281e3`) | **High** | `Lazy-AI` | `Percolator.Simulator/Features/Topology/SimulatedPersonaHost.cs:502-507` (and `:378-385`) | `PublishProfileAsync` **clobbers `ProfileRevision`**: the new `:378-385` catch-up loop syncs `domainIdentityProfile` to the host counter, then `:502-507` calls `IdentityProfile.Create(...)` (fresh `ProfileRevision = 1`) + `SaveAsync` — resetting the persisted revision to 1 on every publish. Net effect: `TryBuildLocalProfileCredentialAsync` always reads rev 1 → every group credential advertises `ProfileRevision=1` → peers' `GroupRosterProfileSyncService` skip check (`cached.Revision >= cred.ProfileRevision`) **never refetches** updated group profiles — profile updates silently dead-end in group sync | `Accepted -> FIX-36` |
| `CAND-57` | `AUDIT-08` (`8fd281e3`) | **High** | `Lazy-AI` | `Percolator.Apps.Chat/Features/Profiles/ProfileSyncWorkflow.cs`; `Percolator.Domain/Identities/Model/IdentityProfile.cs`; `Percolator.Simulator/Features/Topology/SimulatedPersonaHost.cs:354-385` | **No production profile-update path exists**: `IncrementProfileRevision` and `BroadcastProfileToActiveContactsAsync` have zero production callers (grep confirms — only tests + simulator). Nothing in `Desktop`/Application increments `IdentityProfile.ProfileRevision`, re-uploads the profile package, or triggers `UpdateOwnMemberProfileAsync` when a user edits their profile — the whole chain (rev bump → upload → capability broadcast → group credential commit) is library code exercised only because `SimulatedPersonaHost` hand-increments its own counter and backdoor-catches-up the repo. The simulator **masks** the missing production workflow | `Accepted -> FIX-37` |
| `CAND-58` | `AUDIT-08` (`8fd281e3`) | — | `DDD/Hex` | `Percolator.Simulator/Features/Topology/SimulatedPersonaHost.cs:378-385` | The while-loop `IncrementProfileRevision` + `SaveAsync` itself is a coordinator backdoor — simulator host mutates domain profile state directly instead of driving the production profile-update workflow | `Accepted -> FIX-37` (subsumed: with a real workflow, the sim calls *it* and the catch-up disappears) |
| `CAND-59` | `AUDIT-08` (`8fd281e3`) | — | `Lazy-AI` | `Percolator.Simulator/Features/Nodes/PersonaNodeFacade.cs:843-880` | New facade methods (`ChangeGroupMemberRoleAsync`, `InviteGroupMemberAsync`, `UpdateOwnGroupProfileAsync`) emit no failure log/event — silent-failure concern per Rules 6/9 | `Dismissed` — identical shape to existing `EvictGroupMemberAsync` (:827-841): `DomainResult` propagates to the caller (UI/scenario), event emitted only on success — established convention, no observability regression |
| `CAND-60` | `Ledger-Review` (`fix-implementation.md`) | — | `Security/Privacy` | `Percolator.Domain/Delivery/Hosting/RelayGroupLedger.cs` (`VerifyReadAccess`); `Percolator.Infrastructure/Transport/Endpoints/AnonymousGroupRelayEndpoint.cs:138-156` | **Never examined by any audit:** ZK-presentation freshness/replay. `FetchGroupState` only checks `ZkPresentationProof.Length >= 64`; `CommitRosterMutation` has no length check at all (fixed in `FIX-32` scope). If `ZkPresentationBytes` proofs are not time/epoch-bound (unlike Signal's credential presentations which embed server-issued expiry), a captured proof grants **permanent** group-state read access + mutation rights under the captured ciphertext's role | `Dismissed` — verified: `VerifyPresentation` binds `redemption_time` (UTC-midnight; `GroupStateSynchronizer.cs:205`, `GroupLifecycleService.cs:1067`) and accepts today/yesterday only (24–48h — tighter than Signal's [-1d,+2d]); replays expire naturally, matching Signal (no per-presentation nonce tracking either). Residual: pre-crypto `>=64` length check on `CommitRosterMutation` stays in `FIX-32` |
| `CAND-61` | `Ledger-Review` (`fix-implementation.md`) | — | `Security/Privacy` | `Percolator.Domain/Delivery/Hosting/RelayGroupLedger.cs` (`IssueEndorsements` consumer); `AnonymousGroupRelayEndpoint.cs:266-282` | **Never examined:** GSE endorsement TTL. `IssueEndorsements` issues endorsements to all active ciphertexts on every commit/fetch with `GetDefaultGroupSendEndorsementExpiration` — if the default lifetime is long, an evicted member retains valid endorsements until expiry. Signal tolerates this because sender-key rotation on removal is the real defense — which `CAND-45`'s signed-hint corruption can suppress. The two findings multiply | `Dismissed` — verified: `GetDefaultGroupSendEndorsementExpiration` is UTC-day-aligned (next-midnight +1d → 25–49h; `FakeZkGroupVerifier.cs:43-48` matches libsignal `endorsement_expiration.rs`); GSEs are `MAC(ServiceId, expiration)` with no group/epoch binding **by design** (`group_send_endorsement.rs`). Signal's real removal defense is sender-key rotation → covered by `CAND-45`/`FIX-02` |
| `CAND-62` | `Ledger-Review` (`fix-implementation.md`) | **Low** | `Lazy-AI` | `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`CommitGroupMutationAsync`); `AnonymousGroupRelayEndpoint.cs:234-237` | `EPOCH_CONFLICT` → `StatusCode.Aborted` at relay, but `CommitGroupMutationAsync` reloads state then commits **once** — no observed retry-with-fresh-base loop → concurrent mutations (two admins racing, or invite+profile-update) silently lose one | `Needs verification -> FIX-14` (retry/backoff policy inside its delivery-hardening scope) |

---

## Phase 2 Tickets — Remediation of Located Issues (Execute Only After Phase 1 Sign-Off)

> **Human Review Gate (`qms-implementation-review-cycle` Principle 8):** Pause after `AUDIT-09` completes so the user can review the Candidate Findings Ledger and approve the synthesized `FIX-*` tickets below before touching production code. Each `FIX-*` ticket MUST follow `spec/implementation-plan.spec.md` §8 (`Files:`, exact C# contracts, numbered steps, `**Verify:**`, and `**QMS:**`), ordered strictly inward-out (`Domain`/`PluginSdk` $\rightarrow$ `Application` $\rightarrow$ `Apps.Chat` $\rightarrow$ `Infrastructure` $\rightarrow$ `Desktop`/`Simulator` $\rightarrow$ `FIX-GATE-01`).

### FIX-01 ⬜ — Domain: `GroupMemberProfileCredential` Secret Zeroization & Disposable Ownership

- **Addresses Findings:** `CAND-01`
- **Files:**
  - `Modify` `source/Percolator.Domain/Channels/ValueObjects/GroupMemberProfileCredential.cs` (entire type)
  - `Modify` `source/Percolator.Domain/Channels/Model/ChannelMember.cs` (`MarkDeclined`/`MarkExpired`/credential replacement: dispose prior credential if owned)
  - `Modify` every constructor/call site of `GroupMemberProfileCredential` and `ProfileKeySpan`/`CredentialSignatureSpan` consumers (`GroupChannel.cs`, `GroupStateSynchronizer.cs`, `GroupLifecycleService.cs`, `GroupRosterProfileSyncService.cs`, `ProtobufGroupWireCodec.cs`, `SqliteChannelRepository.cs`, test doubles)
- **Contract / Mechanism:**
  1. Re-model the credential as a `sealed` type holding a `ProfileKey` VO (already `ISensitiveSecret`) or implementing `IDisposable` + `Zeroize()` over `_profileKeyBytes`; decide ownership semantics (`ChannelMember` disposes on `MarkDeclined`/`MarkExpired`/removal/`Rebase` overwrite) and document it in the type's XML doc.
  2. `BuildSigningPayload` must not return a heap buffer containing `profileKey32`: accept `Span<byte>` destination or return `void` writing into a caller `stackalloc`/`ArrayPool` buffer that the caller zeroizes (`CryptographicOperations.ZeroMemory`) inside `CreateSigned`/`VerifySignature` `finally` blocks.
  3. Zero trailing call sites that copy `ProfileKeySpan` to unmanaged/heap targets without subsequent zeroization.
- **Verify:** `dotnet test source/Percolator.Domain.Tests --no-restore --filter "FullyQualifiedName~GroupMemberProfileCredential|FullyQualifiedName~GroupChannel"`; `dotnet test source/Percolator.sln --no-restore` green.
- **QMS:** `SYS-DETERMINISTIC-ZEROIZATION`, `INV-SECRET-ZEROIZATION`, `HAZ-POST-LOCK-MEMORY-RESIDUE`

---

> **`FIX-02` split inward-out** — replaces the monolithic `EncryptedRosterBlob` with Signal-Groups-V2-style structured relay state. Design ground truth (verified vs libsignal/Signal-Server): Signal's group server is blind to *plaintext*, not to *structure* — it stores a structured `Group` (`encryptedTitle`, `encryptedDisappearingMessagesTimer`, `members[UuidCiphertext] = { role, profileKeyCiphertext, joinedAtRevision }`, `pendingMembers[UuidCiphertext] = { role, addedByUserId, timestamp }`), validates each `GroupChange.Actions` against the verified `presenterUuidCiphertext` role, applies only that delta, and signs the exact actions it applied. Consumer-side diffing is insufficient: a later admin commit overwrites earlier tamper evidence and newly-joined members hold no prior snapshot.

### FIX-02A ⬜ — Domain: Structured `RelayGroupLedger` State, Provenance & Per-Delta Authorization

- **Addresses Findings:** `CAND-02` (Domain half), `CAND-15` (provenance — absorbs `FIX-13`), `CAND-36` (credential slots keyed to member ciphertext)
- **Files:**
  - `Modify` `source/Percolator.Domain/Delivery/Hosting/RelayGroupLedger.cs` (replace `EncryptedEntriesBlob EncryptedRosterBlob` with structured state)
  - `Create` `source/Percolator.Domain/Delivery/Hosting/` value objects: `RelayMemberEntry`, `RelayPendingMemberEntry`, `RelayAppliedMutation` (the delta record the ledger returns for the endpoint to sign)
  - `Modify` `source/Percolator.Domain/Delivery/Ports/IRelayLedgerRepository.cs` (structured state load/save signatures)
  - `Modify` `source/Percolator.Domain.Tests/Delivery/RelayGroupLedgerTests.cs`
  - `Modify` `source/DecisionRegister.md` + affected `<Project>/Design.md` (QMS change control — human approval before code)
- **Contract / Mechanism:**
  1. Structured state (Signal V2 shape): `EncryptedTitle`, `EncryptedDisappearingTimer`, `ActiveMembers : IReadOnlyDictionary<UuidCiphertextBytes, RelayMemberEntry>` where `RelayMemberEntry = { ChannelRole, EncryptedProfileCredential, JoinedAtEpoch }`, `PendingMembers : IReadOnlyDictionary<UuidCiphertextBytes, RelayPendingMemberEntry>` where `RelayPendingMemberEntry = { ChannelRole, AddedByCiphertext, InvitedAtUtc }`. `JoinedAtEpoch`/`InvitedAtUtc`/`AddedByCiphertext` give `FIX-02B`'s member rebuild real provenance instead of `UtcNow`/first-member heuristics (`CAND-15`).
  2. `CommitMutation` takes a **typed delta** (sealed `RelayMutationDelta` union: `SetTitle(encrypted)`, `SetTimer(encrypted)`, `AddPending(ciphertext, role, invitedAtUtc)`, `PromotePending`, `DeletePending`, `DeleteMember`, `ModifyRole`, `SetOwnProfileCredential(encrypted)`) and returns `DomainResult<RelayAppliedMutation>` describing exactly what it applied — no caller-supplied blob is ever stored wholesale.
  3. Per-action authorization (admin kinds unchanged — `AddPending`/`DeleteMember`/`ModifyTitle`/`ModifyTimer`/`ModifyRole`): `SetOwnProfileCredential` may mutate **only** `ActiveMembers[presenter].EncryptedProfileCredential`; `PromotePending` moves the presenter's pending entry to active **preserving `PendingMembers[presenter].Role`** (a pending member cannot self-escalate to admin) and stamps `JoinedAtEpoch`; `DeletePending` removes only the presenter's own pending entry.
  4. **Genesis constraint:** `CreateGenesis` requires `activeUuidCiphertexts == { creatorCiphertext }` exactly — `UuidCiphertext` derivation is deterministic per `(GroupMasterKey, ServiceId)`, so anyone with the master key can mint ciphertexts for fake accounts; Signal forces every non-creator through `Pending → self-PromotePending` (presenter proves ownership via `AuthCredentialWithPni`). Arbitrary pending ciphertexts are harmless (Signal-tolerated).
- **Verify:** `dotnet test source/Percolator.Domain.Tests --no-restore --filter "FullyQualifiedName~RelayGroupLedger"` — pure Domain tests: pending self-escalate-to-admin denied, non-admin title delta denied, cross-slot credential write impossible, genesis `{creator}`-only active set, provenance stamped.
- **QMS:** `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `SYS-GROUP-REMOVAL-KEY-ROTATION`, `HAZ-REMOVED-MEMBER-EAVESDROPPING`, `INV-AGGREGATE-ENCAPSULATION`, pending `DEC-*` record

---

### FIX-02B ⬜ — Application: Per-Field Wire Codec, Structured Snapshot & Synchronizer Rebuild (absorbs `FIX-13`)

- **Addresses Findings:** `CAND-15` (absorbed — provenance is now real), `CAND-02` (port half)
- **Dependencies:** `FIX-02A` (state shape + `RelayMutationDelta` types it consumes)
- **Files:**
  - `Modify` `source/Percolator.Application/Ports/IGroupWireCodec.cs` — replace `EncryptRoster`/`DecryptRoster` with per-field operations
  - `Modify` `source/Percolator.Application/Groups/GroupStateSynchronizer.cs` (`GroupStateSnapshot` shape, `ReconcileFromRelayAsync`, `BuildMembersFromRoster`)
  - `Modify` `source/Percolator.Application/Ports/IAnonymousGroupRelayClient.cs` — commit requests carry a typed delta + affected field ciphertexts instead of `NewRosterBlob`/`ChangeActions`
- **Contract / Mechanism:**
  1. `IGroupWireCodec` per-field methods: `EncryptTitle`/`DecryptTitle`, `EncryptDisappearingTimer`/`DecryptDisappearingTimer`, `EncryptMemberProfile`/`DecryptMemberProfile` — each **binds context-specific AAD**: `ChannelId || "title"`, `ChannelId || "timer"`, `ChannelId || "member-profile" || MemberUuidCiphertext`. Without slot-bound AAD a malicious relay can splice one member's profile ciphertext into another's slot or a title ciphertext into the timer field.
  2. `GroupStateSnapshot` carries the structured fields (decrypted title/timer + per-member `{ UuidCiphertext, Role, EncryptedProfileCredential, JoinedAtEpoch }` + pending `{ Role, AddedByCiphertext, InvitedAtUtc }`) — no monolithic blob type crosses the port.
  3. **Absorbs `FIX-13`:** `BuildMembersFromRoster` reads `JoinedAtEpoch`/`InvitedAtUtc`/`AddedByCiphertext` from the relay-tracked entries — no `FirstOrDefault()?.Id ?? default` sentinel, no `UtcNow` re-stamping; rebase preserves provenance for unchanged members. `Declined`/`Expired`/`Unknown` entries → reconcile failure (`ROSTER_INCOMPLETE`-class), never silent drop; no `default` `PublicIdentityId` may reach `MembershipState.Invited`.
  4. Commit requests carry the typed delta + only the ciphertexts for the fields the caller encrypted — e.g., a `ModifyTitle` commit carries `EncryptedTitle` only, never the member map.
- **Verify:** `dotnet test source/Percolator.Application.Tests --no-restore --filter "FullyQualifiedName~GroupStateSynchronizer"`; regression: rebase twice → member `JoinedAtUtc`/`JoinedAtEpoch` unchanged (relay-supplied provenance).
- **QMS:** `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `INV-AGGREGATE-ENCAPSULATION`, `SYS-RESULT-DRIVEN-INGRESS`

---

### FIX-02C ⬜ — Apps.Chat: `GroupLifecycleService` Commits Structured Field Deltas

- **Addresses Findings:** `CAND-02` (caller half)
- **Dependencies:** `FIX-02A`, `FIX-02B`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`CommitGroupMutationAsync` + every mutation caller)
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs` + test doubles (`FakeGroupWireCodec`, fake relay client)
- **Contract / Mechanism:**
  1. Each group mutation encrypts **only the field/slot it changes** via the new per-field `IGroupWireCodec` (`RenameGroupAsync` → `SetTitle` + `EncryptTitle` output only; `UpdateOwnMemberProfileAsync` → `SetOwnProfileCredential` + `EncryptMemberProfile` for the owner's ciphertext key only). No full-roster serialization leaves the client.
  2. `CommitGroupMutationAsync` updates the local `GroupChannel` from the *confirmed* applied delta (the relay-signed mutation), not from a re-serialized blob — `Rebase` then consumes structured fields so local aggregate state equals relay state.
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"` — assert each commit transmits only the mutated field's ciphertext.
- **QMS:** `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `INV-AGGREGATE-ENCAPSULATION`

---

### FIX-02D ⬜ — Infrastructure: Structured Proto/Endpoint/Codec/Ledger Persistence + Relay-Constructed Signature

- **Addresses Findings:** `CAND-45` (absorbs `FIX-31`), `CAND-02` (adapter half), `CAND-36` (slot binding realized on the wire)
- **Dependencies:** `FIX-02A`, `FIX-02B`, `FIX-02C`; coordinate schema additions with `FIX-35`
- **Files:**
  - `Modify` `source/Percolator.Infrastructure/Protos/anonymous_group.proto` + `group_wire.proto` (structured state messages, per-action commit payloads, structured genesis)
  - `Modify` `source/Percolator.Infrastructure/Serialization/ProtobufGroupWireCodec.cs` (implement the `FIX-02B` per-field methods incl. slot-bound AAD)
  - `Modify` `source/Percolator.Infrastructure/Transport/Endpoints/AnonymousGroupRelayEndpoint.cs` (`CommitRosterMutation` → typed deltas + applied-actions signing)
  - `Modify` `source/Percolator.Infrastructure/Transport/GrpcAnonymousGroupRelayClient.cs`
  - `Modify` `source/Percolator.Infrastructure/Persistence/Repositories/SqliteRelayLedgerRepository.cs` + EF entities/`PercolatorDbContext`
- **Contract / Mechanism:**
  1. `CommitRosterMutation` accepts structured per-action payloads (delta kind + only the affected field ciphertexts); translate to the `FIX-02A` delta, invoke `CommitMutation`, map `RelayAppliedMutation` to the response. `NewRosterBlob` and caller-supplied `ChangeActions` are deleted from the proto (mark reserved).
  2. **Relay-constructed signature (absorbs `FIX-31`):** serialize `GroupChangeActions` *from the applied delta* and sign over **`ChannelId || NewRevision (post-commit CurrentEpoch) || ChangeActions`** — Signal's notary binding (group id + new revision + exact applied actions). The signature attests the committed mutation; the `IsRemovalMutation` mislabeling path dies with the echo.
  3. `CreateGroup` genesis payload becomes structured (title/timer ciphertexts + creator ciphertext + pending set) — `EncryptedGenesisBlob` goes away with the monolith.
  4. `FetchGroupState` returns the structured snapshot; the client decrypts per-field.
  5. `SqliteRelayLedgerRepository` per `DEC-RELATIONAL-OVER-JSON`: persist each `ActiveMembers`/`PendingMembers` entry as relational rows keyed `(ChannelId, UuidCiphertext)` with role, `EncryptedProfileCredential` BLOB, `JoinedAtEpoch` (pending: role, `AddedByCiphertext`, `InvitedAtUtc`) — **never** a single unmigrated JSON/blob column.
- **Verify:** `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~AnonymousGroupRelayEndpoint|FullyQualifiedName~ProtobufGroupWireCodec|FullyQualifiedName~RelayLedger"`; mismatch test: commit `DeleteMember` → signature covers `(ChannelId, NewEpoch, DeleteMember)`, not caller bytes.
- **QMS:** `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `SYS-GROUP-REMOVAL-KEY-ROTATION`, `HAZ-REMOVED-MEMBER-EAVESDROPPING`, `INV-CHAT-SENDER-AUTH`, `DEC-RELATIONAL-OVER-JSON`

---

### FIX-03 ⬜ — Domain: Verify Credential Signature & Actor Binding at Aggregate Write Path

- **Addresses Findings:** `CAND-03`
- **Files:**
  - `Modify` `source/Percolator.Domain/Channels/Model/GroupChannel.cs` (`UpdateMemberProfileCredential` ~L459, `PromotePendingMember` ~L238, `CreateGenesis` ~L67)
  - `Modify` all callers passing credentials (`GroupStateSynchronizer.BuildMembersFromRoster` path, `GroupLifecycleService`, tests)
- **Contract / Mechanism:**
  1. Add `ICryptoEngine` parameter to `UpdateMemberProfileCredential`/`PromotePendingMember`/credential-carrying `CreateGenesis` overloads; call `credential.VerifySignature(Id, actorId-or-memberId, engine)` and return `DomainResult.Failure(new DomainError("INVALID_CREDENTIAL", "..."))` on failure — credentials that don't verify never enter the aggregate.
  2. `UpdateMemberProfileCredential` must also reject `credential.ProfileRevision <= existing.ProfileRevision` (monotonic rollback guard) with `DomainError("STALE_PROFILE_REVISION", ...)`.
  3. Update all call sites (`GroupLifecycleService` already has `ICryptoEngine` in scope).
- **Verify:** `dotnet test source/Percolator.Domain.Tests --no-restore --filter "FullyQualifiedName~GroupChannel"`; existing credential tests updated for the new engine param.
- **QMS:** `HAZ-KEY-SUBSTITUTION-MITM`, `SYS-GROUP-MEMBERSHIP-LIFECYCLE`

---

### FIX-04 ⬜ — Domain: `IdentityProfile.ProfileRevision` Mutator Discipline

- **Addresses Findings:** `CAND-05`
- **Files:**
  - `Modify` `source/Percolator.Domain/Identities/Model/IdentityProfile.cs` (~L16, ~L34-55, ~L115)
  - `Modify` all `Rehydrate` call sites (`SqliteIdentityProfileRepository`, tests) to pass persisted `profileRevision` explicitly
  - `Modify` `SimulatedPersonaHost` / `ProfileSyncWorkflow` call sites for the mutator rename (see `AUDIT-08` for ownership root cause)
- **Contract / Mechanism:**
  1. `Rehydrate`: make `profileRevision` a **required** parameter (drop `= 1` default) so persistence adapters cannot silently roll back.
  2. Rename `IncrementProfileRevision()` → `AdvanceProfileRevisionForUpload()` (or equivalent intention-revealing name) to reflect it is only called by the profile-upload flow — narrow who legitimately calls it; consider folding the increment into the same command that produces the upload so an unbound public mutator isn't left standing.
- **Verify:** `dotnet test source/Percolator.Domain.Tests --no-restore --filter "FullyQualifiedName~IdentityProfile"`; `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~IdentityProfileRepository"`.
- **QMS:** `INV-AGGREGATE-ENCAPSULATION`

---

### FIX-05 ⬜ — Domain: Emit `MemberProfileUpdatedEvent` from `UpdateMemberProfileCredential`

- **Addresses Findings:** `CAND-06`
- **Files:**
  - `Create` `source/Percolator.Domain/Channels/Events/MemberProfileUpdatedEvent.cs` (mirroring `ChannelMemberRoleChangedEvent` shape)
  - `Modify` `source/Percolator.Domain/Channels/Model/GroupChannel.cs` (`UpdateMemberProfileCredential` ~L459: `AddDomainEvent(new MemberProfileUpdatedEvent(Id, actorId, CurrentEpoch, LastActivityUtc))`)
- **Contract / Mechanism:**
  1. `public sealed record MemberProfileUpdatedEvent(ChannelId ChannelId, PublicIdentityId MemberId, EpochNumber Epoch, DateTimeOffset OccurredOnUtc) : IDomainEvent;` — match sibling event record conventions exactly.
- **Verify:** `dotnet test source/Percolator.Domain.Tests --no-restore --filter "FullyQualifiedName~GroupChannel"`.
- **QMS:** `INV-AGGREGATE-ENCAPSULATION`

---

### FIX-06 ⬜ — Domain: `Rebase` Credential Preservation Must Not Mask Removals or Dedup Silently

- **Addresses Findings:** `CAND-07`
- **Files:**
  - `Modify` `source/Percolator.Domain/Channels/Model/GroupChannel.cs` (`Rebase` ~L571-588)
- **Contract / Mechanism:**
  1. Replace silent prev-credential restoration with monotonic comparison: preserve `prevCred` only when `prevCred.ProfileRevision` is **greater** than any interpretation of the incoming entry (i.e., incoming has no credential) **and** `prevCred` still verifies against the incoming member's identity — OR simpler: stop preserving entirely and make the roster authoritative (relay roster entries always carry credentials per `FEAT-INFRA-01` `RosterEntry.ProfileCredential`; a missing credential in a snapshot **is** a removal). Choose during FIX — roster-authoritative is the minimal-trust rule.
  2. Duplicate member IDs in `rosterList` must return `DomainResult.Failure(new DomainError("DUPLICATE_MEMBER", ...))` instead of `TryAdd`-skipping.
- **Verify:** `dotnet test source/Percolator.Domain.Tests --no-restore --filter "FullyQualifiedName~GroupChannel"`; update `UpdateMemberProfileCredential_And_Rebase_PreservesCredential` to match the new rule.
- **QMS:** `HAZ-REMOVED-MEMBER-EAVESDROPPING`, `SYS-GROUP-MEMBERSHIP-LIFECYCLE`

---

### FIX-07 ⬜ — Domain: `ChannelMember` Silent Credential Drop & Ignored `DomainResult`

- **Addresses Findings:** `CAND-08`
- **Files:**
  - `Modify` `source/Percolator.Domain/Channels/Model/ChannelMember.cs` (ctor ~L32, `SetProfileCredential` ~L93)
  - `Modify` `source/Percolator.Domain/Channels/Model/GroupChannel.cs` (`PromotePendingMember` ~L255, `UpdateMemberProfileCredential` ~L470)
- **Contract / Mechanism:**
  1. `ChannelMember` ctor: `throw new ArgumentException` (programmer error, not domain failure) when `profileCredential != null && state is not Active` — converting silent data loss into a defect signal.
  2. `GroupChannel`: propagate `SetProfileCredential`'s `DomainResult` (return it on failure) in both call sites rather than discarding.
- **Verify:** `dotnet test source/Percolator.Domain.Tests --no-restore --filter "FullyQualifiedName~GroupChannel"`.
- **QMS:** `INV-AGGREGATE-ENCAPSULATION`

---

### FIX-08 ⬜ — Domain Tests: `GroupMemberProfileCredential` Tamper Matrix + `CreateGenesis` `ADMIN_NOT_ACTIVE`

- **Addresses Findings:** `CAND-10`
- **Files:**
  - `Create` `source/Percolator.Domain.Tests/Channels/GroupMemberProfileCredentialTests.cs`
  - `Modify` `source/Percolator.Domain.Tests/Delivery/RelayGroupLedgerTests.cs` (add genesis `ADMIN_NOT_ACTIVE` `[TestCase]`)
- **Contract / Mechanism:**
  1. `CreateSigned` → `VerifySignature` happy path `true`; `[TestCase]`-matrix tamper cases → `false`: wrong `channelId`, wrong `memberId`, mutated `profileKey32` byte, mutated signature byte, `profileRevision` mismatch. Use the deterministic in-repo `ICryptoEngine` double or real `SignalCryptoEngine` — whichever the domain test suite already injects.
  2. `RelayGroupLedgerTests`: `[TestCase]` where genesis `adminUuidCiphertexts` is disjoint from `activeUuidCiphertexts` → `ADMIN_NOT_ACTIVE` failure.
- **Verify:** `dotnet test source/Percolator.Domain.Tests --no-restore --filter "FullyQualifiedName~GroupMemberProfileCredential|FullyQualifiedName~RelayGroupLedger"` — all green.
- **QMS:** `HAZ-KEY-SUBSTITUTION-MITM`, `SYS-GROUP-MEMBERSHIP-LIFECYCLE`

---

### FIX-09 ⬜ — Application: Bound & Observe Pending-Author Relay Catch-Up in `ProcessGroupAsync`

- **Addresses Findings:** `CAND-11`, `CAND-16`, `CAND-18`
- **Files:**
  - `Modify` `source/Percolator.Application/Ingress/InboundIngressPipeline.cs` (`ProcessGroupAsync` ~L608-616)
  - `Create` `source/Percolator.Application/Groups/GroupReconcileGate.cs` (or extend `IChannelLockService`-adjacent service — see step 1)
  - `Modify` `source/Percolator.Application/DependencyInjection/ApplicationServiceCollectionExtensions.cs` (register the gate)
  - `Modify` `source/Percolator.Application.Tests/Ingress/AppHostPipelineTests.cs`
- **Contract / Mechanism:**
  1. Introduce per-channel coalescing + cooldown for the pending-author reconcile branch: a keyed in-flight map (`ConcurrentDictionary<ChannelId, Task>`) so concurrent frames share one reconcile, plus a short monotonic backoff (e.g., `TimeProvider`-driven last-attempt stamp; skip reconcile if attempted within `T`) so failed reconciles don't retry per frame.
  2. Capture `ReconcileFromRelayAsync`'s `DomainResult`: on failure, log via an injected `ILogger`-style port (or emit an application-level diagnostic event) with the `DomainError.Code` — no silent discard.
  3. Tests: (a) pending author + reconcile failure → frame still fails `UNAUTHORIZED_GROUP` and failure is observable; (b) two pending-author frames during cooldown → synchronizer called once; (c) happy path preserved.
- **Verify:** `dotnet test source/Percolator.Application.Tests --no-restore --filter "FullyQualifiedName~AppHostPipeline"`.
- **QMS:** `SYS-PRE-CRYPTO-INGRESS-PROTECTION`, `HAZ-INGRESS-RESOURCE-EXHAUSTION`, `DEC-RESULT-ORIENTED-HOTPATH`

---

### FIX-10 ⬜ — Application: Serialize `ReconcileFromRelayAsync` Under `IChannelLockService`

- **Addresses Findings:** `CAND-12`
- **Files:**
  - `Modify` `source/Percolator.Application/Groups/GroupStateSynchronizer.cs` (`ReconcileFromRelayAsync` ~L57-156; ctor +`IChannelLockService`)
  - `Modify` `source/Percolator.Application.Tests` fake/`FakeGroupStateSynchronizer` call sites if ctor changes surface in tests
- **Contract / Mechanism:**
  1. Inject `IChannelLockService` and wrap the aggregate read→rebase→save region (`GetGroupByIdAsync` through `SaveGroupAsync`) in `using (await _channelLockService.AcquireLockAsync(channelId, ct))` — the relay network fetch may occur before the lock to shorten hold time, but the re-fetched `group`, `Rebase`, credential epoch update, and both saves must execute inside the lock so concurrent reconciles/local mutations cannot interleave.
  2. Callers holding the same channel lock while invoking reconcile must be audited: `ProcessGroupAsync` calls reconcile *before* `AcquireLockAsync` (safe today); document the lock-ordering rule (`reconcile-lock → channel-lock` is the only legal order) in `Percolator.Application/Design.md`.
- **Verify:** `dotnet test source/Percolator.Application.Tests --no-restore`; add a two-concurrent-reconcile regression test if feasible with `KeyedSemaphoreLockService`.
- **QMS:** `INV-CHANNEL-SERIALIZATION-GATE`, `SYS-ATOMIC-STATE-PERSISTENCE`

---

### FIX-11 ⬜ — Application: Surface Endorsement-Ingestion Failures

- **Addresses Findings:** `CAND-13`
- **Files:**
  - `Modify` `source/Percolator.Application/Groups/GroupStateSynchronizer.cs` (`TryIngestEndorsementsAsync` ~L251-262)
- **Contract / Mechanism:**
  1. Replace the empty `catch` body with structured logging (`ILogger<GroupStateSynchronizer>` or the app's diagnostic port) including `channelId`, `ex.GetType().Name`, and `ex.Message` — keep the non-fatal semantics but make failures observable. If the codebase convention is a logging abstraction port, match the port used by sibling services rather than `Microsoft.Extensions.Logging` directly.
- **Verify:** `dotnet test source/Percolator.Application.Tests --no-restore --filter "FullyQualifiedName~GroupStateSynchronizer|FullyQualifiedName~AppHostPipeline"`.
- **QMS:** `anti-shortcut-discipline` Rule (explicit error signaling), `SYS-RESULT-DRIVEN-INGRESS`

---

### FIX-12 ⬜ — Application: Persist-Then-Publish Ordering & Atomic Epoch Save in `ReconcileFromRelayAsync`

- **Addresses Findings:** `CAND-14`, `CAND-19`
- **Files:**
  - `Modify` `source/Percolator.Application/Groups/GroupStateSynchronizer.cs` (~L129-153)
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`CommitGroupMutationAsync` ~L908-910 — opposite save ordering)
  - `Modify` `source/Percolator.Application/Ports/` repository port(s) — only if a combined save unit is required (see step 2)
- **Contract / Mechanism:**
  1. Move `GroupMemberRemovedApplicationEvent` publication to **after** both saves complete (align with `GroupRosterSynchronizedApplicationEvent` already-post-save ordering): compute `removedMemberIds` pre-save, publish post-save.
  2. Collapse `credentials.UpdateEpoch` + `SaveAsync(credentials)` + `SaveGroupAsync(group)` into a single transactional unit: if both repos share the `PercolatorDbContext`, save through one `SaveChangesAsync` path (or an `IChannelStateStore.SaveRebaseAsync(group, credentials)` combined port) so a crash cannot persist an advanced credentials epoch with a stale group epoch.
  3. **Unify the dual-save ordering across both writers** (`CAND-19`): `CommitGroupMutationAsync` currently saves group→credentials while `ReconcileFromRelayAsync` saves credentials→group. Route both through the same combined save unit from step 2 so there is exactly one persist path for `(group, credentials)` epoch pairs.
- **Verify:** `dotnet test source/Percolator.Application.Tests --no-restore`; ordering test: publisher must observe removed-event only after both save fakes recorded success.
- **QMS:** `DEC-OUTBOX-FIRST`, `SYS-ATOMIC-STATE-PERSISTENCE`, `HAZ-CRASH-STATE-DESYNC`

---

### FIX-13 ⛔ — Absorbed into `FIX-02B`: Roster-Member Provenance — No Sentinel Inviter, Preserve Join Metadata

- **Addresses Findings:** `CAND-15`
- **Status:** Superseded — once `RelayGroupLedger` tracks `JoinedAtEpoch`/`InvitedAtUtc`/`AddedByCiphertext` per entry (`FIX-02A`), `BuildMembersFromRoster` reads real provenance from the structured snapshot (`FIX-02B` step 3) instead of `FirstOrDefault()?.Id ?? default` sentinels and `UtcNow` re-stamping. The heuristic patches described here are obsolete.

---

### FIX-14 ⬜ — Apps.Chat: Durable & Observable `SignedGroupChange` Fan-Out

- **Addresses Findings:** `CAND-20`, `CAND-27` (verification)
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`FanOutGroupChangeAsync` ~L948-978)
  - `Modify` `source/Percolator.Application/Ports/` + outbox implementation — if a durable fan-out queue is required (see step 2)
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs`
- **Contract / Mechanism:**
  1. Capture `SendPayloadAsync`'s `DomainResult` inside the fan-out loop; on failure log `_logger.LogWarning` with `member.Id`, `group.Id`, `Error.Code` — consistent with `SendGroupInvitationPairwiseAsync`.
  2. Durability: enqueue the `SignedGroupChange` per-member into the existing outbound durable queue (the same path `IPayloadSender` uses for retries, if it persists — verify; otherwise a persisted `IGroupChangeOutbox` drained by a worker) so a dropped send is retried, not lost.
  3. Removal-notice gap (pre-existing, verify before expanding scope): decide whether an evicted member should receive a final `SignedGroupChange`/removal notice at their last-known membership before exclusion — today the fan-out set is post-mutation `ActiveMembers` only. If yes, include the removed target in the fan-out set for `DeleteMember` kinds.
  4. Verify `RelayedOneToOne` + `default(DeviceId)` actually reaches non-contact members (account-level/GSE-token resolution in egress) — add an integration test covering a non-contact member receiving a `GroupChange`.
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`.
- **QMS:** `DEC-OUTBOX-FIRST`, `SYS-BLINDED-RELAY-ENVELOPES`, `HAZ-REMOVED-MEMBER-EAVESDROPPING`

---

### FIX-15 ⬜ — Apps.Chat: Enforce `FetchedProfileSlot.HostedRevision` Rollback Check

- **Addresses Findings:** `CAND-21`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Ingress/ChatPayloadHandler.cs` (`HandleProfileCapabilityAsync` ~L310-341)
  - `Modify` `source/Percolator.Apps.Chat.Tests/TestDoubles/FakeProfileDeliveryClient.cs` (already carries `HostedRevisions` — seed mismatches in tests)
  - `Modify` `source/Percolator.Apps.Chat.Tests/Ingress/ChatPayloadHandlerTests.cs`
- **Contract / Mechanism:**
  1. After `FetchProfileAsync` succeeds, compare `fetchResult.Value.HostedRevision` against `dto.Revision`: when `HostedRevision < dto.Revision` (relay serving a stale slot vs the sender-claimed revision) treat as rollback — reject/skip ingestion and log a warning (possible tamper or stale-relay signal). When `HostedRevision > dto.Revision`, record the slot's hosted revision on the `PeerProfileRecord`/snapshot rather than blindly trusting `dto.Revision`.
  2. Decide whether `PeerProfileRecord.Revision` should store `HostedRevision` (relay-authoritative) vs `dto.Revision` (sender-claimed) — document the choice; the inner `ProfileMetadata.Revision` remains bound by `DecryptProfile`.
  3. Producer-side floor (`CAND-47`): in `GrpcProfileDeliveryClient.FetchProfileAsync`, reject `response.Revision == 0` (return `PROFILE_FETCH_FAILED`/invalid response) before constructing `FetchedProfileSlot` — a hosted slot can never legitimately carry revision 0.
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~ChatPayloadHandler"`; regression: `HostedRevision < dto.Revision` → profile not saved, warning logged.
- **QMS:** `HAZ-KEY-SUBSTITUTION-MITM`, `SYS-RESULT-DRIVEN-INGRESS`

---

### FIX-16 ⬜ — Apps.Chat: Remove Dead `_localDeviceContext` Dependency from `GroupLifecycleService`

- **Addresses Findings:** `CAND-22`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (field ~L52, ctor param ~L78, assignment ~L103)
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs` / `GroupLifecycleTestDoubles.cs` (ctor call site)
- **Contract / Mechanism:**
  1. Remove the unused `ILocalDeviceContext _localDeviceContext` field, ctor parameter, and assignment; update DI/test call sites.
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`.
- **QMS:** `anti-shortcut-discipline` (no dead dependencies)

---

### FIX-17 ⬜ — Apps.Chat: Zeroize Abandoned `GroupMasterKey` Temporary in `AcceptGroupInvitationAsync`

- **Addresses Findings:** `CAND-23`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (~L367-373)
- **Contract / Mechanism:**
  1. Materialize the inline `GroupMasterKey.FromSpan(invitation.GroupMasterKey)` used for `DeriveBlobKey` into a `using var` before the `GroupCredentials` constructor call (e.g., `using var derivedSourceKey = GroupMasterKey.FromSpan(invitation.GroupMasterKey);` then `DeriveBlobKey(derivedSourceKey)`) so the heap copy is zeroized on scope exit. Audit the same file for other inline `FromSpan` temporaries feeding crypto derivations.
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`.
- **QMS:** `SYS-DETERMINISTIC-ZEROIZATION`, `INV-SECRET-ZEROIZATION`

---

### FIX-18 ⬜ — Apps.Chat: Fail-Closed Removal Detection & Sender-Key Invalidation

- **Addresses Findings:** `CAND-24`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`IsRemovalMutation` ~L1134-1139, call site ~L621-624)
- **Contract / Mechanism:**
  1. Change `IsRemovalMutation` semantics: when `DeserializeSignedChangeActions` fails, treat the change as **potentially-removal** (invalidate sender keys — cheap, self-healing) instead of silently skipping; alternatively compare pre/post-reconcile active membership (the synchronizer already computes removed IDs internally — expose them or recompute from the reloaded group) as the authoritative signal rather than trusting the mutation-kind hint.
  2. Log the undecodable-actions case via `_logger.LogWarning`.
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`; test: malformed signed change + removal reconcile → `InvalidateSenderKeyAsync` still called.
- **QMS:** `SYS-GROUP-REMOVAL-KEY-ROTATION`, `HAZ-REMOVED-MEMBER-EAVESDROPPING`

---

### FIX-19 ⬜ — Apps.Chat: Zeroize Group-Master-Key Material in Invitation Payload Path

- **Addresses Findings:** `CAND-25`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`CreateGroupAsync` ~L215-226, `InviteGroupMemberAsync` ~L695-706)
  - `Review` `source/Percolator.Apps.Chat/Features/GroupInvitations/GroupInvitationDto.cs` (whether the DTO can carry `Memory<byte>`/disposable wrappers vs raw `byte[]`)
- **Contract / Mechanism:**
  1. After `SendGroupInvitationPairwiseAsync`, zeroize the `GroupMasterKey`/`ZkGroupPublicParams` `byte[]` copies (`CryptographicOperations.ZeroMemory`) and, where feasible, the serialized padded envelope buffer. If the serializer contract forces long-lived `byte[]` retention on the DTO, wrap key fields in a disposable secret type or document the residual-exposure exception.
  2. Note dependency: the padded-envelope bytes produced by `SteppedPadding.CreatePaddedEnvelopeBytes` may be retained inside `OutboundPayloadContext` through egress — verify whether egress clones/zeroizes; scope to what's provably owned by this call path.
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`.
- **QMS:** `SYS-DETERMINISTIC-ZEROIZATION`, `INV-SECRET-ZEROIZATION`

---

### FIX-20 ⬜ — Apps.Chat: Enforce Consent Gate — Active Channel + Active Contact for Group Invites

- **Addresses Findings:** `CAND-28`, `CAND-35` (test coverage)
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`InviteGroupMemberAsync` ~L665-675, `CreateGroupAsync` invite loop ~L206-213)
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs`
- **Contract / Mechanism:**
  1. In `InviteGroupMemberAsync`, require `directChannel.Status == DirectChannelStatus.Active` (not just non-null) **and** `directChannel.RelayEndpoint == group.RelayEndpoint` (same-relay parity per plan — fetch the group's endpoint before the guard, inside the pre-commit section) — return `DIRECT_CHANNEL_REQUIRED`/`CHANNEL_NOT_ACTIVE`/`RELAY_MISMATCH` otherwise so a `PendingAcceptance` or cross-relay channel cannot carry key material.
  2. Require `contact?.State == ContactState.Active` (not just `TrustLevel != Blocked`) — `PendingApproval`, `PendingOutbound`, `Rejected`, and absent contacts are all non-consenting. Decide whether `Tofu`-vs-`Untrusted` trust levels gate invites or whether `Active` state alone is the consent signal; document the choice.
  3. Apply the same `Status == Active` check in the `CreateGroupAsync` invite loop (currently silently skips non-existent channels; extend to skip non-active ones, ideally with the same warning log).
  4. Tests: `PendingAcceptance` channel + `PendingApproval`/`PendingOutbound`/missing contact → invite rejected with zero relay mutations; happy-path preserved (`CAND-35` coverage).
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`.
- **QMS:** `SYS-CONTACT-CONSENT-GATE`, `DEC-PAIRWISE-GROUP-INVITES`, `HAZ-KEY-SUBSTITUTION-MITM`

---

### FIX-21 ⬜ — Apps.Chat: Align Credential `ProfileRevision` With Hosted Slot Revision

- **Addresses Findings:** `CAND-29`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`TryBuildLocalProfileCredentialAsync` ~L738-750, `UpdateOwnMemberProfileAsync` ~L710-735)
  - `Review` `source/Percolator.Apps.Chat/Features/Profiles/ProfileSyncWorkflow.cs` (profile-upload path that owns `IdentityProfile.ProfileRevision` progression — see `AUDIT-08` cross-ref)
- **Contract / Mechanism:**
  1. Decide the authoritative revision source for the group credential: (a) `IdentityProfile.ProfileRevision` only when the profile has been successfully uploaded to **this group's relay** (needs per-relay hosted-revision tracking), or (b) sign revision `0`/omit until first upload. The `?? 1u` fallback must go — a missing `IdentityProfile` should either fail credential build or produce an explicitly "unpublished" credential, not a fabricated revision.
  2. `UpdateOwnMemberProfileAsync` should fail (or skip with log) when the local profile has never been uploaded to the group's `RelayEndpoint` — peers cannot satisfy a credential whose revision has no hosted slot.
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`; regression: no `IdentityProfile` → credential build fails/skips, not `revision=1`.
- **QMS:** `HAZ-KEY-SUBSTITUTION-MITM`, `SYS-GROUP-MEMBERSHIP-LIFECYCLE`

---

### FIX-22 ⬜ — Apps.Chat: Consistent Cred-Less Handling for Credential Build Failures

- **Addresses Findings:** `CAND-30`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`CreateGroupAsync` ~L125, `AcceptGroupInvitationAsync` ~L310, `UpdateOwnMemberProfileAsync` ~L714)
- **Contract / Mechanism:**
  1. Pick one policy for `TryBuildLocalProfileCredentialAsync` returning `null`: either fail all three flows with `PROFILE_KEYS_MISSING` (strongest — every active member must carry a credential), or allow cred-less join but log a warning + emit a domain-visible signal so the missing credential is observable rather than silent. Document the chosen invariant in `GroupChannel`'s member-credential contract.
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`.
- **QMS:** `anti-shortcut-discipline` (explicit error signaling), `SYS-GROUP-MEMBERSHIP-LIFECYCLE`

---

### FIX-23 ⬜ — Apps.Chat: Persist Outbound Invitation for Resend/Tracking

- **Addresses Findings:** `CAND-31`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`InviteGroupMemberAsync` ~L690-707)
  - `Review` `source/Percolator.Apps.Chat/Features/GroupInvitations/` + `IGroupInvitationRepository` (whether a sender-side invitation record type/port exists or must be added)
- **Contract / Mechanism:**
  1. Persist an outbound invitation record (invitation id, invitee, channel, expiry, send status) before/with the pairwise send so a failed send can be retried with the **same** `InvitationId` — avoids the new-id-per-attempt drift and gives the UI a trackable pending invite.
  2. Resend path: `InviteMember` rejects already-`Invited` targets, so retry must reuse the persisted record + resend the DTO without re-committing `AddPending` — model the command as "resend existing invite" vs "create new invite".
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`; test: send failure → retry resends same `InvitationId`, no second `AddPending` commit.
- **QMS:** `DEC-PAIRWISE-GROUP-INVITES`, `SYS-GROUP-MEMBERSHIP-LIFECYCLE`

---

### FIX-24 ⬜ — Apps.Chat: Skip No-Op `ModifyMemberProfile` Commits

- **Addresses Findings:** `CAND-32`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` (`UpdateOwnMemberProfileAsync` ~L720-726)
- **Contract / Mechanism:**
  1. Before calling `CommitGroupMutationAsync`, compare the rebuilt credential against the member's existing `ProfileCredential` (profile key + identity key + revision + signature); when identical, return `Success` early without a relay commit — avoids epoch burn and peer re-sync noise. (Equality semantics need a comparison on `GroupMemberProfileCredential` — add only if absent.)
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupLifecycle"`; regression: identical profile update → zero relay commits.
- **QMS:** `DEC-RESULT-ORIENTED-HOTPATH`, `SYS-GROUP-MEMBERSHIP-LIFECYCLE`

---

### FIX-25 ⬜ — Apps.Chat: Identity-Key Pinning Anchor for Non-Contact Co-Member Credentials

- **Addresses Findings:** `CAND-36`, `CAND-40`, `CAND-41`
- **Dependencies:** `FIX-02A`..`D` (slot-bound credentials it pins against)
- **Files:**
  - `Create` `source/Percolator.Application/Ports/IPeerIdentityKeyPinStore.cs` (`GetPinnedKeyAsync(localOwnerId, memberId, ct)` / `PinAsync(localOwnerId, memberId, key, ct)` — the owner-scoped pin port; Apps.Chat must not reach into storage directly)
  - `Create` `source/Percolator.Infrastructure/Persistence/Repositories/SqlitePeerIdentityKeyPinStore.cs` (implements the port; `(LocalOwnerId, PeerId)` composite key)
  - `Modify` `source/Percolator.Apps.Chat/Features/Profiles/GroupRosterProfileSyncService.cs` (~L360-366, sync loop ~L347-427)
  - `Review` `source/Percolator.Application/Ports/IPeerDeviceRegistrationStore.cs` (whether `GetIdentityKeyAsync` should be owner-scoped)
  - `Modify` `source/Percolator.Apps.Chat.Tests/Features/Profiles/GroupRosterProfileSyncServiceTests.cs`
- **Contract / Mechanism:**
  1. **Ground truth (verified vs libsignal/Signal-Server):** Percolator's group host relay *is* a zkgroup issuer (`ServerSecretParams`, `SignalCrypto.IssueAuthCredentialWithPni`) — "no issuer" was wrong — but `Signal.Interop` exports no `ExpiringProfileKeyCredential`/`ProfileKeyCiphertext` FFI, so a server-vouched `(ACI, ProfileKey)` credential (Signal's `ProfileKeyCredentialPresentation`) is unavailable. Once `FIX-02A..D` land per-member slots, only the verified `AuthCredentialWithPni` presenter can write their own `EncryptedProfileCredential` — roster-writer forgery is closed and no protocol redesign is needed.
  2. `IdentityPublicKey` anchoring matches Signal's own model for non-contact co-members: **per-owner TOFU** (Safety-Number analogue). Persist the first verified observation of `cred.IdentityPublicKey` via `IPeerIdentityKeyPinStore` keyed `(localOwnerId, memberId)`; subsequent observations must match — a changed key is rejected (or surfaced as a Safety-Number-style warning), never silently re-pinned. `pinnedKey == null` still must not mean "accept".
  3. Scope/provenance for the device-store fallback: `GetIdentityKeyAsync(member.Id)` is unscoped — either add `localOwnerId` to the port or restrict the fallback to keys recorded from authenticated pairwise sessions (not arbitrary network observation).
  4. Throttle the member loop (`CAND-41`): bound per-sync fetch concurrency/cooldown per member so each trigger can't force N unbounded relay round-trips.
  5. Tests: first-observation pin persisted; later key mismatch rejected/warned; pin scoped per-persona; pinning via tainted device-store key impossible.
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupRosterProfileSync"`.
- **QMS:** `HAZ-KEY-SUBSTITUTION-MITM`, `SYS-ISOLATED-PERSONAS`, `SYS-RESULT-DRIVEN-INGRESS`

---

### FIX-26 ⬜ — PluginSdk/Application: Owner-Scope `IPeerProfileRepository` Writes & Reads

- **Addresses Findings:** `CAND-37`
- **Files:**
  - `Modify` `source/Percolator.PluginSdk/Profiles/IProfilePorts.cs` (`IPeerProfileRepository` signatures ~L43-50)
  - `Modify` `source/Percolator.Infrastructure/Persistence/Repositories/SqlitePeerProfileRepository.cs` (schema/indices)
  - `Modify` all call sites (`GroupRosterProfileSyncService`, `ChatPayloadHandler`, `PeerProfileQueryService`, test doubles)
- **Contract / Mechanism:**
  1. Add `localOwnerId` (or `(ownerId, peerId)` composite key) to `SaveAsync`/`GetByPeerIdAsync` and snapshot methods — profile records become persona-scoped, preventing cross-persona read-through and write-poisoning.
  2. Migration: existing rows need owner attribution (default to the identity that created them or a migration pass per `PercolatorDbContext` conventions).
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore` + `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~PeerProfile"`.
- **QMS:** `SYS-ISOLATED-PERSONAS`, `INV-AGGREGATE-ENCAPSULATION`

---

### FIX-27 ⬜ — Apps.Chat: Observable Avatar Download & Remove Dead Endpoint Branch

- **Addresses Findings:** `CAND-38`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Profiles/GroupRosterProfileSyncService.cs` (~L415-425)
- **Contract / Mechanism:**
  1. Remove or restructure the `string.IsNullOrWhiteSpace(avatarRef.RelayEndpointUri)` unconditional pass — when the URI is empty either skip with a debug log or rely on `BlobStorageService`'s own `INVALID_RELAY_URI` rejection *while checking the `DomainResult`*; either way the dead-guard intent must be explicit.
  2. Check `DownloadBlobAsync`'s `DomainResult` and `LogWarning` on failure; replace the empty `catch` with logged catch (same fix shape as `FIX-11`).
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~GroupRosterProfileSync"`.
- **QMS:** `anti-shortcut-discipline` (explicit error signaling), `SYS-RESULT-DRIVEN-INGRESS`

---

### FIX-28 ⬜ — Apps.Chat: Gate Group-Profile Broadcast on Per-Relay Upload & Observe Failures

- **Addresses Findings:** `CAND-39`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Profiles/ProfileSyncWorkflow.cs` (`BroadcastProfileToActiveContactsAsync` ~L142-156)
  - `Review` the profile-upload path (`ShareProfileWithPeerAsync`/profile-update flow) — where the `ProfileCiphertextPackage` gets hosted per relay
- **Contract / Mechanism:**
  1. Before `UpdateOwnMemberProfileAsync` per group, ensure the profile package for the advertised `ProfileRevision` is actually hosted on **that group's `RelayEndpoint`** (upload if absent — coordinate with `FIX-21`'s authoritative-revision decision). A credential must never reference a revision with no hosted slot on the relay its group uses.
  2. Log group-commit failures symmetrically with the contact loop (`LogWarning` with `group.Id` + error code) — group sends are currently silent.
  3. Cross-relay correlation — decide & record in `DecisionRegister.md` (no Signal precedent: Signal runs one profile server): either (a) document identical `ProfileKey`/`BlindedProfileLocator` advertised on every group relay as an accepted v1 hazard, or (b) derive per-relay keys — `HKDF(MasterProfileKey, relayIdentityId)` yields a distinct locator/ciphertext per relay and fits naturally since `GroupMemberProfileCredential` already carries a per-group `ProfileKey`.
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~ProfileSyncWorkflow"`.
- **QMS:** `HAZ-CROSS-RELAY-IDENTITY-CORRELATION`, `HAZ-KEY-SUBSTITUTION-MITM`, `SYS-RESULT-DRIVEN-INGRESS`

---

### FIX-29 ⬜ — Infrastructure: Zeroize Per-Field Codec Plaintexts in `ProtobufGroupWireCodec`

- **Addresses Findings:** `CAND-43`
- **Dependencies:** `FIX-02D` (the per-field codec methods it patches — the legacy `EncryptRoster`/`DecryptRoster` are deleted there)
- **Files:**
  - `Modify` `source/Percolator.Infrastructure/Serialization/ProtobufGroupWireCodec.cs` (new `EncryptTitle`/`EncryptDisappearingTimer`/`EncryptMemberProfile` + `Decrypt*` counterparts)
- **Contract / Mechanism:**
  1. Wrap each plaintext buffer (per-field `document.ToByteArray()`-equivalent serializations and `DecryptAesGcm` outputs) in `try/finally { CryptographicOperations.ZeroMemory(plaintext); }`. `DecryptMemberProfile` plaintext carries `ProfileKey` + identity key per member — the highest-value secret material in this codec. (If `FIX-02D` builds the new methods zeroized-first, this ticket reduces to verification + regression tests — note it accordingly.)
- **Verify:** `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~ProtobufGroupWireCodec"`.
- **QMS:** `SYS-DETERMINISTIC-ZEROIZATION`, `INV-SECRET-ZEROIZATION`

---

### FIX-30 ⬜ — Infrastructure: Fail-Loud Malformed Credentials at Every Hydration Boundary

- **Addresses Findings:** `CAND-44`, `CAND-52`
- **Files:**
  - `Modify` `source/Percolator.Infrastructure/Serialization/ProtobufGroupWireCodec.cs` (per-member `DecryptMemberProfile` per `FIX-02D` — the legacy `DecryptRoster` is deleted there)
  - `Modify` `source/Percolator.Infrastructure/Persistence/Repositories/SqliteChannelRepository.cs` (`MapMemberToDomain` ~L303-311)
  - `Modify` `source/Percolator.Infrastructure/Persistence/Repositories/SqliteIdentityProfileRepository.cs` (~L43,60)
- **Contract / Mechanism:**
  1. Wire side (`CAND-44`): in per-member `DecryptMemberProfile`, when a slot's plaintext carries **any** credential field (`ProfileKey`/`IdentityPublicKey`/`ProfileRevision`/`CredentialSignature` non-empty), require all lengths valid **and** `ProfileRevision >= 1` — otherwise fail the slot decode (a malformed credential must not parse "successfully" as credential-free). Remove `Math.Max(1u, …)` — no clamps on wire data.
  2. Persistence side (`CAND-52`): same fail-loud policy in `MapMemberToDomain` — a partially-populated credential quartet (any column set but incomplete/malformed) throws `InvalidOperationException` with member+channel id rather than hydrating a silently cred-less member; drop `Math.Max(1u, entity.MemberProfileRevision ?? 1u)` (null revision when keys present → corrupt; revision present without keys → corrupt).
  3. `SqliteIdentityProfileRepository`: replace `Math.Max(1u, entity.ProfileRevision)` — persisted `ProfileRevision < 1` is corrupt; either throw or surface an explicit error path, not a clamp (the entity default `= 1` already covers fresh rows).
- **Verify:** `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~ProtobufGroupWireCodec|FullyQualifiedName~SqliteChannelRepository"`; regression: `profile_revision=0` + valid lengths → slot decode failure; partial credential row → hydration error, not silent `cred=null`.
- **QMS:** `DEC-RESULT-ORIENTED-HOTPATH`, `SYS-RESULT-DRIVEN-INGRESS`

---

### FIX-31 ⛔ — Absorbed into `FIX-02`: Relay Signs the Actions It Applied

- **Addresses Findings:** `CAND-45`
- **Status:** Superseded — the Signal-V2 structured-state redesign (`FIX-02` step 5) has the relay construct `GroupChangeActions` from the mutation it actually committed and sign *that*, rather than echoing caller bytes. Patching `request.ChangeActions` on the legacy monolithic-blob path would be rework `FIX-02` deletes.
- **QMS:** `SYS-GROUP-REMOVAL-KEY-ROTATION`, `HAZ-REMOVED-MEMBER-EAVESDROPPING`, `INV-CHAT-SENDER-AUTH`

---

### FIX-32 ⬜ — Infrastructure: Structured-Endpoint Bounds & Lock-Table Hygiene

- **Addresses Findings:** `CAND-46`
- **Dependencies:** `FIX-02D` (the endpoint shape it bounds)
- **Files:**
  - `Modify` `source/Percolator.Infrastructure/Transport/Endpoints/AnonymousGroupRelayEndpoint.cs`
- **Contract / Mechanism:**
  1. **Post-`FIX-02D` shape:** `NewRosterBlob`/`EncryptedGenesisBlob`/caller `ChangeActions` no longer exist — bound the structured payload instead: per-field ciphertext ceilings (`EncryptedTitle`/`EncryptedDisappearingTimer`/`EncryptedProfileCredential` — KiB-scale documented constants), a max member/pending entry count per commit (documented roster-size constant), and a max request size → `ResourceExhausted` above them.
  2. Add the same `ZkPresentationProof.Length >= 64` style validation `FetchGroupState` uses (or validate via `ZkPresentationBytes` ctor contract mapped to `InvalidArgument`) so `FromSpan` can't throw unmapped.
  3. Bound `MutationLocks`: evict idle per-channel semaphores (e.g., `TryRemove` after release when no waiter, or a bounded `ConcurrentDictionary` size) so arbitrary `ChannelId`s can't grow the table forever.
- **Verify:** `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~AnonymousGroupRelayEndpoint"`.
- **QMS:** `SYS-PRE-CRYPTO-INGRESS-PROTECTION`, `HAZ-INGRESS-RESOURCE-EXHAUSTION`

---

### FIX-33 ⬜ — Infrastructure.Tests: Codec + Persistence Credential Round-Trip & Endpoint Authz Coverage

- **Addresses Findings:** `CAND-48`, `CAND-55`
- **Files:**
  - `Modify` `source/Percolator.Infrastructure.Tests/Serialization/ProtobufGroupWireCodecTests.cs`
  - `Modify` `source/Percolator.Infrastructure.Tests/Persistence/Vault/` (`SqliteChannelRepositoryTests.cs` — create if absent)
  - `Modify` `source/Percolator.Infrastructure.Tests/Transport/Endpoints/AnonymousGroupRelayEndpointTests.cs`
- **Contract / Mechanism:**
  1. Codec (post-`FIX-02D` shape): per-field round-trips — `EncryptMemberProfile`/`DecryptMemberProfile` preserves `ProfileKey`/`IdentityPublicKey`/`ProfileRevision`/`CredentialSignature`; malformed field lengths → slot decode failure (post-`FIX-30` semantics); **AAD binding**: a member-profile ciphertext moved into another member's slot, or a title ciphertext fed to `DecryptDisappearingTimer`, must fail AEAD — not decrypt across contexts.
  2. Persistence (`CAND-55`): `SaveGroupAsync`/`GetGroupByIdAsync` round-trip preserves `ChannelMember.ProfileCredential`; demotion (`Active`→`Invited`/removal) nulls the credential quartet in the row; partial-column row → hydration error (post-`FIX-30` semantics). Add `SqliteRelayLedgerRepository` structured-entry round-trips (member/pending rows incl. `JoinedAtEpoch`/`AddedByCiphertext`/`InvitedAtUtc`) post-`FIX-02D`.
  3. Endpoint (post-`FIX-02D` shape): non-admin attempting `ModifyRole`/`ModifyTitle`/`DeleteMember` deltas → `PermissionDenied`; non-active attempting `ModifyMemberProfile` → `PermissionDenied`; a `ModifyMemberProfile` payload carrying title/timer ciphertexts or a foreign member slot → rejected; pending self-promote asserting `Admin` → entry's pending role preserved; oversized per-field ciphertext / member-count overflow → `ResourceExhausted` (post-`FIX-32`); signature binds `(ChannelId, NewRevision, applied actions)` — not caller bytes.
- **Verify:** `dotnet test source/Percolator.Infrastructure.Tests --no-restore`.
- **QMS:** `qms-implementation-review-cycle` (test-first remediation), `SYS-GROUP-MEMBERSHIP-LIFECYCLE`

---

### FIX-34 ⬜ — Infrastructure: `GroupRosterProfileSyncHost` Fail-Loud Resolution & Isolated Fault Handling

- **Addresses Findings:** `CAND-51`
- **Files:**
  - `Modify` `source/Percolator.Infrastructure/Transport/Workers/GroupRosterProfileSyncHost.cs` (~L36-54)
- **Contract / Mechanism:**
  1. Replace `GetService<>()` + silent-null skip with `GetRequiredService<IGroupRosterProfileSyncService>()` (or log a warning when null if optional resolution is intentional — decide once). An unregistered sync service must surface, not swallow events.
  2. Wrap `OnEventAsync` body in try/catch → `ILogger<GroupRosterProfileSyncHost>.LogError` (add the `ILogger` ctor dep) so a sync fault never propagates into `IEventSubscriber` dispatch.
  3. Verify `INV-STAGE2-HOST-ISOLATION` in the fix: confirm `AddChatInfrastructure` (where `AddHostedService<GroupRosterProfileSyncHost>` was registered) only executes inside the Stage-2 post-unlock host — documented in `Stage2HostFactory`/`BaselineStage2HostFactory`.
- **Verify:** `dotnet test source/Percolator.Infrastructure.Tests --no-restore`; new test: unregistered service → observable failure/log, sync exception → subscription survives.
- **QMS:** `anti-shortcut-discipline` Rule 9, `SYS-RESULT-DRIVEN-INGRESS`, `INV-STAGE2-HOST-ISOLATION`

---

### FIX-35 ⬜ — Infrastructure: Schema Evolution for Added Credential Columns

- **Addresses Findings:** `CAND-53`
- **Files:**
  - `Modify` `source/Percolator.Infrastructure/Persistence/SqliteDatabaseMigrator.cs` (~L31-48)
  - `Review` `source/Percolator.Infrastructure/Persistence/PercolatorDbContext.cs` (all column additions since baseline schema)
  - `Review` `source/Percolator.Infrastructure/Persistence/Repositories/SqliteRelayLedgerRepository.cs` + its EF entities (`FIX-02D`'s `relay_group_ledgers` schema changes — new member/pending child tables or columns per `DEC-RELATIONAL-OVER-JSON`)
- **Contract / Mechanism:**
  1. `CREATE ... IF NOT EXISTS` only covers new tables — it does nothing for **columns added to existing tables**. Add an idempotent column-migration pass: after the create-script, run `PRAGMA table_info(<table>)` checks and `ALTER TABLE ... ADD COLUMN` for each column the model declares but the table lacks (start with `chat_channel_members` credential quartet + `identity_profiles.ProfileRevision` — both nullable/default-tolerant so `ALTER` is safe). Extend the same pass to `FIX-02D`'s `relay_group_ledgers` structured-state schema (member/pending entry tables/columns).
  2. Alternative: introduce real EF migrations (`dotnet ef migrations add`) and drop the `GenerateCreateScript` fallback — a bigger change; pick the `PRAGMA`+`ALTER` approach unless the team wants true migration versioning.
  3. Regression test: create a vault at the old schema (table without the new columns), run `MigrateAsync`, then hydrate a group with credentials — must succeed.
- **Verify:** `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~Migrat|FullyQualifiedName~Vault"`.
- **QMS:** `SYS-ATOMIC-STATE-PERSISTENCE`, `DEC-RELATIONAL-OVER-JSON`, `INV-ADAPTER-HYDRATION-BOUNDARY`

---

### FIX-36 ⬜ — Simulator: Stop `PublishProfileAsync` from Clobbering `IdentityProfile.ProfileRevision`

- **Addresses Findings:** `CAND-56`
- **Files:**
  - `Modify` `source/Percolator.Simulator/Features/Topology/SimulatedPersonaHost.cs` (`PublishProfileAsync` ~L502-507)
- **Contract / Mechanism:**
  1. Replace the `IdentityProfile.Create(...)` + `SaveAsync` at the end of `PublishProfileAsync` with a **load-modify-save**: `GetByIdAsync(PublicIdentityId)` → mutate display-name/revision fields as needed → `SaveAsync`. A fresh `Create` produces `ProfileRevision = 1`, undoing the `:378-385` catch-up on every publish — the persisted revision must be monotonic. (If `FIX-37` lands first and owns revision progression, this step becomes redundant — mark it absorbed.)
- **Verify:** `dotnet test source/Percolator.Simulator*` — or manual: publish twice, then `UpdateOwnGroupProfileAsync` → credential advertises rev N, not 1.
- **QMS:** `SYS-ATOMIC-STATE-PERSISTENCE`, `anti-shortcut-discipline` Rule 3

---

### FIX-37 ⬜ — Apps.Chat/Application: Production-Owned Profile-Update Workflow

- **Addresses Findings:** `CAND-57`, `CAND-58`
- **Files:**
  - `Modify` `source/Percolator.Apps.Chat/Features/Profiles/ProfileSyncWorkflow.cs` (add an `UpdateOwnProfileAsync`-style entry point, or a new `ProfileUpdateWorkflow`)
  - `Review` `source/Percolator.Desktop/` profile-edit flows — wire the new entry point to the real UI path
  - `Modify` `source/Percolator.Simulator/Features/Topology/SimulatedPersonaHost.cs` (~L354-385 — replace host-counter + repo catch-up with a call to the same workflow)
- **Contract / Mechanism:**
  1. Introduce a single production entry point for "my profile changed": `IncrementProfileRevision` (domain-owned) → encrypt+upload `ProfileCiphertextPackage` to the profile host relay(s) → `BroadcastProfileToActiveContactsAsync` (which already fans out `UpdateOwnMemberProfileAsync` to groups). No layer may bump `ProfileRevision` outside this workflow — that is the only valid revision-progression owner.
  2. `SimulatedPersonaHost.UpdateProfile`/`PublishProfileAsync` must call this workflow instead of hand-incrementing a private counter and backdoor-catching-up the repository; the host's `ProfileRevision` property should read the domain profile, not shadow it.
  3. Wire the Desktop profile-edit flow to the same entry point — today nothing calls `BroadcastProfileToActiveContactsAsync` in production (grep-verified), so contact+group propagation is simulator-only.
  4. Coordinate with `FIX-28` (per-relay upload gating) — this workflow owns the "upload before advertise" ordering.
- **Verify:** `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --filter "FullyQualifiedName~ProfileSync"`; end-to-end: profile edit → peers see new revision (relay hosted revision == advertised credential revision).
- **QMS:** `anti-shortcut-discipline` Rules 3/9, `SYS-RESULT-DRIVEN-INGRESS`, `HAZ-CROSS-RELAY-IDENTITY-CORRELATION`

---

### FIX-GATE-01 ⬜ — Full-Solution Test Suite, Simulator Replay & QMS Compliance Gate

- **Dependencies:** All `FIX-01` .. `FIX-NN` remediation tickets `✅`.
- **Files:**
  - `Modify` `source/plan-refactor.md` (~L3: update prerequisite note if `missing-features.md` reference or helper contracts changed during `FIX-*`).
- **Verification Steps:**
  1. Build the entire solution with zero warnings or errors:
     `dotnet build source/Percolator.sln --no-restore`
  2. Execute all unit, contract, and integration test suites across the solution:
     `dotnet test source/Percolator.sln --no-build --verbosity minimal`
  3. Execute the full `Percolator.Simulator` scripted scenario replay suite (mandatory whenever Simulator, Application, Chat, or Infrastructure DI/workflows change):
     `dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay Scenarios`
  4. Execute the automated QMS traceability and boundary compliance validator:
     `pwsh -File source/.gemini/skills/qms-implementation-review-cycle/scripts/validate-qms-compliance.ps1`
- **Verify:** All 4 commands exit `0` (`0` build warnings/errors, `0` failed tests, `0` skipped tests, all Simulator scenarios pass, QMS audit green).
- **QMS:** `SYS-GROUP-MEMBERSHIP-LIFECYCLE`, `SYS-GROUP-REMOVAL-KEY-ROTATION`, `SYS-DETERMINISTIC-ZEROIZATION`, `SYS-UNTRUSTED-ENDPOINT-SSRF-DENIAL`, `SYS-ISOLATED-PERSONAS`, `DEP-INFRA-SEGREGATION-ROLE`
