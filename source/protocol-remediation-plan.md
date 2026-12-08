# Percolator Protocol Security & Signal-Parity Remediation Plan (`PROTO-000` through `PROTO-DESK-01`)

**Prerequisite**: Start from a 100% green solution (`dotnet test source/Percolator.sln --no-restore` exits `0`).  
**Architectural Direction**: **Option A (Signal-like Account-ACI)** — `(PublicIdentityId, DeviceId)` on authenticated relay RPCs, Sealed Sender `Version1` + relay-signed `SenderCertificate`, Sealed Multi-Recipient Group Messages (`SendMultiRecipientMessage` authorized by real `libsignal` **`GroupSendEndorsement` / `GroupSendFullToken`** via `Signal.Interop`), authenticated upload/tracker/pipe tenancy tokens, channel-level disappearing timers, self-healing decryption-error receipts, and multi-device `MismatchedDevices` reconciliation.

```mermaid
flowchart TD
    Q0["PROTO-000: QMS RiskRegister Update"]
    D1["PROTO-DOM-01: Domain ACI/DeviceId Mailboxes & PreKeys"]
    D2["PROTO-DOM-02: Domain VOs (MismatchedDevices, SenderCert, GSE, Tokens, Receipts, Timers)"]
    D3["PROTO-DOM-03A: Domain Gate"]
    A1["PROTO-APP-01: Application Multi-Device, Anonymous PreKey, Lifecycle, Flags"]
    A2["PROTO-APP-02: Application SenderCert, Sealed MRM (GSE), DecryptionErrorReceipt"]
    A3["PROTO-APP-03: Application Upload Tenancy & TrustedEndpointValidator"]
    A4["PROTO-APP-04A: Application Gate"]
    C1["PROTO-CHAT-01: Apps.Chat Drop Redundant Sender IDs, Channel Timers, URL Guard"]
    F1["PROTO-FT-01: Apps.FileTransfer TTL Creds, Cert-to-Peer Binding, PEX/SSRF/RelayOnly"]
    AP2["PROTO-APPS-02A: Apps.* Gate"]
    I1["PROTO-INFRA-01: Infrastructure Framing, GSE, Protos, Endpoints, Clients & SQLite"]
    I2["PROTO-INFRA-02A: Infrastructure Gate"]
    T1["PROTO-INT-01: ApplicationIntegrationTests Harness & Security Tests"]
    T2["PROTO-INT-02A: Integration Tests Gate"]
    S1["PROTO-SIM-01: Simulator Hosts, Facades & Scenarios"]
    S2["PROTO-SIM-02A: Simulator Real-Network & Hygiene Gate"]
    DK["PROTO-DESK-01: Desktop Verification (Likely No-Op) & Full-Solution Gate"]

    Q0 --> D1 --> D2 --> D3 --> A1 --> A2 --> A3 --> A4 --> C1 --> F1 --> AP2 --> I1 --> I2 --> T1 --> T2 --> S1 --> S2 --> DK
```

---

## Layer 0: QMS Risk Register

### Ticket `PROTO-000` — QMS Risk Register Update

- **Allowed Projects/Files to Modify**: `source/RiskRegister.md` **ONLY** (`source/session-flow.md` is already updated). Do **not** modify any C# project.
- **Must Compile & Pass Testing**: N/A (documentation-only ticket); QMS validation script MUST pass.
- **Stop-and-Ask Rule**: If `validate-qms-compliance.ps1` reports a schema/ID conflict, STOP and ask the user.
- **Concrete Changes**:
  1. **`source/RiskRegister.md`** (match the exact numbered markdown list format of items 1–10 in `RiskRegister.md` — including `Cause & Harm`, `Initial Risk`, `Residual Risk`, and `IntendedUse.md`/`UserNeeds.md` links per `source/spec/risk-register-spec.md`):
     - Add **`HAZ-CROSS-RELAY-IDENTITY-CORRELATION`**: Reusing the same `PublicIdentityId` (ACI) across multiple Sovereign Relays allows colluding relay operators to correlate accounts. Risk controls: users may create distinct isolated identities (one `PublicIdentityId` per relay) whenever cross-relay unlinkability is desired; UI/onboarding warns before linking an existing identity to another relay; intra-relay privacy is enforced via Sealed Sender `Version1` + `SenderCertificate`, Groups V2 `UuidCiphertext` + `GroupSendEndorsement`, Sealed MRM, and `BlindedProfileLocator`.
     - Add **`HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK`**: Peer-supplied `source_endpoint`, `relay_endpoint_uri`, or `pipe_endpoint_uri` values can leak recipient IP addresses (even in `RelayOnly` mode) or trigger SSRF. Risk controls: unconditional SSRF blocklist (loopback, link-local `169.254.0.0/16`, non-`https`/`percolator` schemes, private RFC1918 unless dev/LAN mode); auto-fetch restricted strictly to `channel.RelayEndpoint` or relays already linked in the local `IRelayDirectory`; unknown external hosts require explicit user consent before connecting.
- **Acceptance Criteria**:
  - [ ] `source/.gemini/skills/qms-implementation-review-cycle/scripts/validate-qms-compliance.ps1` passes cleanly.

---

## Layer 1: `Percolator.Domain` & `Percolator.Domain.Tests`

### Ticket `PROTO-DOM-01` — Account-ACI `(PublicIdentityId, DeviceId)` Mailboxes & Pre-Keys

- **Dependencies**: `PROTO-000`.
- **Allowed Projects to Modify**: `Percolator.Domain`, `Percolator.Domain.Tests` **ONLY**. Do **not** edit `Application`, `Apps.*`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*` (downstream compile breakage is expected and owned by later tickets).
- **Must Compile & Pass Testing**: `Percolator.Domain` and `Percolator.Domain.Tests` **ONLY** (`dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore`).
- **Stop-and-Ask Rule**: If an unforeseen Domain invariant conflict arises, STOP and ask the user. Follow existing `NUnit` conventions (no boilerplate VO tests).
- **Concrete Changes**:
  1. Add `public readonly record struct RelayDeviceAccountId(PublicIdentityId OwnerIdentityId, DeviceId DeviceId)` in `Percolator.Domain/Delivery/ValueObjects/RelayDeviceAccountId.cs`.
  2. Update `HostedPreKeyRecordId` (`Percolator.Domain/Delivery/Hosting/HostedPreKeyRecordId.cs`), `RelayHostedPreKeyBundle.cs`, `PreKeyBundleState.cs`, and `IRelayPreKeyRepository.cs` to key hosted pre-keys by `(PublicIdentityId OwnerIdentityId, DeviceId DeviceId)`.
  3. Update `RelayMailboxQueue.cs` (`Percolator.Domain/Delivery/Hosting/RelayMailboxQueue.cs`) to key mailbox queues by `RelayDeviceAccountId` (`(OwnerIdentityId, DeviceId)`) while retaining `DeliveryToken` (UAK equivalent) for unauthenticated Sealed Sender authorization and `DrainToken` for authenticated draining.
  4. Migrate all remaining `BlindedRoutingToken`-keyed Domain relay models/ports to `PublicIdentityId` / `RelayDeviceAccountId` (and delete `BlindedRoutingToken.cs` once zero Domain references remain; keep `BlindedProfileLocator` unchanged):
     - `Percolator.Domain/Delivery/Model/MailboxTokenTriad.cs` (`OwnerIdentityId`, `DeviceId`, `DeliveryToken`, `DrainToken`)
     - `Percolator.Domain/Delivery/Model/RelayMailboxBinding.cs` & `RelayRegistration.cs` (add `DeviceId`, default `DeviceId.Primary`)
     - `Percolator.Domain/Delivery/Hosting/PendingMailboxRegistration.cs` (`ApplicantIdentityId`, `DeviceId`)
     - `Percolator.Domain/Delivery/Ports/IRelayDirectory.cs`, `IAuthenticatedMemberRateLimiter.cs`, `ILocalRelayAssociationRepository.cs`, `IPendingMailboxRegistrationRepository.cs`, `IRelayMailboxCapabilityStore.cs`
  5. Update affected tests in `Percolator.Domain.Tests`.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0` with `0` failures.

---

### Ticket `PROTO-DOM-02` — Multi-Device, `GroupSendEndorsement`, Credential, Receipt & Disappearing-Timer Models

- **Dependencies**: `PROTO-DOM-01`.
- **Allowed Projects to Modify**: `Percolator.Domain`, `Percolator.Domain.Tests` **ONLY**. Do **not** edit any downstream project.
- **Must Compile & Pass Testing**: `Percolator.Domain` and `Percolator.Domain.Tests` **ONLY** (`dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore`).
- **Stop-and-Ask Rule**: If any port signature is ambiguous, STOP and ask the user. No naked `byte[]` or `Guid` on Domain ports.
- **Concrete Changes**:
  1. **New Value Objects (`Percolator.Domain/Delivery/ValueObjects/` & `Percolator.Domain/Security/ValueObjects/`)**:
     - `MismatchedDeviceSet(PublicIdentityId TargetIdentityId, IReadOnlyList<DeviceId> MissingDevices, IReadOnlyList<DeviceId> ExtraDevices, IReadOnlyList<DeviceId> StaleDevices)` and `MultiRecipientMismatchedDevices(IReadOnlyList<MismatchedDeviceSet> Entries)`.
     - `DeliveryFlags(bool Ephemeral = false, bool Urgent = true)` with static presets `Standard`, `Background` (`Urgent = false`), and `Ephemeral` (`Ephemeral = true, Urgent = false`).
     - `SenderCertificateBytes` (`[ByteArray]` VO for short-lived relay-signed delivery certificate).
     - `GroupSendEndorsementsResponseBytes`, `GroupSendEndorsementBytes`, and `GroupSendFullTokenBytes` (`[ByteArray]` VOs for Signal `zkgroup` `GroupSendEndorsement` lifecycle).
     - `UploadFormToken` (`[ByteArray]` VO) and `RelayTransferCredential(string Token, DateTimeOffset ExpiresAtUtc)`.
     - `DecryptionErrorReceipt(PublicIdentityId OriginalSenderId, DeviceId OriginalSenderDeviceId, ulong OriginalTimestampUnixMs, byte ContentHint)`.
  2. **Extend `IZkProofEngine` & `IZkGroupVerifier` (`Percolator.Domain/Security/Ports/IZkProofEngine.cs`, `Percolator.Domain/Delivery/Ports/IZkGroupVerifier.cs`)**:
     ```csharp
     // On IZkProofEngine (Client):
     DomainResult<IReadOnlyList<GroupSendEndorsementBytes>> ReceiveGroupSendEndorsements(
         GroupSendEndorsementsResponseBytes response,
         IReadOnlyList<PublicIdentityId> memberIds,
         DateTimeOffset utcNow,
         GroupMasterKey groupMasterKey,
         ServerPublicParamsBytes serverPublicParams);
     DomainResult<GroupSendEndorsementBytes> CombineGroupSendEndorsements(
         IReadOnlyList<GroupSendEndorsementBytes> endorsements);
     DomainResult<GroupSendEndorsementBytes> RemoveGroupSendEndorsement(
         GroupSendEndorsementBytes combined,
         GroupSendEndorsementBytes toRemove);
     DomainResult<GroupSendFullTokenBytes> CreateGroupSendFullToken(
         GroupSendEndorsementBytes endorsement,
         GroupMasterKey groupMasterKey,
         ulong expirationEpochSeconds);
     DomainResult<ulong> GetGroupSendEndorsementsExpiration(GroupSendEndorsementsResponseBytes response);

     // On IZkGroupVerifier (Server):
     ulong GetDefaultGroupSendEndorsementExpiration(DateTimeOffset utcNow);
     DomainResult<GroupSendEndorsementsResponseBytes> IssueGroupSendEndorsements(
         ServerSecretParamsBytes serverSecretParams,
         IReadOnlyList<UuidCiphertextBytes> memberUuidCiphertexts,
         ulong expirationEpochSeconds);
     bool VerifyGroupSendFullToken(
         GroupSendFullTokenBytes fullToken,
         IReadOnlyList<PublicIdentityId> recipientIds,
         DateTimeOffset utcNow,
         ServerSecretParamsBytes serverSecretParams);
     ```
  3. **Channel-Level Disappearing Message Timer**:
     - Add `uint? DisappearingMessageTimerSeconds { get; private set; }` and `SetDisappearingMessageTimer(uint? seconds)` to `DirectChannel.cs` and `GroupChannel.cs`.
  4. **Unit Tests**: Add focused tests in `Percolator.Domain.Tests` for channel disappearing-timer mutation and `MismatchedDeviceSet`.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0` with `0` failures.

---

### Ticket `PROTO-DOM-03A` — Domain Layer Self-Audit Gate

- **Dependencies**: `PROTO-DOM-02`.
- **Allowed Projects to Modify**: `Percolator.Domain`, `Percolator.Domain.Tests` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: `Percolator.Domain` and `Percolator.Domain.Tests` **ONLY**.
- **Self-Audit Checklist**:
  1. `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0` with `0` failures.
  2. Zero naked `byte[]` or `Guid` on any new/modified Domain port or entity.
  3. `git status` shows edits ONLY in `Percolator.Domain`, `Percolator.Domain.Tests`, `RiskRegister.md`, and `session-flow.md`.

---

## Layer 2: `Percolator.Application` & `Percolator.Application.Tests`

### Ticket `PROTO-APP-01` — Multi-Device Delivery, Anonymous Pre-Keys, Flags & Device/Account Lifecycle

- **Dependencies**: `PROTO-DOM-03A`.
- **Allowed Projects to Modify**: `Percolator.Application`, `Percolator.Application.Tests` **ONLY**. Do **not** edit `Domain`, `Apps.*`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain`, `Percolator.Domain.Tests`, `Percolator.Application`, and `Percolator.Application.Tests` (this layer and all layers below it).
- **Stop-and-Ask Rule**: If a missing Domain contract is discovered, STOP and ask the user. Follow `NUnit` + `TestDoubles` fakes (no Moq/NSubstitute).
- **Concrete Changes**:
  1. **Break DI Cycle & Centralize Composition**:
     - Split `HandshakeService` into **`IHandshakeInitiator` / `HandshakeInitiator`** (outbound `InitiateHandshakeAsync`, zero `IAppRouter` dependency) and **`IHandshakeResponder` / `HandshakeResponder`** (inbound `ReceiveInvitationAsync`, injects `IAppRouter`) so the DI graph is a strict DAG.
     - Add canonical `services.AddPercolatorApplication()` (`Percolator.Application/DependencyInjection/ApplicationServiceCollectionExtensions.cs`) registering `AppRouter`, `HandshakeInitiator`, `HandshakeResponder`, `OutboundEgressPipeline`, `InboundIngressPipeline`, `PairwisePayloadSender`, `GroupKeyDistributionService`, and `PeerProfileQueryService` so all hosts (`Desktop`, `Simulator`, `ApplicationIntegrationTests`) share one composition root.
  2. Inject `ILocalDeviceContext` into `HandshakeInitiator.cs` / `HandshakeResponder.cs` and `PeerConnectionService.cs` (line 82) instead of hardcoding `DeviceId.Primary`.
  2. Update `OutboundEgressPipeline` / `PairwisePayloadSender` to fan out 1:1 payloads across `PeerContact.RegisteredDevices` (excluding self `(OwnerId, LocalDeviceId)`), passing `IReadOnlyDictionary<DeviceId, SealedEnvelope>` + `DeliveryFlags`.
  3. Handle `MismatchedDeviceSet` responses: add `MissingDevices` to `PeerContact.RegisteredDevices`, remove `ExtraDevices`, invalidate ratchet sessions for `StaleDevices`, fetch missing device pre-keys via `FetchPreKeyBundleAnonymousAsync`, and retry once.
  4. Add `FetchPreKeyBundleAnonymousAsync(RelayEndpoint, PublicIdentityId targetId, DeviceId? deviceId, DeliveryToken? deliveryToken, GroupSendFullTokenBytes? groupSendToken, CancellationToken)` (accepting either UAK `DeliveryToken` or `GroupSendFullTokenBytes`, zero caller ACI).
  5. Add `DateTimeOffset? ServerTimeUtc` and `bool IsQueueEmpty` signals to `IMailboxStreamSession.cs`.
  6. Add `IRelayAccountManagementClient.cs` (`LinkDeviceAsync`, `UnlinkDeviceAsync`, `ListDevicesAsync`, `DeleteAccountAsync`).
  7. Update `Percolator.Application.Tests` + add 1 focused `MismatchedDeviceSet` retry test.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.

---

### Ticket `PROTO-APP-02` — `SenderCertificate`, Sealed Group MRM (`GroupSendEndorsement`) & Self-Healing Decryption Error Receipts

- **Dependencies**: `PROTO-APP-01`.
- **Allowed Projects to Modify**: `Percolator.Application`, `Percolator.Application.Tests` **ONLY**. Do **not** edit `Domain`, `Apps.*`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain`, `Percolator.Domain.Tests`, `Percolator.Application`, and `Percolator.Application.Tests`.
- **Stop-and-Ask Rule**: Never invent synthetic group-send tokens; use `GroupSendEndorsementBytes` / `GroupSendFullTokenBytes` via `IZkProofEngine`.
- **Concrete Changes**:
  1. **Delivery Certificate Port & Cache (`IRelayDeliveryCertificateClient.cs`, `IDeliveryCertificateStore.cs`)**:
     - Acquire/cache short-lived `SenderCertificateBytes` (24h TTL, refresh when `< 6h` remaining) per `(RelayEndpoint, PublicIdentityId, DeviceId)`.
     - Embed in outbound `SealedWireFraming` `Version1`; verify relay signature (using the **same relay Ed25519 public key already used to verify `GroupChange.server_signature`**), expiration (`utcNow <= expiresAt`), and `cert.IdentityKey == PeerContact.PrimaryPublicKey` in `InboundIngressPipeline` (failing with `SENDER_CERT_INVALID`).
     - Add a bounded in-memory **handshake replay guard** (10,000-entry LRU / 7-day TTL keyed by `(SenderIdentityId, InitiatorEphemeralKey)`, applied when `OneTimePreKeyId == null` last-resort SPK is used; reject duplicates with `HANDSHAKE_REPLAY_DETECTED`).
  2. **Sealed Multi-Recipient Group Delivery (MRM) with `GroupSendEndorsement`**:
     - Remove `DispatchGroupMessage` and `SubscribeGroupStream` from `IAnonymousGroupRelayClient.cs` and `ITransportDispatcher.cs`.
     - Add `GroupSendEndorsementsResponseBytes? GroupSendEndorsements` to `CreateGroup`, `CommitRosterMutation`, and `FetchGroupState` responses, plus `IGroupSendEndorsementStore` to cache per-member `GroupSendEndorsementBytes` + `ExpirationEpochSeconds` per group.
     - Add `SendMultiRecipientMessageAsync(RelayEndpoint endpoint, SenderKeyMessageBytes sharedCiphertext, IReadOnlyList<SealedGroupRecipientHeader> recipients, GroupSendFullTokenBytes groupSendToken, DeliveryFlags flags, CancellationToken ct = default)` — **zero `ChannelId` or `Epoch` on the dispatch request**.
     - In `OutboundEgressPipeline.SendGroupBroadcastAsync`: combine cached `GroupSendEndorsementBytes` for the **unique** recipient ACI set (deduplicated across multi-device entries — never include the same ACI twice!), derive `GroupSendFullTokenBytes` via `IZkProofEngine.CreateGroupSendFullToken`, and dispatch via `SendMultiRecipientMessageAsync`. Route inbound group `SenderKeyMessageBytes` strictly through the normal mailbox drain stream.
  3. **Self-Healing `DecryptionErrorReceipt` (`PLAINTEXT_CONTENT`)**:
     - On Double Ratchet or Sender Key decryption failure for a known active contact, emit `DecryptionErrorReceipt` with `EnvelopeType.PlaintextContent` and `DeliveryFlags.Background`.
     - On receiving `DecryptionErrorReceipt` from an active contact, invalidate stale sender-key/ratchet state and schedule automatic SKDM re-distribution or re-handshake.
  4. **Unit Tests**: Add 1 focused test for `DecryptionErrorReceipt` auto-recovery and 1 focused test confirming `SendMultiRecipientMessageAsync` sends `GroupSendFullTokenBytes` with zero `ChannelId`/`Epoch`.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.

---

### Ticket `PROTO-APP-03` — Authenticated Upload Tenancy & `TrustedEndpointValidator`

- **Dependencies**: `PROTO-APP-02`.
- **Allowed Projects to Modify**: `Percolator.Application`, `Percolator.Application.Tests` **ONLY**. Do **not** edit `Domain`, `Apps.*`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain`, `Percolator.Domain.Tests`, `Percolator.Application`, and `Percolator.Application.Tests`.
- **Concrete Changes**:
  1. Add `IUploadFormClient.cs` (`GetUploadFormAsync(RelayEndpoint, PublicIdentityId, DeviceId, long maxBytes, CancellationToken)`) and require `UploadFormToken` on `IProfileDeliveryClient.UploadProfileAsync` and `IRelayBlobClient.UploadBlobAsync`.
  2. Add `TrustedEndpointValidator` (`Percolator.Application/Security/TrustedEndpointValidator.cs`):
     - `BlockedSsrf`: non-`https`/`percolator` scheme, `localhost`/`127.0.0.0/8`/`::1`, link-local `169.254.0.0/16`/`fe80::/10`, and RFC1918 private IPs unless `allowPrivateLanInDev == true`.
     - `AllowedTrusted`: host+port matches `channelRelayEndpoint` OR any entry in `linkedRelays`.
     - `RequiresUserConsent`: valid public URI not in `linkedRelays` (callers MUST NOT auto-fetch without explicit consent).
  3. Add focused unit tests in `Percolator.Application.Tests` covering SSRF blocking, trusted auto-fetch, and `RequiresUserConsent`.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.

---

### Ticket `PROTO-APP-04A` — Application Layer Self-Audit Gate

- **Dependencies**: `PROTO-APP-03`.
- **Allowed Projects to Modify**: `Percolator.Application`, `Percolator.Application.Tests` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: `Percolator.Domain*` and `Percolator.Application*`.
- **Self-Audit Checklist**:
  1. `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` and `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exit `0` with `0` failures.
  2. `git grep -n "DeviceId\.Primary" -- source/Percolator.Application/` matches ONLY `PrimaryLocalDeviceContext.cs` (and XML doc comments).
  3. `git grep -n "SubscribeGroupStream\|DispatchGroupMessage" -- source/Percolator.Application/` returns **0 matches**.

---

## Layer 3: `Percolator.Apps.Chat`, `Percolator.Apps.FileTransfer` & Unit Tests

### Ticket `PROTO-CHAT-01` — Drop Redundant Sender IDs, Channel Disappearing Timers & Untrusted URL Guard

- **Dependencies**: `PROTO-APP-04A`.
- **Allowed Projects to Modify**: `Percolator.Apps.Chat`, `Percolator.Apps.Chat.Tests` **ONLY**. Do **not** edit `Domain`, `Application`, `Apps.FileTransfer`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.Application*`, `Percolator.Apps.Chat`, and `Percolator.Apps.Chat.Tests` (this layer and all layers below it).
- **Stop-and-Ask Rule**: Follow `NUnit` + `TestDoubles` fakes (no Moq/NSubstitute).
- **Concrete Changes**:
  1. Inject `ILocalDeviceContext` in `ChatService.cs` (lines 550, 630, 659, 734), `ProfileSyncWorkflow.cs` (line 87), and `ChatPayloadHandler.cs` (line 1027), and switch `GroupLifecycleService.cs` from `IHandshakeService` to `IHandshakeInitiator`.
  2. Remove redundant self-asserted sender IDs (`AuthorId`, `RequestedBy`, `ReaderId`, `DelivererId`, `InviterId`, `ResponderId`) from chat wire DTOs; derive sender identity exclusively from authenticated `InboundPayloadContext.SenderIdentityId` in `ChatPayloadHandler.cs`.
  3. Remove per-message `ExpireAfterSeconds` from `ChatMessageDto`; add `ChatPayloadType.ExpirationTimerUpdate = 15` (`Percolator.Apps.Chat/Features/Messaging/ChatPayloadType.cs`) + `ExpirationTimerUpdateDto(ChannelId, uint? TimerSeconds, ulong TimestampUnixMs)` (`IChatService.SetDisappearingTimerAsync`) and `DisappearingTimerSeconds` inside `GroupRosterDocument` (`IGroupLifecycleService.SetGroupDisappearingTimerAsync`). Compute `ExpiresAtUnixMs` from the channel's active timer on send/receipt.
  4. Wire `GroupSendEndorsementsResponse` receipt/caching in `GroupLifecycleService` (on `CreateGroup`, `AcceptGroupInvitation`, `CommitRosterMutation`, `FetchGroupState`) via `IZkProofEngine.ReceiveGroupSendEndorsements` + `IGroupSendEndorsementStore`.
  5. Validate `ProfileCapabilityDto.SourceEndpoint` and `BlobReference.RelayEndpointUri` via `TrustedEndpointValidator.Validate(...)` in `ChatPayloadHandler.cs` (`BlockedSsrf` → drop + warn; `RequiresUserConsent` → store without auto-fetch).
  6. Update `Percolator.Apps.Chat.Tests` + add focused tests for authenticated sender enforcement, channel-level disappearing timers, and untrusted URL auto-fetch blocking.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore` exits `0`.

---

### Ticket `PROTO-FT-01` — FileTransfer TTL Credentials, Cert-to-Peer Binding & PEX/SSRF/`RelayOnly` Hardening

- **Dependencies**: `PROTO-CHAT-01`.
- **Allowed Projects to Modify**: `Percolator.Apps.FileTransfer`, `Percolator.Apps.FileTransfer.Tests` **ONLY**. Do **not** edit `Domain`, `Application`, `Apps.Chat`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.Application*`, `Percolator.Apps.Chat*`, `Percolator.Apps.FileTransfer`, and `Percolator.Apps.FileTransfer.Tests`.
- **Concrete Changes**:
  1. Add `IRelayTransferCredentialClient.cs` (`Percolator.Apps.FileTransfer/Ports/`) and acquire short-lived `RelayTransferCredential` before `SwarmAnnounce` / `OpenPipe`.
  2. Replace the flat allowed-cert set in `TransferSession` / `TransferSessionRuntime` with `Dictionary<CertificateSha256, PublicIdentityId>` populated from E2EE `FileTransferOfferPayload` / `AcceptPayload` / `PeerJoinPayload`. Pass the socket's authenticated `CertificateSha256` into `TransferSessionCoordinator.AuthenticateHandshakeAsync` (`TransferSessionCoordinator.cs:49`) and reject with `HANDSHAKE_CERT_PEER_MISMATCH` unless `certToPeerMap.TryGetValue(authenticatedCertSha256, out var owner) && owner == handshake.SenderPeerId`. Ensure Group V2 eviction disconnects both WebRTC and `TransferPipe` streams for revoked certs.
  3. Reject loopback (`127.0.0.0/8`, `::1`), link-local (`169.254.0.0/16`, `fe80::/10`), and non-IP hostnames on inbound `DirectEndpointCandidate` and `PexPeersFrame` entries unless explicit LAN mode is enabled; suppress all direct/PEX emission and dialing when `TransferRoutingPreference.RelayOnly` is set.
  4. Validate `ManifestBlobDescriptor.RelayEndpointUri`, `RelayRendezvousDescriptor.EndpointUri`, and `FileTransferIceSignalPayload.PipeEndpointUri` via `TrustedEndpointValidator.Validate(...)` (`BlockedSsrf` → reject; `RequiresUserConsent` → refuse auto-connect without explicit approval).
  5. Update `Percolator.Apps.FileTransfer.Tests` + add focused tests for spoofed `SenderPeerId`, loopback/link-local PEX + `RelayOnly` suppression, and untrusted `pipe_endpoint_uri` rejection.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Apps.FileTransfer.Tests/Percolator.Apps.FileTransfer.Tests.csproj --no-restore` exits `0`.

---

### Ticket `PROTO-APPS-02A` — Apps Layer Self-Audit Gate

- **Dependencies**: `PROTO-FT-01`.
- **Allowed Projects to Modify**: `Percolator.Apps.Chat*`, `Percolator.Apps.FileTransfer*` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.Application*`, `Percolator.Apps.Chat*`, `Percolator.Apps.FileTransfer*`.
- **Self-Audit Checklist**:
  1. All 4 test projects (`Domain.Tests`, `Application.Tests`, `Apps.Chat.Tests`, `Apps.FileTransfer.Tests`) exit `0` with `0` failures.
  2. `git grep -n "DeviceId\.Primary" -- source/Percolator.Apps.Chat/` returns **0 matches**.

---

## Layer 4: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, `Percolator.Domain.IntegrationTests`

### Ticket `PROTO-INFRA-01` — Framing, `Signal.Interop` GSE, Protos, Relay Endpoints, Clients & SQLite

- **Dependencies**: `PROTO-APPS-02A` (and vendored `source/vendor/Signal.Interop` with `GroupSendEndorsement` exports — already Release-built, tested 41/41, and copied).
- **Allowed Projects to Modify**: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, `Percolator.Domain.IntegrationTests` **ONLY**. Do **not** edit `Domain`, `Application`, `Apps.*`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.Application*`, `Percolator.Apps.*`, `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, and `Percolator.Domain.IntegrationTests` (this layer and all layers below it).
- **Zero DLL Reflection & Hard-Break Rules**: Never reflect on `Signal.Interop.dll`. Use these exact vendored `SignalCrypto` signatures (`source/vendor/Signal.Interop/readme.md`):
  ```csharp
  ulong SignalCrypto.GroupSendEndorsementDefaultExpiration(ulong currentTimeEpochSeconds)
  byte[] SignalCrypto.IssueGroupSendEndorsements(ServerSecretParamsSafeHandle serverSecretParams, ReadOnlySpan<byte> memberUuidCiphertextsConcat65, ulong expirationEpochSeconds, ReadOnlySpan<byte> randomness32)
  ulong SignalCrypto.GetGroupSendEndorsementsResponseExpiration(ReadOnlySpan<byte> responseBytes)
  byte[][] SignalCrypto.ReceiveGroupSendEndorsements(ReadOnlySpan<byte> responseBytes, ReadOnlySpan<byte> memberAciBytesConcat16, ulong nowEpochSeconds, GroupSecretParamsSafeHandle groupSecretParams, ServerPublicParamsSafeHandle serverPublicParams)
  byte[] SignalCrypto.CombineGroupSendEndorsements(IReadOnlyList<byte[]> endorsements)
  byte[] SignalCrypto.RemoveGroupSendEndorsement(ReadOnlySpan<byte> combinedEndorsementBytes, ReadOnlySpan<byte> endorsementToRemoveBytes)
  byte[] SignalCrypto.CreateGroupSendFullToken(ReadOnlySpan<byte> endorsementBytes, GroupSecretParamsSafeHandle groupSecretParams, ulong expirationEpochSeconds)
  bool SignalCrypto.VerifyGroupSendFullToken(ReadOnlySpan<byte> fullTokenBytes, ReadOnlySpan<byte> recipientAciBytesConcat16, ulong nowEpochSeconds, ServerSecretParamsSafeHandle serverSecretParams)
  ```
  Update EF Core entities and `PercolatorDbContext.OnModelCreating` cleanly using `IDbContextFactory<PercolatorDbContext>` (adhering to `repository.spec.md`) — **zero EF migrations**. `BlindedRoutingToken` is retired on `AuthenticatedRelayService`/`UnauthenticatedDeliveryService` (replaced by `owner_identity_id` + `device_id`); `BlindedProfileLocator` is kept unchanged.
- **Stateless Token Signing Formats (No Extra DB Tables)**:
  - `SenderCertificateProto` (24h TTL): Relay signs `"Percolator.SenderCertificate" || sender_identity_id(16) || sender_device_id(be32) || sender_identity_key(32) || expires_at_unix_seconds(be64)` with relay Ed25519 key.
  - `UploadFormToken` (15m TTL): Relay signs `"Percolator.UploadForm" || token_id(16) || max_bytes(be64) || expires_at_unix_seconds(be64)` with relay Ed25519 key; reject invalid/expired/oversize with `UPLOAD_TOKEN_INVALID`.
  - `RelayTransferCredential` (15m TTL): Relay signs `"Percolator.TransferCredential" || token_id(16) || expires_at_unix_seconds(be64)` with relay Ed25519 key; reject invalid/expired with `TRANSFER_CREDENTIAL_INVALID`.
- **Concrete Changes**:
  1. **`ZkgroupCryptographyService.cs`**: Implement the new `IZkProofEngine` & `IZkGroupVerifier` `GroupSendEndorsement` methods delegating directly to the 8 `SignalCrypto.*GroupSend*` methods above.
  2. **`SealedWireFraming.cs`**:
     - **Delete `EncodeGroupBroadcast` and `VersionGroupBroadcast = 0x02` completely**.
     - Embed relay-signed `SenderCertificateProto` inside `Version1` `c2` and verify signature + expiration on decode (failing with `SENDER_CERT_INVALID`).
     - Add `EncodeMultiRecipientHeader` / `DecodeMultiRecipientHeader` for Sealed MRM.
  3. **Protobuf Contracts (`Percolator.Infrastructure/Protos/`, Exact Next Free Field Numbers Post-PQXDH)**:
     - `authenticated_relay.proto`:
       - Replace `routing_token` with `bytes owner_identity_id` + `uint32 device_id` on `RegisterMailboxRequest`, `AuthResponseProto`, `PublishPreKeyBundleRequest` (keep PQXDH fields `9`/`10`), `GetPreKeyStatusRequest`, `FetchPreKeyBundleRequestProto`, `SendInitialHandshakeRequestProto`, `IssueAuthCredentialRequest`.
       - Add RPCs: `GetDeliveryCertificate`, `GetUploadForm`, `GetTransferRelayCredential`, `LinkDevice`, `UnlinkDevice`, `ListDevices`, `DeleteAccount`.
       - `MailboxStreamServerMessage`: add `bool queue_empty = 4;` and `uint64 server_time_epoch_millis = 5;`.
       - `QueuedSealedEnvelopeProto`: add `uint32 envelope_type = 4;` (`1 = UNIDENTIFIED_SENDER`, `2 = PLAINTEXT_CONTENT`), `bool ephemeral = 5;`, `bool urgent = 6;`.
     - `unauthenticated_delivery.proto`:
       - `EnqueueMailboxRequestProto`: `(bytes target_identity_id = 1; bytes delivery_token = 2; bool ephemeral = 4; bool urgent = 5; uint32 envelope_type = 6; map<uint32, SealedEnvelopeProto> device_envelopes = 7;)` returning `MismatchedDevicesProto` (`missing_devices`, `extra_devices`, `stale_devices`).
       - Add `SendMultiRecipientMessage(SendMultiRecipientMessageRequest)` (`bytes shared_ciphertext = 1; bool ephemeral = 2; bool urgent = 3; bytes group_send_token = 4; repeated MultiRecipientEntryProto recipients = 5;` where `MultiRecipientEntryProto` has `bytes target_identity_id = 1; uint32 target_device_id = 2; bytes sealed_header = 3;`) — **zero `conversation_id` or `epoch`**; deduplicate `target_identity_id` across multi-device entries before calling `VerifyGroupSendFullToken` (otherwise Ristretto points sum twice and verification fails!) and reject invalid token with `GROUP_SEND_TOKEN_INVALID`.
       - Add `FetchPreKeyBundleAnonymous` (`bytes target_identity_id = 1; uint32 device_id = 2; oneof auth { bytes delivery_token = 3; bytes group_send_token = 4; }`).
       - `ProfileUploadRequestProto`: add `bytes upload_token = 7;`. `BlindBlobChunkProto`: add `bytes upload_token = 5;` (required on first chunk).
     - `anonymous_group.proto`:
       - **Delete `SubscribeGroupStream`, `GroupStreamClientMessage`, `GroupStreamServerMessage`, `GroupBroadcastEnvelope`, `EpochMutationNotification`, `DispatchGroupMessage`, `DispatchGroupMessageRequest`, `DispatchGroupMessageResponse`**.
       - Add `bytes group_send_endorsements_response` (`= 3` on `CreateGroupResponse`, `= 5` on `CommitRosterMutationResponse`, `= 4` on `FetchGroupStateResponse`).
     - `chat.proto` & `group_wire.proto`:
       - Remove redundant sender-ID fields (`author_id`, `requested_by`, `reader_id`, `deliverer_id`, `inviter_id`, `responder_id`) from `chat.proto`; replace `ChatMessageProto.expire_after_seconds` with `ExpirationTimerUpdateProto` (`bytes channel_id = 1; optional uint32 timer_seconds = 2; uint64 timestamp_unix_ms = 3;`); add `optional uint32 disappearing_timer_seconds = 3;` to `GroupRosterDocument`.
     - `file_transfer_tracker.proto`:
       - `SwarmAnnounceRequestProto`: add `string relay_transfer_credential = 4;`. `PipeChunkProto`: add `string relay_transfer_credential = 3;` (validated on first chunk).
  4. **Endpoints, gRPC Clients, `TransportDispatcher`, DI & SQLite**:
     - Update `AuthenticatedRelayEndpoint.cs`, `UnauthenticatedDeliveryEndpoint.cs`, `AnonymousGroupRelayEndpoint.cs`, `ExchangeSwarmTrackerEndpoint.cs`, `TransferPipeEndpoint.cs`, `ProtobufPayloadSerializer.cs`, `ProtobufSessionWirePacker.cs`, `TransportDispatcher.cs`, `PreKeyBundleProviderAdapter.cs`, and EF Core entities (`IDbContextFactory`).
     - Implement `GrpcRelayDeliveryCertificateClient`, `GrpcUploadFormClient`, `GrpcRelayTransferCredentialClient`, `GrpcRelayAccountManagementClient`, `SqliteGroupSendEndorsementStore`; register client services in `InfrastructureServiceCollectionExtensions.cs` (and `BaselineStage2HostFactory.cs` if applicable).
     - Add canonical **`services.AddPercolatorRelayServer(...)`** (`Percolator.Infrastructure/DependencyInjection/RelayServerServiceCollectionExtensions.cs`) registering `ZkgroupCryptographyService`, `RelayServerSecretParamsProvider`, `RelayAciIdentityKeyPinStore`, `SqliteRelayProfileRepository`, `SqliteRelayLedgerRepository`, and all 5 gRPC relay endpoints so `SimulatedRelayHost`, `TestRelayServer`, and any future standalone `Percolator.RelayServer` share one composition root.
  5. **Tests**: Update `Percolator.Infrastructure.Tests` and `Percolator.Domain.IntegrationTests`; add focused tests for `SenderCertificate`, real `Signal.Interop` `GroupSendEndorsement` round-trip in `ZkgroupCryptographyServiceTests`, `SendMultiRecipientMessage`, upload/tracker token rejection, and `MismatchedDevices`.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Apps.FileTransfer.Tests/Percolator.Apps.FileTransfer.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Infrastructure.Tests/Percolator.Infrastructure.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Domain.IntegrationTests/Percolator.Domain.IntegrationTests.csproj --no-restore` exits `0`.

---

### Ticket `PROTO-INFRA-02A` — Infrastructure Layer Self-Audit Gate

- **Dependencies**: `PROTO-INFRA-01`.
- **Allowed Projects to Modify**: `Percolator.Infrastructure*`, `Percolator.Domain.IntegrationTests` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: All Domain, Application, Apps.*, Infrastructure, and Domain.IntegrationTests projects.
- **Self-Audit Checklist**:
  1. `git grep -n "VersionGroupBroadcast\|EncodeGroupBroadcast\|SubscribeGroupStream\|DispatchGroupMessageRequest" -- source/Percolator.Infrastructure/` returns **0 matches**.
  2. `git grep -n "private readonly PercolatorDbContext" -- source/Percolator.Infrastructure/Persistence/Repositories/` returns **0 matches**.
  3. All 6 test projects from `PROTO-INFRA-01` exit `0` with `0` failures.

---

## Layer 5: `Percolator.ApplicationIntegrationTests`

### Ticket `PROTO-INT-01` — Integration Harness Migration & Security Regression Suite

- **Dependencies**: `PROTO-INFRA-02A`.
- **Allowed Projects to Modify**: `Percolator.ApplicationIntegrationTests` **ONLY**. Do **not** edit `Domain`, `Application`, `Apps.*`, `Infrastructure`, `Simulator`, or `Desktop*` without stopping to ask.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.Application*`, `Percolator.Apps.*`, `Percolator.Infrastructure*`, `Percolator.Domain.IntegrationTests`, and `Percolator.ApplicationIntegrationTests`.
- **Coverage Policy**: Preserve and modernize all existing integration tests; do not retire or skip existing coverage.
- **Concrete Changes**:
  1. Update `Harness/TestRelayServer.cs` (delegating to `AddPercolatorRelayServer(...)`) and `Harness/TestPersonaNode.cs` (deleting `DeferredAppRouter` and delegating to `AddPercolatorApplication()`) for `(PublicIdentityId, DeviceId)` Account-ACI, `SenderCertificate`, `UploadFormToken`, `RelayTransferCredential`, and Sealed MRM with `GroupSendEndorsement`.
  2. Add 6 focused end-to-end security regression tests:
     - **Sealed Group Privacy**: Assert relay mailbox queue bytes after a group message contain zero plaintext `sender_id`, `sender_public_key`, or `conversation_id`, and `SendMultiRecipientMessage` rejects invalid/tampered `GroupSendFullToken`s.
     - **DoS Protection**: Assert unauthenticated `UploadProfile`, `UploadBlindBlob`, `SwarmAnnounce`, and `OpenPipe` calls without valid TTL tokens are rejected.
     - **Multi-Device Reconciliation**: Link a secondary `DeviceId(2)` on Bob; assert Alice's send receives `MismatchedDevices`, fetches device 2's pre-key via `FetchPreKeyBundleAnonymous`, and delivers to both devices.
     - **PEX / `RelayOnly` & Untrusted URL Guard**: Assert loopback/link-local `PexPeersFrame` / `DirectEndpointCandidate` entries are rejected, `RelayOnly` emits/dials zero direct candidates, and unknown external `source_endpoint` / `relay_endpoint_uri` values are not auto-fetched.
     - **FileTransfer Cert-to-`SenderPeerId` Binding**: Assert a group member presenting their own valid ephemeral cert while spoofing another member's `SenderPeerId` in `HandshakeFrame` is rejected.
     - **Self-Healing & Lifecycle**: Assert a corrupted ratchet/sender-key state emits `PLAINTEXT_CONTENT` `DecryptionErrorReceipt` and auto-recovers; assert `ephemeral = true` drops when offline; assert `UnlinkDevice` / `DeleteAccount` purge relay queues and pre-keys; assert channel-level disappearing timer expires subsequent messages.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.ApplicationIntegrationTests/Percolator.ApplicationIntegrationTests.csproj --no-restore --verbosity minimal` exits `0` with `0` failures (pre-existing Windows skips like `PeerGrpcTofuRoundTripTests` allowed; zero new skips).

---

### Ticket `PROTO-INT-02A` — Integration Tests Self-Audit Gate

- **Dependencies**: `PROTO-INT-01`.
- **Allowed Projects to Modify**: `Percolator.ApplicationIntegrationTests` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: All Domain, Application, Apps.*, Infrastructure, Domain.IntegrationTests, and ApplicationIntegrationTests projects.
- **Self-Audit Checklist**:
  1. `dotnet test source/Percolator.ApplicationIntegrationTests/Percolator.ApplicationIntegrationTests.csproj --no-restore --verbosity minimal` exits `0` with `0` failures.

---

## Layer 6: `Percolator.Simulator` & `Percolator.Simulator.Tests`

### Ticket `PROTO-SIM-01` — Simulator Hosts, Facades & Scenario Updates

- **Dependencies**: `PROTO-INT-02A`.
- **Allowed Projects to Modify**: `Percolator.Simulator`, `Percolator.Simulator.Tests` **ONLY**. Do **not** edit `Domain`, `Application`, `Apps.*`, `Infrastructure`, `ApplicationIntegrationTests`, or `Desktop*` without stopping to ask.
- **Must Compile & Pass Testing**: `Percolator.Simulator`, `Percolator.Simulator.Tests`, and all lower layers (`Domain*`, `Application*`, `Apps.*`, `Infrastructure*`, `ApplicationIntegrationTests`).
- **Minimal Tests Policy**: Do **not** write mock-heavy unit tests for `PersonaNodeFacade` or ViewModels; verify via real-network headless scenarios.
- **Concrete Changes**:
  1. Update `SimulatedRelayHost.cs` (delegating to `AddPercolatorRelayServer(...)`), `SimulatedPersonaHost.cs` (deleting `DeferredAppRouter` and delegating to `AddPercolatorApplication()`), `PersonaNodeFacade.cs`, `ExchangeNodeFacade.cs`, and Exchange Inspector read models for `(PublicIdentityId, DeviceId)` mailboxes, `SenderCertificate`, `UploadFormToken`, `RelayTransferCredential`, and Sealed MRM with `GroupSendEndorsement`.
  2. Update `ScenarioRunnerService.cs` (`SendDisappearingMessageStep`) and `Scenarios/04-rich-chat-and-virtual-clock.json` to use channel-level `SetDisappearingTimerAsync`.
  3. Preserve all `SIM-015A` zero-peeking invariants.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Simulator.Tests/Percolator.Simulator.Tests.csproj --no-restore` exits `0` with `0` failures.

---

### Ticket `PROTO-SIM-02A` — Simulator Real-Network & Zero-Peeking Gate

- **Dependencies**: `PROTO-SIM-01`.
- **Allowed Projects to Modify**: `Percolator.Simulator`, `Percolator.Simulator.Tests` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: `Percolator.Simulator*` and all lower layers + all 6 headless scenarios.
- **Self-Audit Checklist**:
  1. Run all 6 headless scenarios on Windows over real localhost TLS 1.3 gRPC (`--framework net10.0-windows10.0.19041.0`) — confirm 100% pass:
     ```powershell
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/02-relayed-stealth-and-chat.json
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/03-prekey-depletion.json
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/04-rich-chat-and-virtual-clock.json
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/05-advanced-chat-and-profiles.json
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/06-group-chat-and-epochs.json
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/08-swarm-file-transfer.json
     ```
  2. Zero-peeking greps (`WorldState`, `_worldState`, `CreateScope(` in `Scenarios/`/`*Inspector/`, `// Passed`, `DeterministicForDirect`) all return **0 matches**.

---

## Layer 7: `Percolator.Desktop` & Full-Solution Gate

### Ticket `PROTO-DESK-01` — Desktop Verification (Likely No-Op) & Full-Solution Gate

- **Dependencies**: `PROTO-SIM-02A`.
- **Allowed Projects to Modify**: `Percolator.Desktop`, `Percolator.Desktop.Tests` (only if broken by upstream signature changes; otherwise no-op).
- **Must Compile & Pass Testing**: **Entire solution** (`source/Percolator.sln`) + QMS compliance script.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.sln --no-restore --verbosity minimal` exits `0` with `0` failed tests across all projects.
  - [ ] `source/.gemini/skills/qms-implementation-review-cycle/scripts/validate-qms-compliance.ps1` passes cleanly.
  - [ ] `git status` confirms zero 0-byte, `.new`, `.bak`, or stray files.
