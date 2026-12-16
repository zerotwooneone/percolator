# Percolator Protocol Security & Signal-Parity Remediation Plan (`PROTO-000` through `PROTO-DESK-01`)

**Prerequisite**: Start from a 100% green solution (`dotnet test source/Percolator.sln --no-restore` exits `0`).
**Testing Policy (`source/unit-testing.md`)**: Write minimal, high-value, non-brittle unit tests targeting **only** pure domain invariants, boundaries (consolidated with NUnit `[TestCase]`), state transitions, and virtualized TTLs (`FakeDateTimeProvider`). **Never** test constructors, record equality, or internal mock wiring (`Verify`); rely on existing integration tests, `PROTO-INT-01`, and Simulator scenarios for end-to-end gRPC/crypto/multi-device coverage.

## Locked Architectural Decisions (Zero Ambiguity)

1. **Identity-Key Model (Shared Account `IK`, Signal Exact)**: One Curve25519 / XEd25519 account `IdentityKey` (`IK`) is shared across all devices `(ACI, DeviceId)` of an account (matching `Signal-Server` `AccountPreKeyBundles`). Each device (`DeviceId` `1..127`, `PeerContact.MaxRegisteredDevicesPerPeer = 32`) has its own `SPK`, `PQSPK`, `OPK`/`PQOPK` pools, and 14-bit `RegistrationId` (`1..16383`), all signed by the shared account `IK`. Safety numbers / TOFU trust are per-account.
2. **XEd25519 Key Convention (Not a Bug)**: In `Signal.Interop` (`libsignal_core::curve`), `Ed25519Sign`/`Ed25519Verify` implement **Signal XEd25519 (XEdDSA)** directly over 32-byte Curve25519 keys. Using the same 32-byte Curve25519 `IK` for both X25519 DH and XEd25519 signing is intentional, authentic Signal Protocol behavior.
3. **Relay Signing-Key Trust Model**: Each Sovereign Relay persists one Curve25519/XEd25519 `RelaySigningKeyPair`; clients pin `RelaySigningPublicKey` in `RelayDirectoryEntry` when linking the relay (same ceremony as `CertificatePin`). Recipients verify `ServerCertificate` → `SenderCertificate` and `GroupChange.server_signature` against the channel's pinned `RelaySigningPublicKey` (no single global hardcoded trust root).
4. **Single-Relay Scoped Topology (Zero Federation)**: Every Group V2 and every 1:1 `DirectChannel` lives on **one** Sovereign Relay (`channel.RelayEndpoint`); all group members must have mailboxes on that relay. `GroupSendEndorsements` issued by R1 are always verified by R1 on `SendMultiRecipientMessage`.
5. **Device Anti-Injection Authority**: Solved by Decision #1 — a malicious relay cannot inject a fake device in `MismatchedDevices` because every device's `SPK`/`PQSPK` must verify under the account's already-pinned `IK`. Linking a new device requires a short-lived single-use provisioning code issued by an already-authenticated primary device (`GetDeviceProvisioningCode` → `LinkDevice`, matching Signal's `/v1/devices/provisioning/code`).
6. **Migration / Compatibility Policy**: Explicit **pre-release hard break** (zero production users; delete/recreate dev vaults and relay DBs; zero EF migrations). `SYS-VAULT-UPGRADE-DATA-PRESERVATION` applies post-1.0.
7. **Multi-Device Scope**: This epic implements **multi-device transport & account plumbing only** (per-device mailboxes, `map<device_id, SealedEnvelope>`, `MismatchedDevices` with `RegistrationId`, `GetDeviceProvisioningCode`/`LinkDevice`/`UnlinkDevice`/`ListDevices`). Full `SYS-MULTI-DEVICE-SYNC` (`SendSyncMessage`, history transfer, contact-trust sync, QR provisioning UI) is a separate future epic.
8. **Authentic `libsignal` Sealed Sender v1 (`0x11`) & v2 MRM (`0x23`/`0x22`) (`SYS-AUTHENTIC-CRYPTO-PROVENANCE`)**: Already exported and vendored in `source/vendor/Signal.Interop/` (`CreateServerCertificate`, `CreateSenderCertificate`, `SealedSenderEncryptV1`, `SealedSenderMultiRecipientEncrypt`, `SealedSenderParseAndSliceMrm`, `SealedSenderDecrypt` — see `source/vendor/Signal.Interop/readme.md`). Delete Percolator's bespoke `SealedWireFraming` completely and delegate 100% to `SignalCrypto`.
9. **Signal-Exact `DeliveryToken` (16-Byte UAK) vs `DrainToken` (32-Byte Auth Password)**: `DeliveryToken` is narrowed to Signal's exact **16-byte** Unidentified Access Key derived from the recipient's 32-byte `ProfileKey` via `AES-256-GCM(key = ProfileKey, nonce = 0^12, plaintext = 0^16)[0..16]` (**account-wide** across all of the recipient's devices on that relay); it authorizes unauthenticated 1:1 `EnqueueMailbox` and `FetchPreKeyBundleAnonymous`. `GroupSendFullToken` authorizes `SendMultiRecipientMessage` and group-member `FetchPreKeyBundleAnonymous`. `DrainToken` is a separate **32-byte** random per-device bearer credential (Signal's account auth password analogue).
10. **Relay Account Authentication (Signal TLS Bearer Auth)**: All authenticated RPCs on `AuthenticatedRelayService` (including mailbox streams, `PublishPreKeyBundle`, `GetDeliveryCertificate`, `GetUploadForm`, `GetTransferRelayCredential`, `GetDeviceProvisioningCode`, `UnlinkDevice`, `ListDevices`, `IssueAuthCredential`) authenticate via per-device `(owner_identity_id, device_id, drain_token)` over TLS validated in constant time (no custom stream HMAC challenge-response). The **only** Sovereign-Relay addition (replacing Signal's SMS/phone-number OTP) is an account-`IK` XEd25519 proof-of-possession on first-time `RegisterMailbox` (and `DeleteAccount`) to prove ownership of the `ACI`'s `IdentityKey`.

```mermaid
flowchart TD
    Q0["PROTO-000: QMS RiskRegister & SystemRequirements (DONE)"]
    D1["PROTO-DOM-01: Domain ACI/DeviceId Mailboxes, 16B UAK & PreKeys"]
    D2["PROTO-DOM-02: Domain & PluginSdk VOs, GSE Ports, Timers, TrustedEndpointValidator & IProfileDeliveryClient"]
    D3["PROTO-DOM-03A: Domain Gate"]
    A1["PROTO-APP-01: Application Handshake Split, Multi-Device Fan-Out, MismatchedDevices, Lifecycle"]
    A2A["PROTO-APP-02A: Receipt Emission, Rate-Limiter & Cleanup"]
    A2B["PROTO-APP-02B: Inbound DecryptionErrorReceipt Recovery (SKDM & Re-Handshake)"]
    A3["PROTO-APP-03: Application Upload Tenancy"]
    A4["PROTO-APP-04A: Application Gate"]
    C1A["PROTO-CHAT-01A: Apps.Chat Compile Repair, Routing Migration & Wire DTO Sender-ID Cleanup"]
    C1B["PROTO-CHAT-01B: Apps.Chat 1:1 & Group Disappearing Timers"]
    C1C["PROTO-CHAT-01C: Apps.Chat GSE Ingestion & TrustedEndpointValidator URL Guard"]
    F1["PROTO-FT-01: Apps.FileTransfer TTL Creds, Cert-to-Peer Binding, PEX/SSRF/RelayOnly"]
    AP2["PROTO-APPS-02A: Apps.* Gate"]
    I1A["PROTO-INFRA-01A: Infrastructure Native Signal.Interop SealedSender/GSE & Protos"]
    I1B["PROTO-INFRA-01B: Infrastructure Relay Endpoints, Ephemeral Stores & AddPercolatorRelayServer"]
    I1C["PROTO-INFRA-01C: Infrastructure gRPC Clients, TransportDispatcher MRM, SQLite & Tests"]
    I2["PROTO-INFRA-02A: Infrastructure Gate"]
    T1["PROTO-INT-01: ApplicationIntegrationTests Harness & Security Regression Suite"]
    T2["PROTO-INT-02A: Integration Tests Gate"]
    S1["PROTO-SIM-01: Simulator Hosts, Facades & Scenarios"]
    S2["PROTO-SIM-02A: Simulator Real-Network & Hygiene Gate"]
    DK["PROTO-DESK-01: Desktop Verification (Likely No-Op) & Full-Solution Gate"]

    Q0 --> D1 --> D2 --> D3 --> A1 --> A2A --> A2B --> A3 --> A4 --> C1A --> C1B --> C1C --> F1 --> AP2 --> I1A --> I1B --> I1C --> I2 --> T1 --> T2 --> S1 --> S2 --> DK
```

---

## Layer 0: QMS Prerequisite

### Ticket `PROTO-000` — QMS Risk Register & System Requirements Update

- **Allowed Files to Modify**: `source/RiskRegister.md`, `source/SystemRequirements.md` **ONLY**. Do **not** modify any C# project.
- **Must Compile & Pass Testing**: N/A (documentation-only); `validate-qms-compliance.ps1` MUST pass.
- **Stop-and-Ask Rule**: Per `source/spec/risk-register-spec.md`, present proposed `Initial Risk` / `Residual Risk` scores to the user for approval before finalizing `RiskRegister.md`, and keep control mechanisms in `SystemRequirements.md` (not inside hazard definitions).
- **Concrete Changes**:
  1. **`source/RiskRegister.md`**: Add hazard entries (matching exact format of items 1–10) for:
     - **`HAZ-CROSS-RELAY-IDENTITY-CORRELATION`**: Reusing the same `PublicIdentityId` across multiple colluding Sovereign Relays links accounts across relays.
     - **`HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK`**: Peer-supplied `source_endpoint`, `relay_endpoint_uri`, or `pipe_endpoint_uri` values leak recipient IP addresses or trigger SSRF.
  2. **`source/SystemRequirements.md`**: Add corresponding risk-control requirements (`SYS-*`):
     - User-controlled isolated identity-per-relay guidance + onboarding warning before linking an existing identity to an additional relay.
     - Unconditional SSRF blocklist + trusted-relay auto-fetch restriction (explicit user consent required for unknown external hosts, including FileTransfer `RelayOnly` mode).
     - Note that `SYS-VAULT-UPGRADE-DATA-PRESERVATION` applies post-1.0 (pre-release hard cutover).
- **Acceptance Criteria**:
  - [ ] `source/.gemini/skills/qms-implementation-review-cycle/scripts/validate-qms-compliance.ps1` passes cleanly.

---

## Layer 1: `Percolator.Domain`, `Percolator.PluginSdk` *(from `PROTO-DOM-02` onward)* & `Percolator.Domain.Tests`

### Ticket `PROTO-DOM-01` — Account-ACI `(PublicIdentityId, DeviceId)` Mailboxes, 16-Byte Signal UAK & Pre-Keys

- **Dependencies**: `PROTO-000` *(completed)*.
- **Allowed Projects to Modify**: `Percolator.Domain`, `Percolator.Domain.Tests` **ONLY**. Do **not** edit `PluginSdk`, `Application`, `Apps.*`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*` (downstream compile breakage — including `PeerMailboxRoutingCapability` in `PluginSdk` — is expected and fixed in `PROTO-DOM-02`).
- **Must Compile & Pass Testing**: `Percolator.Domain` and `Percolator.Domain.Tests` **ONLY** (`dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore`).
- **Zero Primitive Obsession & Constant-Time Equality**: Zero naked `byte[]`, `Guid`, or `string` IDs on Domain ports/records. `[ByteArray]` source-generated types already emit `CryptographicOperations.FixedTimeEquals` in `Equals` — use `Equals` directly for `DeliveryToken` and `DrainToken` (do not hand-roll equality loops).
- **Concrete Changes**:
  1. **New Value Objects (Exact File Placement & Validation)**:
     - `Percolator.Domain/Delivery/ValueObjects/RelayDeviceAccountId.cs`: `public readonly record struct RelayDeviceAccountId(PublicIdentityId OwnerIdentityId, DeviceId DeviceId)`.
     - `Percolator.Domain/Identities/ValueObjects/RegistrationId.cs`: `public readonly record struct RegistrationId(uint Value)` matching `DeviceId.cs` (`public bool IsValid => Value is >= 1 and <= 16383;` + `public static RegistrationId GenerateRandom()` returning a CSPRNG value in `1..16383`).
     - `Percolator.Domain/Delivery/ValueObjects/DrainToken.cs`: `[ByteArray(length: 32)]`, implementing `ISensitiveSecret` and `IDisposable` with `CryptographicOperations.ZeroMemory` (same zeroization pattern as `DeliveryToken`), plus `public static DrainToken GenerateRandom()`.
     - `Percolator.Domain/Delivery/ValueObjects/MismatchedDeviceSet.cs`: `public sealed record MismatchedDeviceSet(PublicIdentityId TargetIdentityId, IReadOnlyList<DeviceId> MissingDevices, IReadOnlyList<DeviceId> ExtraDevices, IReadOnlyList<DeviceId> StaleDevices)` (placed here in `PROTO-DOM-01` so `RelayMailboxQueue` has its final atomic multi-device enqueue API in one pass).
  2. **Signal-Exact 16-Byte `DeliveryToken` (UAK) & Embedded KATs**:
     - Narrow `DeliveryToken` to `[ByteArray(length: 16)]` (keeping `ISensitiveSecret` + `IDisposable` zeroization) and remove `DeliveryToken.GenerateRandom()` (replaced by `DrainToken.GenerateRandom()`).
     - `DeliveryToken.DeriveFromProfileKey(ProfileKey profileKey)` computes Signal's exact UAK via `using var aesGcm = new AesGcm(profileKey.Span, 16); aesGcm.Encrypt(nonce: stackalloc byte[12], plaintext: stackalloc byte[16], ciphertext: outUak16, tag: stackalloc byte[16]);` — **`outUak16` IS the 16-byte UAK** (discard `tag`; zero slicing).
     - **Known-Answer Vectors (from `libsignal` `profile_key.rs` — must be asserted in unit tests)**:
       - `b95042a2c2d9e5b3bb09300ee408a172facd96e91b504e043a5a023dc4cff359` → `24fb96d4a5e333e9d4451205b9e2faed`
       - `26197b17e5a2c36d8c9518c35358f123c476000db6da7565c0d41f6674462c4d` → `e895c30cf780757d22f7a179708b14a1`
  3. **Pre-Key Aggregates & Deletions**:
     - **Delete** `HostedPreKeyRecordId` (key `RelayHostedPreKeyBundle` and `IRelayPreKeyRepository` directly by `RelayDeviceAccountId`) and **delete** dead-weight `PreKeyBundleState`.
     - Add `RegistrationId` to `RelayHostedPreKeyBundle` and `PreKeyBundle`.
     - **Rewrite stale XML doc comments** on `RelayHostedPreKeyBundle` and `IRelayPreKeyRepository` that previously claimed *"the relay never keys bundles by identity"* (now intentionally keyed by `RelayDeviceAccountId` per `HAZ-EXCHANGE-IDENTITY-LINKABILITY`).
  4. **`RelayMailboxQueue` & `MailboxEnvelope` (Account-Wide UAK, Per-Device Drain, Atomic Mismatch)**:
     - Replace `MailboxEnvelope.RecipientToken` with `RelayDeviceAccountId Recipient`.
     - Key `RelayMailboxQueue` by `RelayDeviceAccountId`, storing per-device `(DrainToken, RegistrationId)` and account-wide 16-byte `DeliveryToken` (UAK):
       - `RegisterRecipient(RelayDeviceAccountId account, DeliveryToken uak, DrainToken drainToken, RegistrationId registrationId)`: if another device of `account.OwnerIdentityId` is already registered, **overwrite/update** the account-wide UAK so profile-key rotation propagates cleanly across devices.
       - Atomic multi-device enqueue: validates account-wide UAK and compares sender-supplied `(DeviceId, RegistrationId)` map against all registered devices of `targetIdentityId`, returning `MismatchedDeviceSet` (`Missing` / `Extra` / `Stale`) with zero partial writes on any mismatch.
       - **Delete** legacy unauthenticated `DrainForToken` and the `auth.DrainToken ?? auth.DeliveryToken` fallback in `TryDrainForToken` (hard-break policy: UAK can NEVER drain). *(Renamed to `RelayMailboxQueue.TryDrain` in `PROTO-DOM-03A`.)*
  5. **Remaining `BlindedRoutingToken` Migrations & Deletions** (delete `BlindedRoutingToken.cs`; keep `BlindedProfileLocator` unchanged):
     - **`PeerInvitation`**: **Delete** `RoutingToken` property and `INVALID_ROUTING_TOKEN` validation (invitee fetches pre-key bundle by `PublicIdentityId` from `RelayEndpoint`).
     - **`RelayMailboxBinding`**: `(PublicIdentityId OwnerIdentityId, DeviceId DeviceId, DrainToken DrainToken, RegistrationId RegistrationId, DateTimeOffset LinkedAtUtc, DrainToken? PreviousDrainToken = null, DateTimeOffset? MailboxProvisionedUtc = null, RelayBindingStatus Status = RelayBindingStatus.Active)` (keep `PreviousDrainToken` rotation overlap).
     - **`RelayRegistration`**: `LinkIdentity(PublicIdentityId, DeviceId, ...)` generates both `DrainToken.GenerateRandom()` and `RegistrationId.GenerateRandom()` internally; `RotateDrainToken` and `SetBindingStatus` take `(PublicIdentityId, DeviceId, ...)`.
     - **`MailboxTokenTriad`**: `(PublicIdentityId OwnerIdentityId, DeviceId DeviceId, DeliveryToken DeliveryToken, DrainToken DrainToken)`.
     - **`RelayDirectoryEntry`**: add `IdentityKey? RelaySigningPublicKey` for pinned relay-key verification.
     - **Account-level keys (`PublicIdentityId`)**: `PendingMailboxRegistration` (account-level moderation), `IAuthenticatedMemberRateLimiter.TryConsumeAsync` (account-level rate-limit buckets), and `ILocalRelayAssociationRepository` keyed by `(PublicIdentityId applicantIdentityId, PublicIdentityId relayIdentityId)` (eliminating naked `string relayId`).
     - Update `IRelayDirectory` and `IRelayMailboxCapabilityStore`.
  6. **Unit Tests (`Percolator.Domain.Tests`, per `source/unit-testing.md`)**:
     - Add 3 focused invariant tests: (a) UAK KAT `[TestCase]` with both `libsignal` vectors, (b) `RegistrationId.IsValid` `[TestCase]` (`0`/`16384` false; `1`/`16383` true), and (c) `RelayMailboxQueue` drain-auth separation (UAK cannot drain; per-device `DrainToken` can) + atomic `MismatchedDeviceSet` rejection (zero partial writes).
     - Update affected existing test files to compile/pass (`RelayMailboxQueueTests`, `RelayRegistrationTests`, `RelayRegistrationBindingToggleTests`, `RelayHostedPreKeyBundleTests`, `PeerInvitationTests`, `ProfileDerivationTests`); **delete** obsolete `KeyRotationTests.cs` (only tested deleted `PreKeyBundleState`).
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0` with `0` failures.

---

### Ticket `PROTO-DOM-02` — Multi-Device, `GroupSendEndorsement`, Credential, Receipt, Timer & `PluginSdk` Models

- **Dependencies**: `PROTO-DOM-01`.
- **Allowed Projects to Modify**: `Percolator.Domain`, `Percolator.PluginSdk`, `Percolator.Domain.Tests` **ONLY**. Do **not** edit `Application`, `Apps.*`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain`, `Percolator.PluginSdk`, and `Percolator.Domain.Tests` **ONLY**.
- **Concrete Changes**:
  1. **New Value Objects (`Percolator.Domain/Delivery/ValueObjects/` & `Percolator.Domain/Security/ValueObjects/`)**:
     - `DeliveryFlags(bool Ephemeral = false, bool Urgent = true)` with static presets `Standard`, `Background`, `Ephemeral`.
     - `SenderCertificateBytes`, `ServerCertificateBytes`, `GroupSendEndorsementsResponseBytes`, `GroupSendEndorsementBytes`, `GroupSendFullTokenBytes` (`[ByteArray]` VOs), `UploadFormToken` (`[ByteArray(length: 32)]`, `ISensitiveSecret` + `IDisposable` zeroization), and `RelayTransferCredential(string Token, DateTimeOffset ExpiresAtUtc)`.
     - `DecryptionErrorReceipt(PublicIdentityId OriginalSenderId, DeviceId OriginalSenderDeviceId, ulong OriginalTimestampUnixMs, byte ContentHint)` using `libsignal`/`Signal.Interop` exact `ContentHint` values (`Default = 0`, `Resendable = 1` for 1:1 re-handshake, `Implicit = 2` for Group SenderKey SKDM re-distribution).
     - *(Note: `PublicIdentityId` is defined in `Percolator.Domain.Kernel/Identities/PublicIdentityId.cs` as a `[GuidId]` wrapping a 16-byte `Guid`, matching `Signal.Interop`'s 16-byte ACI directly.)*
  2. **Extend `IZkProofEngine` & `IZkGroupVerifier`** with exact `GroupSendEndorsement` signatures:
     ```csharp
     // IZkProofEngine (Client):
     DomainResult<IReadOnlyList<GroupSendEndorsementBytes>> ReceiveGroupSendEndorsements(
         GroupSendEndorsementsResponseBytes response, IReadOnlyList<PublicIdentityId> memberIds,
         DateTimeOffset utcNow, GroupMasterKey groupMasterKey, ServerPublicParamsBytes serverPublicParams);
     DomainResult<GroupSendEndorsementBytes> CombineGroupSendEndorsements(IReadOnlyList<GroupSendEndorsementBytes> endorsements);
     DomainResult<GroupSendEndorsementBytes> RemoveGroupSendEndorsement(GroupSendEndorsementBytes combined, GroupSendEndorsementBytes toRemove);
     DomainResult<GroupSendFullTokenBytes> CreateGroupSendFullToken(GroupSendEndorsementBytes endorsement, GroupMasterKey groupMasterKey, ulong expirationEpochSeconds);
     DomainResult<ulong> GetGroupSendEndorsementsExpiration(GroupSendEndorsementsResponseBytes response);

     // IZkGroupVerifier (Server):
     ulong GetDefaultGroupSendEndorsementExpiration(DateTimeOffset utcNow);
     DomainResult<GroupSendEndorsementsResponseBytes> IssueGroupSendEndorsements(
         ServerSecretParamsBytes serverSecretParams, IReadOnlyList<UuidCiphertextBytes> memberUuidCiphertexts, ulong expirationEpochSeconds);
     bool VerifyGroupSendFullToken(
         GroupSendFullTokenBytes fullToken, IReadOnlyList<PublicIdentityId> recipientIds, DateTimeOffset utcNow, ServerSecretParamsBytes serverSecretParams);
     ```
  3. **Channel-Level Disappearing Message Timer (`DirectChannel.cs`, `GroupChannel.cs`, `GroupLedgerMutationKind.cs` & `RelayGroupLedger.cs`)**:
     - Add `uint? DisappearingMessageTimerSeconds` (`null` or `0` = disabled, normalizing `0 → null` internally; valid non-zero range `1..2_419_200` / 28 days, rejecting `> 2_419_200`) and `SetDisappearingMessageTimer(uint? seconds)` to `DirectChannel` and `GroupChannel`. Countdown starts **at message receipt** (not retroactively applied to older messages; last-write-wins by `TimestampUnixMs` for 1:1; Admin-only `ModifyTimer` group mutation for Group V2).
     - Add `ModifyTimer = 6` to `GroupLedgerMutationKind` (`Percolator.Domain/Delivery/Hosting/GroupLedgerMutationKind.cs`) and add `case GroupLedgerMutationKind.ModifyTimer:` to `RelayGroupLedger`'s Admin-only mutation switch (`RelayGroupLedger.cs`).
  4. **`Percolator.PluginSdk` Contracts (`TrustedEndpointValidator` & `IProfileDeliveryClient`)** *(placed in `PluginSdk` so `Application`, `Apps.Chat`, and `Apps.FileTransfer` all share them with zero new project references)*:
     - Add `TrustedEndpointValidator` in `Percolator.PluginSdk/Security/TrustedEndpointValidator.cs` (synchronous pure validator; DNS-resolved IP re-validation at connect time is enforced in `PROTO-INFRA-01`) with `EndpointValidationResult Validate(string rawUri, RelayEndpoint? channelRelayEndpoint, IReadOnlyList<RelayEndpoint> linkedRelays, bool allowPrivateLanInDev = false)`:
       - `BlockedSsrf`: non-`https`/`percolator` scheme, `localhost`/`127.0.0.0/8`/`::1`, link-local `169.254.0.0/16`/`fe80::/10`, and RFC1918 private IPs unless `allowPrivateLanInDev == true`.
       - `AllowedTrusted`: matches `channelRelayEndpoint` or any `linkedRelays` entry.
       - `RequiresUserConsent`: valid public URI not in `linkedRelays`.
     - Update `IProfileDeliveryClient.UploadProfileAsync` (`Percolator.PluginSdk/Profiles/IProfilePorts.cs`) to require `UploadFormToken`, and migrate `PeerMailboxRoutingCapability` (`Percolator.PluginSdk/Profiles/IProfilePorts.cs`) from `BlindedRoutingToken` to `PublicIdentityId OwnerIdentityId` + 16-byte `DeliveryToken` UAK.
  5. **Unit Tests (`Percolator.Domain.Tests`, per `source/unit-testing.md`)**: 2 parameterized `[TestCase]` invariant tests only — channel disappearing timer bounds (`null`/`0`, `1..2_419_200`, `> 2_419_200`) and `TrustedEndpointValidator` (`BlockedSsrf`, `AllowedTrusted`, `RequiresUserConsent`). Do **not** write record-equality tests for new VOs.
- **Implementation Outcome (DONE — deviations downstream must honor)**:
  - `DeliveryFlags` ephemeral preset is named **`Disappearing`** (not `Ephemeral`): C# forbids a static member sharing the positional property name. Presets: `Standard`, `Background`, `Disappearing`.
  - `GroupChannel.SetDisappearingMessageTimer` exact signature is **`(PublicIdentityId actorId, uint? seconds, IDateTimeProvider timeProvider)`** (admin-authorized, increments epoch), not `(uint? seconds)` — consistent with every other `GroupChannel` mutation. `DirectChannel.SetDisappearingMessageTimer(uint? seconds)` is as written.
  - `PeerMailboxRoutingCapability` dropped `RoutingToken` and **renamed `PeerId` → `OwnerIdentityId`** (no duplicate field).
  - `TrustedEndpointValidator.Validate` evaluates trusted-relay matching **before** private-IP blocking (linked LAN relays are trust anchors); scheme validation is always first.
  - New byte-VO lengths: certs `1..8192`; GSE response/endorsement/full-token `1..1_048_576`.
  - ContentHint constants live in `DecryptionErrorContentHint` (`Delivery/ValueObjects/DecryptionErrorReceipt.cs`).
- **Acceptance Criteria**:
  - [x] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0` with `0` failures.

---

### Ticket `PROTO-DOM-03A` — Domain & PluginSdk Self-Audit Gate

- **Dependencies**: `PROTO-DOM-02`.
- **Allowed Projects to Modify**: `Percolator.Domain*`, `Percolator.PluginSdk` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: `Percolator.Domain`, `Percolator.PluginSdk`, and `Percolator.Domain.Tests` **ONLY**.
- **Self-Audit Checklist**:
  1. `git grep -n "BlindedRoutingToken\|HostedPreKeyRecordId\|PreKeyBundleState\|DrainForToken(" -- source/Percolator.Domain/ source/Percolator.PluginSdk/` returns **0 matches**.
  2. `git grep -n "DateTime\.UtcNow\|DateTimeOffset\.UtcNow" -- source/Percolator.Domain/` returns **0 matches** (`INV-TIME-INVERSION`).
  3. File hygiene: `Get-ChildItem -Path source -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and ($_.Length -eq 0 -or $_.Name -match '\.(new|bak|tmp)$') }` returns **0 files**.
  4. `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
- **Implementation Outcome (DONE)**:
  - `RelayMailboxQueue.TryDrainForToken` renamed to **`TryDrain`** (the method name itself contained the banned `DrainForToken(` substring); test usages updated.
  - Deleted 3 empty test files: `Delivery/RelayHostedPreKeyBundleTests.cs`, `Delivery/RelayRegistrationTests.cs`, `Identities/PeerInvitationTests.cs`.
  - All audit greps clean; `dotnet test` green: **304 passed, 0 failed**.

---

## Layer 2: `Percolator.Application` & `Percolator.Application.Tests`

### Ticket `PROTO-APP-01` — Handshake Split, Multi-Device Delivery, Anonymous Pre-Keys & Lifecycle

- **Dependencies**: `PROTO-DOM-03A`.
- **Allowed Projects to Modify**: `Percolator.Application`, `Percolator.Application.Tests` **ONLY**. Do **not** edit `Domain`, `PluginSdk`, `Apps.*`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*` (downstream compile breakage in `Apps.*`/`Infrastructure` is expected and fixed in `PROTO-CHAT-01`/`PROTO-INFRA-01`).
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application`, and `Percolator.Application.Tests`.
- **Concrete Changes**:
  1. **Break DI Cycle & Centralize Composition**:
     - Split `HandshakeService` into **`IHandshakeInitiator` / `HandshakeInitiator`** (`InitiateHandshakeAsync`, zero `IAppRouter`) and **`IHandshakeResponder` / `HandshakeResponder`** (`ReceiveInvitationAsync` and `CompletePendingHandshakeAsync`, injects `IAppRouter`). **Delete** `IHandshakeService` (hard break — no compatibility shim).
     - Add canonical `services.AddPercolatorApplication()` (`Percolator.Application/DependencyInjection/ApplicationServiceCollectionExtensions.cs`) registering `AppRouter`, `HandshakeInitiator`, `HandshakeResponder`, pipelines, `PairwisePayloadSender`, `GroupKeyDistributionService`, and `PeerProfileQueryService`.
  2. **Multi-Device Outbox, Ratchet Lookup, Fan-Out & Target-Device Propagation**:
     - Update `OutboxJob` (`Percolator.Application/Delivery/OutboxJob.cs`, + `Rehydrate`) to carry both `DeviceId SenderDeviceId` and `DeviceId RecipientDeviceId` (one outbox job per `(RecipientIdentityId, RecipientDeviceId)` for 1:1; one MRM job for group broadcasts).
     - Update `IRatchetSessionRepository` (`Percolator.Application/Ports/IRatchetSessionRepository.cs`): add `DeviceId senderDeviceId` to `GetSessionAsync` and add `DeleteSessionAsync` for `StaleDevices` healing; store per-device remote `RegistrationId` in `Percolator.Application` (on `IRatchetSessionRepository` or a minimal `IPeerDeviceRegistrationStore` keyed by `(PublicIdentityId peerId, DeviceId deviceId)` — do **not** modify `PeerContact` in `Domain`).
     - Inject `ILocalDeviceContext` everywhere (`HandshakeInitiator`, `HandshakeResponder`, `PeerConnectionService`, `OutboundEgressPipeline`); resolve `SenderDeviceId` from `ILocalDeviceContext` (do **not** edit `OutboundPayloadContext` in `PluginSdk`; ignore `OutboundPayloadContext.RecipientDeviceId` during full peer multi-device fan-out) and thread `RecipientDeviceId` from the device-specific `IMailboxStreamSession` onto `InboundEnvelope` / `HandshakeResponder`.
     - Fan out 1:1 per-device ratchet ciphertexts across `PeerContact.RegisteredDevices` via a reshaped Application transport/enqueue port returning `Task<DomainResult<MismatchedDeviceSet?>>` (`null` = success; actual `libsignal` sealing lands in `PROTO-INFRA-01`).
     - On atomic `MismatchedDeviceSet` (in Application's delivery/outbox path): add `MissingDevices`, remove `ExtraDevices`, reset sessions via `DeleteSessionAsync` for `StaleDevices`, fetch missing pre-keys via `FetchPreKeyBundleAnonymousAsync` (verifying every new device's `SPK`/`PQSPK` signature against `PeerContact.PrimaryPublicKey` to prevent relay device-injection!), and retry once.
  3. **Anonymous Pre-Key Fetch, Stream Parity & Device/Account Lifecycle**:
     - Add `FetchPreKeyBundleAnonymousAsync(RelayEndpoint, PublicIdentityId targetId, DeviceId? deviceId, DeliveryToken? uak, GroupSendFullTokenBytes? singleMemberGroupSendToken, CancellationToken)`.
     - Add `DateTimeOffset? ServerTimeUtc` and `bool IsQueueEmpty` to `IMailboxStreamSession` (no new Application consumer required in `PROTO-APP-01`).
     - Add `IRelayAccountManagementClient` (`Percolator.Application/Delivery/Ports/IRelayAccountManagementClient.cs`) with exact signatures:
       - `GetDeviceProvisioningCodeAsync(RelayEndpoint, RelayDeviceAccountId primaryAccount, DrainToken primaryDrainToken, CancellationToken)` → `Task<DomainResult<string>>`
       - `LinkDeviceAsync(RelayEndpoint, PublicIdentityId ownerId, string provisioningCode, DeviceId newDeviceId, RegistrationId newRegistrationId, DrainToken newDrainToken, CancellationToken)` → `Task<DomainResult>`
       - `UnlinkDeviceAsync(RelayEndpoint, RelayDeviceAccountId callerAccount, DrainToken callerDrainToken, DeviceId targetDeviceId, CancellationToken)` → `Task<DomainResult>` (primary may unlink any device; secondary may unlink self)
       - `ListDevicesAsync(RelayEndpoint, RelayDeviceAccountId callerAccount, DrainToken callerDrainToken, CancellationToken)` → `Task<DomainResult<IReadOnlyList<(DeviceId DeviceId, RegistrationId RegistrationId)>>>`
       - `DeleteAccountAsync(RelayEndpoint, RelayDeviceAccountId primaryAccount, DrainToken primaryDrainToken, ulong timestampUnixSeconds, ReadOnlyMemory<byte> ikProofSignature64, CancellationToken)` → `Task<DomainResult>`
  4. **Unit Tests (`Percolator.Application.Tests`)**: **Delete** low-value stub tests `NullRelayMailboxClientTests.cs` and `NullRelayMailboxProvisionerTests.cs`. Update remaining existing tests to compile/pass with the new signatures. Do **not** add mock-wiring tests for `MismatchedDeviceSet` fan-out (covered end-to-end in `PROTO-INT-01`).
- **Implementation Outcome (DONE — exact ports for `PROTO-INFRA-01`)**:
  - New Application ports: `IPeerDeviceRegistrationStore` (`Ports/IPeerDeviceRegistrationStore.cs`), `IRelayAnonymousPreKeyClient` (`Delivery/Ports/IRelayAnonymousPreKeyClient.cs`), `IRelayAccountManagementClient` (`Delivery/Ports/IRelayAccountManagementClient.cs`), `IHandshakeInitiator`, `IHandshakeResponder`.
  - `ITransportDispatcher`: keeps `SendAsync(OutboxJob)` for group/non-fan-out and adds `SendMultiDeviceAsync(IReadOnlyList<OutboxJob>)` → `ValueTask<DomainResult<MismatchedDeviceSet?>>`.
  - `MismatchedDeviceHealer` (`Delivery/MismatchedDeviceHealer.cs`) reconciles `Extra`/`Stale`/`Missing` devices via `IPeerDeviceRegistrationStore` (authoritative over `PeerContact.RegisteredDevices` when non-empty in `PairwisePayloadSender`).
- **Acceptance Criteria**:
  - [x] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [x] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.

---

### Ticket `PROTO-APP-02A` — Self-Healing Receipt Emission, Rate-Limiting & Cleanup

- **Dependencies**: `PROTO-APP-01`.
- **Already Implemented in Working Tree (Do Not Recreate)**: `IDeliveryCertificateStore`, `InMemoryDeliveryCertificateStore`, `IRelayDeliveryCertificateClient`, `DeliveryCertificateProvider`, `IGroupSendEndorsementStore`, `InMemoryGroupSendEndorsementStore`, `GroupSendEndorsementCoordinator` *(returns `ENDORSEMENTS_MISSING`/`ENDORSEMENTS_EXPIRED` only — `FetchGroupState` refresh is wired in `PROTO-CHAT-01` / `PROTO-INFRA-01`)*, `IUnauthenticatedRelayClient`, `IDecryptionErrorReceiptSender`, `DecryptionErrorReceiptRateLimiter`, `InboundDecryptionErrorReceiptEnvelope`, updated `IHandshakeReplayFilter`/`MemoryHandshakeReplayFilter`/`HandshakeResponder`, updated `ISealedEnvelopeUnwrapper`/`MailboxDrainService`, and `ValidateSenderCertificatePolicyAsync`.
- **Allowed Projects to Modify**: `Percolator.Application`, `Percolator.Application.Tests` **ONLY**. Do **not** edit `Domain`, `PluginSdk`, `Apps.*`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application`, and `Percolator.Application.Tests`.
- **No Lazy Optional Dependencies**: Every new constructor parameter MUST be non-nullable with `ArgumentNullException.ThrowIfNull(...)`. Do **not** add `= null` defaults to avoid updating test call sites.
- **Concrete Remaining Changes**:
  1. **Delete Stray File**: Delete `source/Percolator.Application/Handshake/MemoryHandshakeReplayFilter.cs.new`.
  2. **Wire Dependencies into `InboundIngressPipeline` & DI**:
     - Add required (non-nullable) constructor parameters `IDecryptionErrorReceiptSender receiptSender`, `DecryptionErrorReceiptRateLimiter receiptRateLimiter`, and `ILocalDeviceContext localDeviceContext` (removing the `= null` default on `localDeviceContext`) to `InboundIngressPipeline` (`Percolator.Application/Ingress/InboundIngressPipeline.cs`).
     - Register `services.AddSingleton<DecryptionErrorReceiptRateLimiter>()` in `ApplicationServiceCollectionExtensions.AddPercolatorApplication()`.
  3. **Add `TryEmitDecryptionErrorReceiptAsync` Helper in `InboundIngressPipeline.cs`**:
     - Signature: `private async Task TryEmitDecryptionErrorReceiptAsync(PublicIdentityId recipientId, PublicIdentityId senderId, DeviceId senderDeviceId, ChannelId channelId, DateTimeOffset receivedAtUtc, byte contentHint, CancellationToken ct)`.
     - Load channel via `_channelRepository.GetByIdAsync(channelId, ct)`; return immediately if null or `RelayEndpoint == null`.
     - Eligibility check:
       - `DirectChannel`: require `_contactRepository.GetByPeerIdAsync(recipientId, senderId, ct)` is non-null and `Status != ContactStatus.Blocked`.
       - `GroupChannel`: require `group.ActiveMembers.Any(m => m.Id == senderId)`.
     - Rate limit: if `!_receiptRateLimiter.TryAcquire(senderId, channelId)`, return.
     - Best-effort send inside `try { await _receiptSender.SendReceiptAsync(relayEndpoint, senderId, senderDeviceId, channelId, new DecryptionErrorReceipt(senderId, senderDeviceId, (ulong)receivedAtUtc.ToUnixTimeMilliseconds(), contentHint), ct).ConfigureAwait(false); } catch { /* best-effort control traffic; never mask decryption failure */ }`.
  4. **Call `TryEmitDecryptionErrorReceiptAsync` on the Exact 5 Post-Auth Decryption Failure Sites**:
     - In `ProcessDirectAsync` (with `DecryptionErrorContentHint.Resendable`): `SESSION_NOT_FOUND` (`session == null`), `dhResult` failure, `stepResult` failure, `skippedResult` failure, and AES-GCM `catch` block.
     - In `ProcessGroupAsync` (with `DecryptionErrorContentHint.Implicit`): `_signalGroupCipher.DecryptGroupMessageAsync` failure.
     - Do **not** emit on blocked/unknown contacts, `SENDER_CERT_INVALID`, `HANDSHAKE_REPLAY_DETECTED`, `PAYLOAD_TOO_LARGE`, or malformed outer envelopes.
  5. **Tests (`Percolator.Application.Tests`)**:
     - Update the single `new InboundIngressPipeline(` call site in `AppHostPipelineTests.cs` (pass a `FakeDecryptionErrorReceiptSender`, `new DecryptionErrorReceiptRateLimiter(_timeProvider)`, `new FakeLocalDeviceContext()`, and valid `SenderCertificateIdentityKey` on test envelopes).
     - Add `DecryptionErrorReceiptRateLimiterTests.cs` with **1** deterministic 60s TTL test using `FakeDateTimeProvider` (zero `DateTime*.UtcNow`).
- **Acceptance Criteria**:
  - [x] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [x] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.
  - [x] File hygiene: `Get-ChildItem -Path source\Percolator.Application -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and ($_.Length -eq 0 -or $_.Name -match '\.(new|bak|tmp)$') }` returns **0 files**.

---

### Ticket `PROTO-APP-02B` — Inbound `DecryptionErrorReceipt` Recovery (`Implicit` SKDM & `Resendable` Re-Handshake)

- **Dependencies**: `PROTO-APP-02A`.
- **Allowed Projects to Modify**: `Percolator.Application`, `Percolator.Application.Tests` **ONLY**. Do **not** edit `Domain`, `PluginSdk`, `Apps.*`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application`, and `Percolator.Application.Tests`.
- **No Lazy Optional Dependencies**: All new constructor parameters MUST be non-nullable with `ArgumentNullException.ThrowIfNull(...)`.
- **Concrete Changes**:
  1. **Targeted Forced SKDM Redistribution (`IGroupKeyDistributionService` & `GroupKeyDistributionService`)**:
     - Add method to `IGroupKeyDistributionService` (`Percolator.Application/Ports/IGroupKeyDistributionService.cs`) and implement in `GroupKeyDistributionService.cs`:
       ```csharp
       ValueTask<DomainResult> ForceRedistributeToDeviceAsync(
           GroupChannel group,
           PublicIdentityId senderId,
           PublicIdentityId recipientId,
           DeviceId recipientDeviceId,
           CancellationToken ct = default);
       ```
     - Implementation: call `_signalGroupCipher.CreateDistributionMessageAsync(group.Id, senderId, _localDeviceContext.LocalDeviceId, ct)` (reuses current sender-key chain without rotating); bypass `_distributionRepo` check so stale distribution records do not suppress resend; call `PairwiseSessionEstablishment.EnsureSessionAsync(...)` for `(recipientId, recipientDeviceId)`; send payload via `_payloadSender.SendPairwisePayloadAsync` with `AppId.SystemControl`.
  2. **Add `DecryptionErrorReceiptHandler` (`Percolator.Application/Ingress/DecryptionErrorReceiptHandler.cs`)**:
     - Constructor injects required (non-nullable): `IPeerContactRepository`, `IChannelRepository`, `IGroupKeyDistributionService`, `IRatchetSessionRepository`, `IRelayAnonymousPreKeyClient`, `IHandshakeInitiator`, `ICryptoEngine`, `ILocalDeviceContext`, `IPeerMailboxRoutingRepository`, `IDateTimeProvider`.
     - Register `services.AddScoped<DecryptionErrorReceiptHandler>()` in `ApplicationServiceCollectionExtensions.AddPercolatorApplication()`, inject into `InboundIngressPipeline` (non-nullable), and route `case InboundDecryptionErrorReceiptEnvelope receiptEnvelope:` in `InboundIngressPipeline.ProcessInboundAsync` → `await _receiptHandler.HandleAsync(receiptEnvelope, ct)`. *(Because `ValidateSenderCertificatePolicyAsync` already runs before the switch, inbound receipts are authenticated via Sealed Sender `MessageType = Plaintext (8)`.)*
     - `HandleAsync(InboundDecryptionErrorReceiptEnvelope envelope, CancellationToken ct)` logic:
       - Silently return `DomainResult.Success()` if `envelope.Receipt.OriginalSenderId != envelope.RecipientIdentityId` or `envelope.Receipt.OriginalSenderDeviceId != _localDeviceContext.LocalDeviceId`.
       - Load `contact = await _contactRepository.GetByPeerIdAsync(envelope.RecipientIdentityId, envelope.SenderIdentityId, ct)`; silently return `DomainResult.Success()` if `contact?.Status == ContactStatus.Blocked`.
       - **`DecryptionErrorContentHint.Implicit` (2 — Group)**: load `GroupChannel` via `_channelRepository.GetByIdAsync(envelope.ChannelId, ct)`; silently return `DomainResult.Success()` if null or sender not in `group.ActiveMembers`; otherwise return `await _groupKeyDistributionService.ForceRedistributeToDeviceAsync(group, envelope.RecipientIdentityId, envelope.SenderIdentityId, envelope.SenderDeviceId, ct)`.
       - **`DecryptionErrorContentHint.Resendable` (1 — 1:1)**: silently return `DomainResult.Success()` if `contact == null || contact.PrimaryPublicKey == null`; resolve `RelayEndpoint` from `DirectChannel` (`_channelRepository.GetByIdAsync(envelope.ChannelId, ct)`) and UAK from `_routingRepository.GetRouteForExchangeAsync(...)`; delete broken session via `_sessionRepository.DeleteSessionAsync(envelope.RecipientIdentityId, _localDeviceContext.LocalDeviceId, envelope.SenderIdentityId, envelope.SenderDeviceId, ct)`; fetch fresh bundle via `_preKeyClient.FetchPreKeyBundleAnonymousAsync(relayEndpoint, envelope.SenderIdentityId, envelope.SenderDeviceId, uak, singleMemberGroupSendToken: null, ct)`; verify `bundle.DeviceId == envelope.SenderDeviceId`, `bundle.IdentityKey.Equals(contact.PrimaryPublicKey)`, and both `SPK` + `PQSPK` signatures via `_cryptoEngine.VerifySignature`; call `_handshakeInitiator.InitiateHandshakeAsync(envelope.RecipientIdentityId, _localDeviceContext.LocalDeviceId, envelope.SenderIdentityId, relayEndpoint, bundle, ct: ct)` with **no initial payload** (restores session only; never auto-resends original plaintext).
       - Any other `ContentHint`: silently return `DomainResult.Success()`.
  3. **Tests (`Percolator.Application.Tests`)**:
     - Update the single `new InboundIngressPipeline(` call site in `AppHostPipelineTests.cs` with `DecryptionErrorReceiptHandler` (and any fake `IGroupKeyDistributionService` implementations for `ForceRedistributeToDeviceAsync`).
- **Implementation Outcome (DONE — exact names for downstream tickets)**:
  - `IAnonymousGroupRelayClient.CreateGroupAsync` returns `Task<DomainResult<CreateGroupRelayResult>>` (`Revision`, `GroupSendEndorsements`).
  - `IUnauthenticatedRelayClient.SendMultiRecipientMessageAsync` (`Delivery/Ports/IUnauthenticatedRelayClient.cs`) is the MRM dispatch port.
  - `IGroupKeyDistributionService.RedistributeSenderKeyAsync(ChannelId, PublicIdentityId senderId, PublicIdentityId requestingPeerId, DeviceId requestingDeviceId)` handles forced SKDM redistribution; inbound receipt recovery lives inline inside `InboundIngressPipeline` (no separate `DecryptionErrorReceiptHandler`).
- **Acceptance Criteria**:
  - [x] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [x] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.

---

### Ticket `PROTO-APP-03` — Authenticated Upload Tenancy (`IUploadFormClient`)

- **Dependencies**: `PROTO-APP-02B`.
- **Allowed Projects to Modify**: `Percolator.Application`, `Percolator.Application.Tests` **ONLY**.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application`, and `Percolator.Application.Tests`.
- **Concrete Changes**:
  1. Add `IUploadFormClient.cs` (`GetUploadFormAsync(RelayEndpoint, RelayDeviceAccountId, DrainToken, long maxBytes, CancellationToken)` → `Task<DomainResult<UploadFormToken>>`) and require `UploadFormToken` on `IRelayBlobClient.UploadBlobAsync` (`IProfileDeliveryClient.UploadProfileAsync` was updated in `PROTO-DOM-02`).
  2. Update `Percolator.Application.Tests`.
- **Implementation Outcome (DONE)**: `BlobStorageService` now requires `IUploadFormClient`, `IRelayRegistrationRepository`, and `ILocalDeviceContext` (disposing `UploadFormToken` in `finally`).
- **Acceptance Criteria**:
  - [x] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [x] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.

---

### Ticket `PROTO-APP-04A` — Application Layer Self-Audit Gate

- **Dependencies**: `PROTO-APP-03`.
- **Allowed Projects to Modify**: `Percolator.Application*` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, and `Percolator.Application*`.
- **Self-Audit Checklist**:
  1. `git grep -n "DeviceId\.Primary" -- source/Percolator.Application/` matches ONLY `PrimaryLocalDeviceContext.cs` (and XML docs).
  2. `git grep -n "IHandshakeService\|BlindedRoutingToken" -- source/Percolator.Application/` returns **0 matches**.
  3. `git grep -n "DateTime\.UtcNow\|DateTimeOffset\.UtcNow" -- source/Percolator.Application.Tests/Ingress/DecryptionErrorReceiptRateLimiterTests.cs` returns **0 matches** (deterministic `FakeDateTimeProvider` per `unit-testing.md`).
  4. File hygiene: `Get-ChildItem -Path source -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and ($_.Length -eq 0 -or $_.Name -match '\.(new|bak|tmp)$') }` returns **0 files**.
  5. `Percolator.Domain.Tests` and `Percolator.Application.Tests` exit `0` with `0` failures.
- **Implementation Outcome (DONE)**:
  - `OutboundConnectionResult` now carries the fetched remote `DeviceId` (as a trailing optional constructor value to preserve existing positional `ResolvedEndpoint` calls). Successful invitation connections propagate that bundle-selected device; `PendingOffline` now returns explicit `PEER_CONNECTION_PENDING` failure from `PeerConnectionService` instead of fabricating a connected primary-device result.
  - Exact-device pre-key consumption fails closed with `PREKEY_DEVICE_MISMATCH` when the relay returns a bundle for a different device (`PeerConnectionService` and exact-device `PairwiseSessionEstablishment`).
  - Group co-member device resolution no longer falls back to `DeviceId.Primary`. It prefers relay-reconciled `IPeerDeviceRegistrationStore` state, then contact-record devices; unknown device sets bootstrap by fetching with a null device selector, use the returned bundle's actual `DeviceId`, and distribute to that device.
  - `HandshakeInitiator` now requires `IPeerContactRepository`, rejects a bundle identity key that conflicts with an existing pinned contact key before X3DH (`IDENTITY_KEY_MISMATCH`), and records `(peer, bundle.DeviceId, bundle.RegistrationId)` in `IPeerDeviceRegistrationStore` only after the handshake outbox job is durably queued. Outbox-job construction failure is returned rather than silently ignored. Bootstrap of an already-existing session validates any pinned identity key and both SPK/PQSPK signatures before refreshing the same registration mapping. Returned bundles with wire-zero/default device IDs are rejected before session creation or registration persistence. The persistent production store/adapter remains assigned to `PROTO-INFRA-01` as already planned.
  - Verification: `Percolator.Domain.Tests` passed 304/304; `Percolator.Application.Tests` passed 222/222; all `PROTO-APP-04A` grep checks passed; the physical file-hygiene scan returned zero files.

---

## Layer 3: `Percolator.Apps.Chat`, `Percolator.Apps.FileTransfer` & Unit Tests

### Ticket `PROTO-CHAT-01A` — Compile Repair, Routing Migration & Wire DTO Sender-ID Cleanup

- **Dependencies**: `PROTO-APP-04A`.
- **Allowed Projects to Modify**: `Percolator.Apps.Chat`, `Percolator.Apps.Chat.Tests` **ONLY**. Do **not** edit `Domain`, `PluginSdk`, `Application`, `Apps.FileTransfer`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application*`, `Percolator.Apps.Chat`, and `Percolator.Apps.Chat.Tests`.
- **Concrete Changes**:
  1. **`ILocalDeviceContext` Scope & Zero `DeviceId.Primary`**:
     - Inject `ILocalDeviceContext` into `ProfileSyncWorkflow` **ONLY** (for calling `GetMailboxTokensAsync(ownerId, _localDeviceContext.LocalDeviceId, ...)`). Do **not** inject `ILocalDeviceContext` into `ChatService` or `ChatPayloadHandler`.
     - In `ChatService` and `ChatPayloadHandler`, replace `DeviceId.Primary` on `OutboundPayloadContext.RecipientDeviceId` with `default(DeviceId)`. Note the intentional `PROTO-APP-04A` behavior: `PairwisePayloadSender` ignores `RecipientDeviceId` when devices are known, and because `default(DeviceId).IsValid` is `false`, peers with no known devices no longer fall back to `DeviceId.Primary` — do **not** "fix" this back.
     - **Profile upload is explicitly out of scope for `Apps.Chat`**: `ProfileSyncWorkflow` does not call `IProfileDeliveryClient.UploadProfileAsync` (profile-upload tenancy is wired in `PROTO-INFRA-01`/`PROTO-SIM-01`).
  2. **Compile Repair & Routing Capability Migration**:
     - Switch `GroupLifecycleService` from deleted `IHandshakeService` to `IHandshakeInitiator` and update the inline retry-loop `_relayClient.CreateGroupAsync` / `ApplyGroupChangeAsync` / `FetchGroupStateAsync` call sites across `CreateGroupAsync`, `AcceptGroupInvitationAsync`, `DeclineGroupInvitationAsync`, `EvictGroupMemberAsync`, `RenameGroupAsync`, and state-reconcile paths to consume the updated relay result types (`CreateGroupRelayResult`, `GroupChangeRelayResult`, `GroupStateRelaySnapshot`). Preserve `PROTO-APP-04A` no-primary-device fallback semantics: an empty/unknown invitee device set uses the null-selector relay bootstrap and returned concrete `DeviceId` (or remains skipped when no pairwise direct channel exists), never `DeviceId.Primary`. The bootstrap helper now also requires non-null `IPeerContactRepository` and `ICryptoEngine` arguments so pinned identity and SPK/PQSPK validation occur before existing-session registration refresh.
     - Update `PeerMailboxRoutingCapability` usages to `OwnerIdentityId` (`RoutingToken` deleted).
     - **Delete `ProfileCapabilityDto.MailboxRoutingTokenBytes` outright** (do not repurpose it). Peers already know `SenderIdentityId` from `InboundPayloadContext` and derive the 16-byte `DeliveryToken` UAK locally via `DeliveryToken.DeriveFromProfileKey(profileKey)`.
  3. **Wire DTO Sender-ID Cleanup (Exact Class Names)**:
     - Remove redundant self-asserted sender IDs (`AuthorId`, `RequestedBy`, `ReaderId`, `DelivererId`, `InviterId`, `ResponderId`) from the chat wire DTOs: `ChatMessageDto`, `MessageEditDto`, `MessageTombstoneDto`, `ReactionUpdateDto`, `ReadReceiptDto`, `DeliveryReceiptDto`, `GroupInvitationDto`, `GroupInvitationResponseDto`.
     - Derive the sender exclusively from authenticated `InboundPayloadContext.SenderIdentityId`.
     - **Important**: Removing `InviterId` and `ResponderId` from the wire DTOs does **not** remove them from local persisted state — `ChatPayloadHandler` MUST still persist `InboundPayloadContext.SenderIdentityId` into the local pending-invitation record when storing an inbound group invitation.
  4. **Unit Tests (`Percolator.Apps.Chat.Tests`)**: Update existing tests to compile and pass against the new signatures/DTOs. No new unit tests required in `01A`.
- **Acceptance Criteria**:
  - [ ] `git grep -n "DeviceId\.Primary" -- source/Percolator.Apps.Chat/` returns **0 matches**.
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore` exits `0`.

---

### Ticket `PROTO-CHAT-01B` — 1:1 & Group Disappearing Message Timers

- **Dependencies**: `PROTO-CHAT-01A`.
- **Allowed Projects to Modify**: `Percolator.Apps.Chat`, `Percolator.Apps.Chat.Tests`, **plus minimal contract extension ONLY** in `Percolator.Domain/Channels/Model/GroupChannel.cs` (`Rebase` timer convergence) and `Percolator.Application/Ports/IGroupWireCodec.cs` (`DecryptRoster` return tuple) and their directly affected test doubles. Do **not** edit `PluginSdk`, `Apps.FileTransfer`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application*`, `Percolator.Apps.Chat`, and `Percolator.Apps.Chat.Tests`.
- **Concrete Changes**:
  1. **Remove Per-Message Expiration (Full Surface)**: Delete `ExpireAfterSeconds` from `ChatMessageDto`, `ChatMessage` entity, `SendMessageCommand`, and `ChatMessageReadModel`, and remove the legacy read-based expiry logic in `MarkAsRead` (expiration is strictly channel-scoped and receipt-based, non-retroactive).
  2. **1:1 Disappearing Timer (`ChatPayloadType.ExpirationTimerUpdate = 15`)**:
     - Add `ChatPayloadType.ExpirationTimerUpdate = 15` and wire DTO `ExpirationTimerUpdateDto(ChannelId ChannelId, uint? TimerSeconds, ulong TimestampUnixMs)`.
     - Add `IChatService.SetDisappearingTimerAsync(ChannelId channelId, uint? timerSeconds, CancellationToken ct)` (validates via `DirectChannel.SetDisappearingMessageTimer(timerSeconds)`, persists the channel, and broadcasts `ExpirationTimerUpdateDto` with `_dateTimeProvider.UtcNow` timestamp).
     - **LWW Conflict-Resolution State (No Domain/Schema Change)**: Because `ChatPayloadHandler` is resolved in per-envelope DI scopes, track the last-applied timer timestamp per local owner identity and direct channel in shared process-wide (or singleton-scoped) bounded state (`ConcurrentDictionary<(PublicIdentityId LocalOwnerId, ChannelId ChannelId), ulong>`, cap at `10_000` entries, matching `MemoryHandshakeReplayFilter`). On inbound `ExpirationTimerUpdateDto`, first validate the timer value without mutating the aggregate; reject invalid values before they can enter LWW state. Ignore a valid update if `dto.TimestampUnixMs <= lastApplied`; otherwise record `dto.TimestampUnixMs`, call `DirectChannel.SetDisappearingMessageTimer(dto.TimerSeconds)`, and persist.
  3. **Group V2 Disappearing Timer & Convergence Contract (Option B)**:
     - Extend `IGroupWireCodec.DecryptRoster(...)` in `Percolator.Application/Ports/IGroupWireCodec.cs` to return `DomainResult<(string Title, IReadOnlyList<RosterEntry> Entries, uint? DisappearingMessageTimerSeconds)>`.
     - Extend `GroupChannel.Rebase(...)` in `Percolator.Domain/Channels/Model/GroupChannel.cs` with trailing optional parameters `bool updateDisappearingTimer = false, uint? disappearingMessageTimerSeconds = null` so existing callers preserve their current timer while relay-state reconciliation passes `updateDisappearingTimer: true, disappearingMessageTimerSeconds: decrypted.DisappearingMessageTimerSeconds` (properly distinguishing "don't touch" from "disabled / `null`").
     - Add Admin-only `IGroupLifecycleService.SetGroupDisappearingTimerAsync(ChannelId channelId, PublicIdentityId actorId, uint? timerSeconds, CancellationToken ct)` (taking `actorId` explicitly, matching `EvictGroupMemberCommand.ActorId`; no-op timer changes return success without relay mutation, mirroring `RenameGroupAsync`).
     - Follow the exact same inline retry-loop pattern as `RenameGroupAsync` (`GroupLedgerMutationKind.ModifyTitle`): call `group.SetDisappearingMessageTimer(actorId, timerSeconds, _dateTimeProvider)`, seal via `_wireCodec.EncryptRoster(group, blobKey, targetEpoch)` + `_wireCodec.SerializeChangeActions(GroupLedgerMutationKind.ModifyTimer, baseEpoch)`, and commit via `_relayClient.ApplyGroupChangeAsync(...)`. Wire `decrypted.DisappearingMessageTimerSeconds` into `GroupLifecycleService` reconciliation (`Rebase`) and `AcceptGroupInvitationAsync` so remote members and new invitees converge to the relay's timer. (Infrastructure protobuf serialization of `GroupRosterDocument.disappearing_message_timer_seconds` lands in `PROTO-INFRA-01`.)
  4. **Receipt-Based Non-Retroactive Expiration**:
     - On send and on receipt of a `ChatMessageDto`, compute `ExpiresAtUnixMs` from the channel's currently active `DisappearingMessageTimerSeconds` (using `IDateTimeProvider.UtcNow`) — never retroactively modifying previously stored messages when the timer changes.
  5. **Unit Tests (`Percolator.Apps.Chat.Tests`)**: Add **1** deterministic test (using `FakeDateTimeProvider`) verifying non-retroactive receipt-based channel disappearing timer expiration (and LWW out-of-order `ExpirationTimerUpdateDto` rejection).
- **Implementation Outcome**: Implemented. Direct timer updates use bounded process-wide insertion-order LWW state capped at 10,000 entries and keyed by `(PublicIdentityId LocalOwnerId, ChannelId ChannelId)` so co-resident personas sharing a direct-channel ID do not suppress one another. Inbound timer values are validated through the now-public `DisappearingMessageTimerRules` before their timestamps enter LWW state, preventing invalid future-dated updates from poisoning later valid updates. Message expiry is receipt/send-time channel state and reads no longer alter it. Group timer mutation, invitation acceptance, and relay reconciliation converge through the extended roster contract. Tests added include the required deterministic non-retroactive/LWW regression, invalid-update LWW poisoning regression, same-channel multi-owner isolation regression, plus Group V2 mutation/no-op, invitee convergence, and inbound reconciliation coverage. `Percolator.Infrastructure/Serialization/ProtobufGroupWireCodec.cs` was intentionally not edited and is incompatible with the extended `IGroupWireCodec` signature until `PROTO-INFRA-01C`.
- **Acceptance Criteria**:
  - [x] `git grep -n "ExpireAfterSeconds" -- source/Percolator.Apps.Chat/` returns **0 matches**.
  - [x] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0` (304 passed).
  - [x] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0` (222 passed).
  - [x] `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore` exits `0` (166 passed).

---

### Ticket `PROTO-CHAT-01C` — GSE Endorsement Ingestion & `TrustedEndpointValidator` URL Guard

- **Dependencies**: `PROTO-CHAT-01B`.
- **Allowed Projects to Modify**: `Percolator.Apps.Chat`, `Percolator.Apps.Chat.Tests` **ONLY**. Do **not** edit `Domain`, `PluginSdk`, `Application`, `Apps.FileTransfer`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application*`, `Percolator.Apps.Chat`, and `Percolator.Apps.Chat.Tests`.
- **Concrete Changes**:
  1. **Best-Effort GSE Ingestion in `GroupLifecycleService`**:
     - Inject `GroupSendEndorsementCoordinator` into `GroupLifecycleService`.
     - Add a small private helper `TryIngestEndorsementsAsync(ChannelId groupId, GroupSendEndorsementsResponseBytes? endorsements, ServerPublicParamsBytes? serverPublicParams, CancellationToken ct)` that delegates to `GroupSendEndorsementCoordinator.IngestEndorsementsAsync(...)`.
     - **Exact Call-Site Ordering**: Because `GroupSendEndorsementCoordinator.IngestEndorsementsAsync` reloads the group and credentials from repositories, call `TryIngestEndorsementsAsync` **immediately AFTER** the committed/reconciled `GroupChannel` and `GroupCredentials` have been saved locally (after `SaveGroupAsync` + `SaveAsync(credentials)` in `CreateGroupAsync`, `AcceptGroupInvitationAsync`, `EvictGroupMemberAsync`, `RenameGroupAsync`, `SetGroupDisappearingTimerAsync`, and after `SaveGroupAsync` in `ReconcileCommittedStateFromRelayAsync` / `ReconcileFromRelayAsync`). Skip ingestion in `DeclineGroupInvitationAsync` (the local user is leaving/declining the group).
     - Obtain `ServerPublicParamsBytes?` from the existing `AcquireAuthCredentialAsync` helper result (do not recompute midnight-aligned redemption times manually); if `endorsements` or `serverPublicParams` is null (e.g. credential acquisition failed), log a warning and return without failing the committed group operation.
     - **Failure Semantics**: Because the relay mutation is already committed when endorsements arrive, `TryIngestEndorsementsAsync` is **best-effort log-and-continue** (log a warning on ingestion error; never fail or roll back the already-committed group operation).
  2. **`TrustedEndpointValidator` URL Guard in `ChatPayloadHandler`**:
     - Inject `IRelayDirectory` into `ChatPayloadHandler` to supply the user's linked relays (`linkedRelays`) to `Percolator.PluginSdk.Security.TrustedEndpointValidator.Validate(...)`.
     - **Inbound `ProfileCapabilityDto.SourceEndpoint`**:
       - If `SourceEndpoint` is null, empty, or the legacy `"relay"` sentinel → treat as *"no remote profile endpoint provided"* (skip `TrustedEndpointValidator`, skip remote profile fetch/decrypt and `SaveSourceSnapshotAsync`, and allow step 1 routing-capability save if applicable).
       - `BlockedSsrf` → drop the capability (log warning, do not persist routing capability or fetch profile).
       - `AllowedTrusted` → proceed with existing routing capability save + profile fetch/decrypt + `SaveSourceSnapshotAsync`.
       - `RequiresUserConsent` → allow the routing-capability save (step 1) to complete so 1:1 messaging still works, then **skip remote profile fetch/decrypt and skip `SaveSourceSnapshotAsync`** (log warning; do **not** invent sentinel/empty `ProfileMetadata`).
     - **Inbound `ChatMessageDto` Attachment `BlobReference.RelayEndpointUri`**:
       - `BlockedSsrf` → **remove the entire `MediaAttachmentDto` entry from the message's `Attachments` list** (keep the rest of the message text and any other valid attachments; log warning; do not leave a dangling attachment with a null `BlobReference`).
       - `RequiresUserConsent` → store the message and attachment reference as-is without auto-fetching the blob.
  3. **Unit Tests (`Percolator.Apps.Chat.Tests`)**: Update constructor call sites in existing tests to pass `GroupSendEndorsementCoordinator` and `IRelayDirectory`. (URL guard rules are already unit-tested in `PROTO-DOM-02`; end-to-end GSE + SSRF coverage lands in `PROTO-INT-01`.)
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore` exits `0`.

---

### Ticket `PROTO-FT-01` — FileTransfer TTL Credentials, Cert-to-Peer Binding & PEX/SSRF/`RelayOnly` Hardening

- **Dependencies**: `PROTO-CHAT-01C`.
- **Allowed Projects to Modify**: `Percolator.Apps.FileTransfer`, `Percolator.Apps.FileTransfer.Tests` **ONLY**. Do **not** edit `Domain`, `PluginSdk`, `Application`, `Apps.Chat`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application*`, `Percolator.Apps.Chat*`, `Percolator.Apps.FileTransfer`, and `Percolator.Apps.FileTransfer.Tests`.
- **Concrete Changes**:
  1. **Short-Lived `RelayTransferCredential` Plumbing**:
     - Create `Percolator.Apps.FileTransfer/Ports/IRelayTransferCredentialClient.cs`:
       ```csharp
       public interface IRelayTransferCredentialClient
       {
           Task<DomainResult<RelayTransferCredential>> GetTransferCredentialAsync(
               RelayEndpoint relayEndpoint,
               PublicIdentityId ownerIdentityId,
               CancellationToken ct = default);
       }
       ```
       *(The Infrastructure adapter resolves `ILocalDeviceContext.LocalDeviceId` and `DrainToken` from `IRelayDirectory`, keeping `Percolator.Apps.FileTransfer` free of any `Percolator.Application` reference.)*
     - In `Ports/IDistributedTrackerPort.cs`: add `RelayTransferCredential? transferCredential = null` (or required parameter before `ct`) to `AnnounceAsync(...)`.
     - In `Ports/ITransferStreamPool.cs`: update `ConnectRelayPipeAsync(RelayRendezvousDescriptor rendezvous, RelayTransferCredential transferCredential, CancellationToken ct = default)`.
     - Inject `IRelayTransferCredentialClient` into `Features/TransferNegotiation/FileTransferActionHandler.cs` and `Features/Runtime/TransferSessionRuntime.cs`. Acquire a `RelayTransferCredential` before calling `_trackerPort.AnnounceAsync(...)` (in `FileTransferActionHandler` lines ~293, ~485, ~632 and `TransferSessionRuntime` line ~1489) and before `ConnectRelayPipeAsync(...)`; if credential acquisition fails, return `DomainResult.Failure(credResult.Error)`.
  2. **Cert-to-Peer Binding (`TransferSessionCoordinator.AuthenticateHandshakeAsync`)**:
     - In `Features/MultiStreamEngine/TransferSessionCoordinator.cs`: update `AuthenticateHandshakeAsync(...)` (keeping `ValueTask<bool>`) to accept `IReadOnlyDictionary<CertificateSha256, PublicIdentityId> authorizedCertToPeerMap` and `CertificateSha256 authenticatedCertSha256` (instead of flat `IReadOnlyCollection<PublicIdentityId> authorizedPeers`).
     - Dispose `stream` and return `false` unless `handshake.SessionId == expectedSessionId`, `CryptographicOperations.FixedTimeEquals(handshake.AuthToken.Span, expectedAuthToken.Span)`, and `authorizedCertToPeerMap.TryGetValue(authenticatedCertSha256, out var expectedPeerId) && expectedPeerId == handshake.SenderPeerId` (log `HANDSHAKE_CERT_PEER_MISMATCH`).
     - Populate `authorizedCertToPeerMap` from E2EE `FileTransferOffer`/`Accept`/`PeerJoin` via `ITransferSessionCertificateStore`, and ensure Group V2 eviction disconnects both direct/WebRTC and relay-pipe streams for the evicted peer.
  3. **PEX / Direct Candidate & `RelayOnly` Hardening (`PexRateLimiter.FilterAndDeduplicate`)**:
     - In `Features/SwarmCoordination/PexRateLimiter.cs`: extend `FilterAndDeduplicate(...)` with trailing optional parameters `TransportRoutingPreference routingPreference = TransportRoutingPreference.DirectPreferred, bool allowLoopbackForLan = false`:
       - If `routingPreference == TransportRoutingPreference.RelayOnly` → return `[]` immediately.
       - Reject any candidate whose `Host.Value` is **not** a valid IP literal (`!IPAddress.TryParse(candidate.Host.Value, out IPAddress? ip)` — blocks all non-IP hostnames).
       - Unconditionally reject unspecified addresses (`0.0.0.0`, `::`).
       - Reject loopback (`127.0.0.0/8`, `::1`, or IPv4-mapped `::ffff:127.x`) and link-local (`169.254.0.0/16`, `fe80::/10`, or IPv4-mapped `::ffff:169.254.x`) unless `allowLoopbackForLan` is `true`.
     - When `TransportRoutingPreference.RelayOnly` is active:
       - In `FileTransferActionHandler`: skip `_endpointDiscovery.DiscoverLocalCandidatesAsync(...)` and emit empty direct-candidate lists.
       - In `TransferSessionRuntime`: skip `ConnectDirectAsync(...)` and ignore inbound `PexPeersFrame` candidates.
  4. **SSRF / Untrusted Relay URL Guard (Exact Call Sites & Branch Behavior)**:
     - Inject `IRelayDirectory` into `Features/IngressControl/FileTransferPayloadHandler.cs` (for inbound `blob.RelayEndpointUri` at line ~151) and `Features/Runtime/TransferSessionRuntime.cs` (for inbound `signal.PipeEndpointUri` at line ~358).
     - Validate via `Percolator.PluginSdk.Security.TrustedEndpointValidator.Validate(endpointUri, linkedRelays)`:
       - `AllowedTrusted` → proceed normally.
       - `BlockedSsrf` → fail closed with `DomainError("BLOCKED_SSRF_ENDPOINT", ...)` (never dial).
       - `RequiresUserConsent` → fail closed with `DomainError("UNTRUSTED_RELAY_ENDPOINT", ...)` (never auto-connect; explicit user-approval UI is out of scope for `Apps.FileTransfer` and lands in Desktop `[DESK-10]`).
  5. **Unit Tests (`Percolator.Apps.FileTransfer.Tests`)**:
     - Update existing test doubles and call sites to compile and pass.
     - Add **2** pure invariant tests:
       1. `TransferSessionCoordinator.AuthenticateHandshakeAsync`: valid cert registered for Peer A paired with `handshake.SenderPeerId == Peer B` returns `false` and disposes `stream`.
       2. Parameterized `[TestCase]` on `PexRateLimiter.FilterAndDeduplicate`: verifies rejection of `127.0.0.1`, `::1`, `169.254.169.254`, `fe80::1`, `0.0.0.0`, `evil.example.com` (non-IP hostname), and `TransportRoutingPreference.RelayOnly` returning empty.
- **Acceptance Criteria**:
  - [ ] All 4 test projects (`Domain`, `Application`, `Apps.Chat`, `Apps.FileTransfer`) exit `0`.

---

### Ticket `PROTO-APPS-02A` — Apps Layer Self-Audit Gate

- **Dependencies**: `PROTO-FT-01`.
- **Allowed Projects to Modify**: `Percolator.Apps.Chat*`, `Percolator.Apps.FileTransfer*` **ONLY** (bug fixes only — if all checks below pass, make **zero code edits**).
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application*`, `Percolator.Apps.Chat*`, `Percolator.Apps.FileTransfer*` **ONLY**. Do **not** build `Percolator.sln`, `Percolator.Infrastructure*`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*` (expected to remain broken until Layer 4+).
- **Self-Audit Checklist (Run Exact Commands in Order)**:
  1. Zero hardcoded primary devices in `Apps.Chat` and `Apps.FileTransfer`:
     - `git grep -n "DeviceId\.Primary" -- source/Percolator.Apps.Chat/ source/Percolator.Apps.FileTransfer/` → **0 matches**.
  2. Zero retired protocol/DTO symbols in `Apps.Chat` and `Apps.FileTransfer`:
     - `git grep -n "ExpireAfterSeconds\|BlindedRoutingToken\|IHandshakeService\|MailboxRoutingTokenBytes" -- source/Percolator.Apps.Chat/ source/Percolator.Apps.FileTransfer/` → **0 matches**.
  3. Physical file hygiene (excluding `bin`/`obj`):
     - `Get-ChildItem -Path source -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and ($_.Length -eq 0 -or $_.Name -match '\.(new|bak|tmp)$') }` → **0 files**.
  4. All 4 Layer 1–3 test suites exit `0` with `0` failures:
     - `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore`
     - `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore`
     - `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore`
     - `dotnet test source/Percolator.Apps.FileTransfer.Tests/Percolator.Apps.FileTransfer.Tests.csproj --no-restore`
- **Pass Rule**: If checks 1–4 all pass, record the verification counts in `PROTO-APPS-02A` and stop (no refactoring or extra tests). If any check fails, fix only the failing item inside `Percolator.Apps.Chat*` / `Percolator.Apps.FileTransfer*` and re-run checks 1–4.
- **Implementation Outcome (DONE)**:
  - Removed hardcoded `DeviceId.Primary` fallback from FileTransfer control egress; recipient device fan-out now resolves downstream instead of assuming device 1.
  - Audit greps clean: zero `DeviceId.Primary` matches and zero retired protocol/DTO symbol matches in `Apps.Chat` / `Apps.FileTransfer`; physical file-hygiene scan returned zero files.
  - Verification: `Percolator.Domain.Tests` passed 304/304; `Percolator.Application.Tests` passed 222/222; `Percolator.Apps.Chat.Tests` passed 166/166; `Percolator.Apps.FileTransfer.Tests` passed 82/82.

---

## Layer 4: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, `Percolator.Domain.IntegrationTests`

### Ticket `PROTO-INFRA-01A` — Native `Signal.Interop` Sealed Sender/GSE & Protobuf Wire Contracts

- **Dependencies**: `PROTO-APPS-02A` (vendored `source/vendor/Signal.Interop` already exports both `GroupSendEndorsement` and `SealedSender` v1/v2).
- **Allowed Projects to Modify**: `Percolator.Infrastructure` **ONLY** — specifically `Transport/SealedWireFraming.cs` (delete), `Transport/NativeSealedSenderAdapter.cs` (create), `Security/ZkgroupCryptographyService.cs`, and the 7 `.proto` files under `Protos/` listed below. Do **not** edit endpoints, gRPC clients, SQLite, or any other project.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application*`, `Percolator.Apps.*` **ONLY**. **`Percolator.Infrastructure` is intentionally NOT expected to compile until `PROTO-INFRA-01C` completes** — do **not** run `dotnet build` on `Percolator.Infrastructure` and do **not** add temporary shims/stubs to keep old endpoints/clients compiling.
- **Zero DLL Reflection Rule**: Read `source/vendor/Signal.Interop/readme.md` for all exact `SignalCrypto.*` signatures and byte lengths (do not decompile or inspect `Signal.Interop.dll`).
- **Concrete Changes**:
  1. **Delete `Percolator.Infrastructure/Transport/SealedWireFraming.cs` & Wire Native `Signal.Interop`**:
     - **Delete** `Percolator.Infrastructure/Transport/SealedWireFraming.cs` completely (zero bespoke sealed framing, zero `VersionGroupBroadcast`, zero `EncodeGroupBroadcast`).
     - **Create** `Percolator.Infrastructure/Transport/NativeSealedSenderAdapter.cs`: thin stateless adapter wrapping `SignalCrypto.CreateServerCertificate`, `SignalCrypto.CreateSenderCertificate`, `SignalCrypto.SealedSenderEncryptV1` (`0x11`), `SignalCrypto.SealedSenderMultiRecipientEncrypt` (`0x23`), `SignalCrypto.SealedSenderParseAndSliceMrm` (`0x23` → per-recipient `0x22`), and `SignalCrypto.SealedSenderDecrypt`.
     - **Update** `Percolator.Infrastructure/Security/ZkgroupCryptographyService.cs`: implement the `IZkProofEngine` & `IZkGroupVerifier` `GroupSendEndorsement` methods (`GroupSendEndorsementDefaultExpiration`, `IssueGroupSendEndorsements`, `GetGroupSendEndorsementsResponseExpiration`, `ReceiveGroupSendEndorsements`, `CombineGroupSendEndorsements`, `RemoveGroupSendEndorsement`, `CreateGroupSendFullToken`, `VerifyGroupSendFullToken`) delegating directly to `SignalCrypto.*`.
  2. **Protobuf Contracts (`Percolator.Infrastructure/Protos/`, Hard-Break Policy: Reuse/Renumber Deleted Fields Freely; Leave `profile.proto`, `file_transfer.proto`, and `DatabaseHeader.proto` Untouched)**:
     - `Protos/authenticated_relay.proto`:
       - Replace `routing_token` with `bytes owner_identity_id` + `uint32 device_id` (+ `uint32 registration_id` on `RegisterMailboxRequest` / `PublishPreKeyBundleRequest`, keeping PQXDH fields `9`/`10`, `4`, `7`/`8`/`9`).
       - Add RPCs + request/response messages: `GetDeliveryCertificate`, `GetUploadForm`, `GetTransferRelayCredential`, `GetDeviceProvisioningCode`, `LinkDevice`, `UnlinkDevice`, `ListDevices`, `DeleteAccount`.
       - Add `bool queue_empty = 4` and `uint64 server_time_epoch_millis = 5` to `MailboxStreamServerMessage`.
       - Add `uint32 envelope_type = 4` (`1 = UNIDENTIFIED_SENDER`, `2 = PLAINTEXT_CONTENT`), `bool ephemeral = 5`, `bool urgent = 6` to `QueuedSealedEnvelopeProto`.
     - `Protos/unauthenticated_delivery.proto`:
       - Upgrade `EnqueueMailboxRequestProto` to `(bytes target_identity_id = 1, bytes delivery_token = 2, bool ephemeral = 4, bool urgent = 5, uint32 envelope_type = 6, map<uint32, DeviceEnvelopeProto> device_envelopes = 7)` where `message DeviceEnvelopeProto { uint32 registration_id = 1; bytes payload = 2; }`, returning atomic `MismatchedDevicesProto` (`repeated uint32 missing_devices`, `repeated uint32 extra_devices`, `repeated uint32 stale_devices`).
       - Add `rpc SendMultiRecipientMessage (SendMultiRecipientMessageRequestProto) returns (SendMultiRecipientMessageResponseProto)` (`bytes mrm_payload = 1; bool ephemeral = 2; bool urgent = 3; bytes group_send_token = 4;`).
       - Add `rpc FetchPreKeyBundleAnonymous (FetchPreKeyBundleAnonymousRequestProto) returns (FetchPreKeyBundleResponseProto)` (`bytes target_identity_id = 1; uint32 device_id = 2; oneof auth { bytes delivery_token = 3; bytes group_send_token = 4; }`). Omitted or wire-zero `device_id` means relay selects the account's default/primary active device bundle.
       - Add `bytes upload_token = 7` to `ProfileUploadRequestProto` and `bytes upload_token = 5` to `BlindBlobChunkProto`.
     - `Protos/anonymous_group.proto`:
       - **Delete** `SubscribeGroupStream` and `DispatchGroupMessage` RPCs and their request/response messages.
       - Add `GROUP_MUTATION_ACTION_MODIFY_TIMER = 6`.
       - Add `bytes group_send_endorsements_response` (`= 3` on `CreateGroupResponse`, `= 5` on `CommitRosterMutationResponse`, `= 4` on `FetchGroupStateResponse`).
     - `Protos/chat.proto`:
       - Remove redundant sender-ID fields matching `PROTO-CHAT-01A` and remove `expire_after_seconds` matching `PROTO-CHAT-01B`; add `ExpirationTimerUpdateProto` (`bytes channel_id = 1; optional uint32 timer_seconds = 2; uint64 timestamp_unix_ms = 3;`).
     - `Protos/group_wire.proto`:
       - Add `optional uint32 disappearing_message_timer_seconds = 3` to `GroupRosterDocument`.
     - `Protos/session.proto`:
       - Add `DecryptionErrorReceiptProto` (`bytes original_sender_id = 1; uint32 original_sender_device_id = 2; uint64 original_timestamp_unix_ms = 3; uint32 content_hint = 4; bytes channel_id = 5;`).
     - `Protos/file_transfer_tracker.proto`:
       - Add `bytes relay_transfer_credential` (`= 4` on `SwarmAnnounceRequestProto`, `= 3` on `PipeChunkProto`) matching the 32-byte `RelayTransferCredential` value object.

---

### Ticket `PROTO-INFRA-01B` — Relay Endpoints, Ephemeral Tenancy/Provisioning Stores & `AddPercolatorRelayServer`

- **Dependencies**: `PROTO-INFRA-01A`.
- **Allowed Projects to Modify**: `Percolator.Infrastructure` **ONLY** — specifically `Transport/Relay/RelayEphemeralTokenStore.cs` (create), the 5 endpoint files under `Transport/Endpoints/`, and `DependencyInjection/RelayServerServiceCollectionExtensions.cs` (create). Do **not** edit gRPC clients, `TransportDispatcher`, SQLite, or any other project.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application*`, `Percolator.Apps.*` **ONLY**. **`Percolator.Infrastructure` is intentionally NOT expected to compile until `PROTO-INFRA-01C` completes** — do **not** run `dotnet build` on `Percolator.Infrastructure` and do **not** add temporary shims/stubs for client adapters.
- **Opaque Anti-DoS Tenancy Tokens & Ephemeral Relay Store (`Transport/Relay/RelayEphemeralTokenStore.cs`, Zero Bespoke Crypto, Zero `RelaySigningKeyPair` Reuse, Zero SQLite Tables)**:
  - Create one thread-safe singleton `RelayEphemeralTokenStore` (using `IDateTimeProvider`, 10,000-entry cap per dictionary) managing:
    1. `UploadFormToken`: opaque random 32-byte **single-use** bearer token (`token → (maxBytes, expiresAtUtc)`, 15m TTL, intentionally unbound to `ACI`, removed on first consume; invalid/replayed/oversize → `UPLOAD_TOKEN_INVALID`).
    2. `RelayTransferCredential`: opaque random 32-byte **reusable** TTL bearer token (`token → expiresAtUtc`, 15m TTL, never `RelaySigningKeyPair`, rate-limited at issuance; invalid/expired → `TRANSFER_CREDENTIAL_INVALID`).
    3. `DeviceProvisioningCode`: opaque random 32-byte **single-use** provisioning code (`code → (PublicIdentityId ownerId, DateTimeOffset expiresAtUtc)`, 10m TTL, removed on first consume in `LinkDevice`).
- **Canonical Account-`IK` Proof-of-Possession Payloads (Sovereign-Relay Ownership Proof)**:
  - `RegisterMailbox` (first-time account claim): XEd25519 signature by account `IK` over `"Percolator.RegisterMailbox" || owner_identity_id(16) || device_id(be32) || registration_id(be32)`.
  - `DeleteAccount`: XEd25519 signature by account `IK` over `"Percolator.DeleteAccount" || owner_identity_id(16) || timestamp_unix_seconds(be64)` (±5 min clock skew).
- **Concrete Changes (Exact 5 Endpoint Files & DI)**:
  1. `Transport/Endpoints/AuthenticatedRelayEndpoint.cs`:
     - Authenticate all device RPCs via constant-time `(owner_identity_id, device_id, drain_token)` over TLS; verify Account-`IK` PoP on first-time `RegisterMailbox` and on `DeleteAccount`.
     - Call `RelayMailboxQueue.TryDrain(...)` for mailbox streaming; emit `queue_empty = true` when caught up and `server_time_epoch_millis` on stream frames.
     - Implement `GetDeliveryCertificate` (via `NativeSealedSenderAdapter.CreateServerCertificate` / `CreateSenderCertificate` using `RelaySigningKeyPair`), `GetUploadForm`, `GetTransferRelayCredential`, `GetDeviceProvisioningCode`, `LinkDevice`, `UnlinkDevice`, `ListDevices`, and `DeleteAccount` (purges queues, pre-keys, and device bindings).
  2. `Transport/Endpoints/UnauthenticatedDeliveryEndpoint.cs`:
     - Update `EnqueueMailbox` to call `RelayMailboxQueue.EnqueueMultiDevice(...)` and return atomic `MismatchedDevicesProto` on mismatch.
     - Implement `SendMultiRecipientMessage`: parse & slice MRM via `NativeSealedSenderAdapter.ParseAndSliceMrm(...)`, deduplicate recipient ACIs, verify `group_send_token` via `IZkGroupVerifier.VerifyGroupSendFullToken(...)` (reject with `GROUP_SEND_TOKEN_INVALID`), and enqueue each recipient's `0x22` slice.
     - Implement `FetchPreKeyBundleAnonymous` (authorizing via `delivery_token` UAK or `group_send_token`; omitted/wire-zero `device_id` selects the account's primary/default active device bundle).
     - Validate `upload_token` via `RelayEphemeralTokenStore` on `UploadProfile` and `UploadBlindBlob` (first chunk).
  3. `Transport/Endpoints/AnonymousGroupRelayEndpoint.cs`:
     - **Delete** `SubscribeGroupStream` and `DispatchGroupMessage` handlers.
     - Support `GROUP_MUTATION_ACTION_MODIFY_TIMER = 6` and issue `group_send_endorsements_response` via `IZkGroupVerifier.IssueGroupSendEndorsements(...)` on `CreateGroup`, `CommitRosterMutation`, and `FetchGroupState`.
  4. `Transport/Endpoints/ExchangeSwarmTrackerEndpoint.cs` & `Transport/Endpoints/ExchangeTransferPipeEndpoint.cs`:
     - Validate `relay_transfer_credential` via `RelayEphemeralTokenStore` on `Announce` and `OpenPipe` (first chunk); reject invalid/expired with `TRANSFER_CREDENTIAL_INVALID`.
  5. `DependencyInjection/RelayServerServiceCollectionExtensions.cs`:
     - Add canonical **`services.AddPercolatorRelayServer(...)`** registering `RelayEphemeralTokenStore`, `NativeSealedSenderAdapter`, all relay domain services/queues, and all 5 gRPC endpoints so `SimulatedRelayHost`, `TestRelayServer`, and future standalone `Percolator.RelayServer` share one composition root.

---

### Ticket `PROTO-INFRA-01C` — gRPC Clients, `TransportDispatcher` MRM, SQLite Entities & Infrastructure Tests

- **Dependencies**: `PROTO-INFRA-01B`.
- **Allowed Projects to Modify**: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, `Percolator.Domain.IntegrationTests` **ONLY**. Do **not** edit `Domain`, `PluginSdk`, `Application`, `Apps.*`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application*`, `Percolator.Apps.*`, `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, and `Percolator.Domain.IntegrationTests`. Do **not** build `Percolator.sln`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*` yet.
- **Hard-Break EF Rule**: Update EF Core entities via `IDbContextFactory<PercolatorDbContext>` — **zero EF migrations** (never inject `PercolatorDbContext` directly into repositories).
- **Concrete Changes**:
  1. **gRPC Clients (`Transport/` & `Plugins/FileTransfer/`)**:
     - Update `Transport/GrpcRelayMailboxClient.cs` and `Transport/GrpcRelayMailboxProvisioner.cs` for `(owner_identity_id, device_id, drain_token)`, `EnqueueMailbox` multi-device + `MismatchedDevicesProto`, `SendMultiRecipientMessage`, `FetchPreKeyBundleAnonymous`, Account-`IK` PoP on `RegisterMailbox`/`DeleteAccount`, and `GetDeliveryCertificate`/`GetUploadForm`/`GetDeviceProvisioningCode`/`LinkDevice`/`UnlinkDevice`/`ListDevices`/`DeleteAccount` (implementing `IUnauthenticatedRelayClient`, `IRelayAccountManagementClient`, `IRelayAnonymousPreKeyClient`, `IRelayDeliveryCertificateClient`, `IUploadFormClient`, and `IDecryptionErrorReceiptSender`).
     - Update `Transport/GrpcAnonymousGroupRelayClient.cs` (remove `SubscribeGroupStream`/`DispatchGroupMessage`, return `CreateGroupRelayResult` from `CreateGroupAsync`, and propagate `GroupSendEndorsements` on create/commit/fetch).
     - Update `Transport/GrpcProfileDeliveryClient.cs` (pass `UploadFormToken` on `UploadProfile` / `UploadBlindBlob`).
     - Update `Plugins/FileTransfer/GrpcSwarmTrackerClient.cs` and `Plugins/FileTransfer/TransferPipeTlsStreamTransport.cs` (pass `RelayTransferCredential` on `Announce` and `OpenPipe`), and create `Plugins/FileTransfer/GrpcRelayTransferCredentialClient.cs` implementing `IRelayTransferCredentialClient` (resolving `ILocalDeviceContext.LocalDeviceId` and `DrainToken` from `IRelayDirectory`).
     - Update `Adapters/PreKeyBundleProviderAdapter.cs` (enforce non-zero exact-device mismatch rejection; wire-zero/omitted `device_id` accepts relay-selected primary device).
  2. **Serializers, Unwrapper & `TransportDispatcher`**:
     - Update `Transport/SealedEnvelopeUnwrapper.cs` (`Unwrap(envelope, recipientId, relayEndpoint)` delegating to `NativeSealedSenderAdapter.Decrypt`, verifying `ServerCertificate` → `SenderCertificate` against the relay's pinned `RelaySigningPublicKey` from `IRelayDirectory`, and handling `PLAINTEXT_CONTENT` `DecryptionErrorReceiptProto`).
     - Update `Transport/TransportDispatcher.cs` (implement `SendMultiDeviceAsync` via `NativeSealedSenderAdapter.EncryptV1` + drain-time MRM via `NativeSealedSenderAdapter.MultiRecipientEncrypt` using `DeliveryCertificateProvider`, `GroupSendEndorsementCoordinator`, `IPeerDeviceRegistrationStore`, `DeliveryFlags.Disappearing`, and `DecryptionErrorContentHint`).
     - Update `Serialization/ProtobufPayloadSerializer.cs` (remove deleted sender-ID fields and `ExpireAfterSeconds`, add `ExpirationTimerUpdateDto`), `Serialization/ProtobufSessionWirePacker.cs` (add `DecryptionErrorReceiptProto`), and `Serialization/ProtobufGroupWireCodec.cs` (return the 3-tuple `(Title, Entries, DisappearingMessageTimerSeconds)` from `DecryptRoster` and serialize/deserialize `GroupRosterDocument.disappearing_message_timer_seconds`).
  3. **SQLite Entities & Client DI**:
     - Update `PeerMailboxRoutingCapability` persistence to `OwnerIdentityId` (removing `RoutingToken`).
     - Create `Persistence/Repositories/SqlitePeerDeviceRegistrationStore.cs` (using `IDbContextFactory<PercolatorDbContext>`) implementing `IPeerDeviceRegistrationStore` (keyed by `(OwnerIdentityId, PeerIdentityId, DeviceId) → RegistrationId`). Mandatory for composition because `HandshakeInitiator`, `PairwisePayloadSender`, `GroupKeyDistributionService`, and `GroupLifecycleService` all consume it.
     - Register all new Infrastructure client adapters (`IUploadFormClient`, `IDecryptionErrorReceiptSender`, `IRelayAnonymousPreKeyClient`, `IRelayDeliveryCertificateClient`, `IUnauthenticatedRelayClient`, `IRelayAccountManagementClient`, `IPeerDeviceRegistrationStore`, `IRelayTransferCredentialClient`) in the Infrastructure DI extension.
  4. **Tests**:
     - **Delete** obsolete `CoreProtoCompilationTests.cs`, `SealedEnvelopeUnwrapperTests.cs`, and the deleted `SubscribeGroupStream`/`DispatchGroupMessage` test methods in `AnonymousGroupRelayEndpointTests.cs`.
     - Update remaining `Percolator.Infrastructure.Tests` and `Percolator.Domain.IntegrationTests` to compile and pass. Do **not** add redundant wrapper unit tests for `Signal.Interop` (already 43/43 tested in `libsignal-csharp`) or gRPC endpoints (covered end-to-end in `PROTO-INT-01`).
- **Acceptance Criteria (Run Exact 6 Test Commands)**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Apps.FileTransfer.Tests/Percolator.Apps.FileTransfer.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Infrastructure.Tests/Percolator.Infrastructure.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Domain.IntegrationTests/Percolator.Domain.IntegrationTests.csproj --no-restore` exits `0`.

---

### Ticket `PROTO-INFRA-02A` — Infrastructure Layer Self-Audit Gate

- **Dependencies**: `PROTO-INFRA-01C`.
- **Allowed Projects to Modify**: `Percolator.Infrastructure*`, `Percolator.Domain.IntegrationTests` **ONLY** (bug fixes only — if all checks below pass, make **zero code edits**).
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application*`, `Percolator.Apps.*`, `Percolator.Infrastructure*`, and `Percolator.Domain.IntegrationTests` **ONLY**. Do **not** build `Percolator.sln`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*` (expected to remain broken until Layers 5–7).
- **Self-Audit Checklist (Run Exact Commands in Order)**:
  1. Zero retired framing/RPC/token symbols in `Percolator.Infrastructure`:
     - `git grep -n "SealedWireFraming\|VersionGroupBroadcast\|EncodeGroupBroadcast\|SubscribeGroupStream\|DispatchGroupMessageRequest\|BlindedRoutingToken" -- source/Percolator.Infrastructure/` → **0 matches**.
  2. Zero direct `PercolatorDbContext` injection in repositories (must use `IDbContextFactory<PercolatorDbContext>`):
     - `git grep -n "private readonly PercolatorDbContext" -- source/Percolator.Infrastructure/Persistence/Repositories/` → **0 matches**.
  3. Zero new EF migrations across `PROTO-INFRA-01A/B/C`:
     - `git log -n 5 --name-only -- source/Percolator.Infrastructure/Migrations/` → **0 files** touched by `PROTO-INFRA-01A`, `01B`, or `01C`.
  4. Physical file hygiene (excluding `bin`/`obj`):
     - `Get-ChildItem -Path source -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and ($_.Length -eq 0 -or $_.Name -match '\.(new|bak|tmp)$') }` → **0 files**.
  5. All 6 Layer 1–4 test suites exit `0` with `0` failures:
     - `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore`
     - `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore`
     - `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore`
     - `dotnet test source/Percolator.Apps.FileTransfer.Tests/Percolator.Apps.FileTransfer.Tests.csproj --no-restore`
     - `dotnet test source/Percolator.Infrastructure.Tests/Percolator.Infrastructure.Tests.csproj --no-restore`
     - `dotnet test source/Percolator.Domain.IntegrationTests/Percolator.Domain.IntegrationTests.csproj --no-restore`
- **Pass Rule**: If checks 1–5 all pass, record the verification counts in `PROTO-INFRA-02A` and stop (no refactoring or extra tests). If any check fails, fix only the failing item inside `Percolator.Infrastructure*` / `Percolator.Domain.IntegrationTests` and re-run checks 1–5.

---

## Layer 5: `Percolator.ApplicationIntegrationTests`

### Ticket `PROTO-INT-01` — Integration Harness Migration & Security Regression Suite

- **Dependencies**: `PROTO-INFRA-02A`.
- **Allowed Projects to Modify**: `Percolator.ApplicationIntegrationTests` **ONLY**. Do **not** edit `Domain`, `PluginSdk`, `Application`, `Apps.*`, `Infrastructure`, `Simulator`, or `Desktop*` without stopping to ask.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application*`, `Percolator.Apps.*`, `Percolator.Infrastructure*`, `Percolator.Domain.IntegrationTests`, and `Percolator.ApplicationIntegrationTests` **ONLY**. Do **not** build `Percolator.sln`, `Simulator`, or `Desktop*` yet.
- **Coverage Policy**: Preserve and modernize all existing integration tests; **zero** `[Ignore(...)]` or skipped tests.
- **Concrete Changes**:
  1. **Harness Migration (`Harness/`)**:
     - `Harness/TestRelayServer.cs`: delegate relay service & gRPC endpoint registration to `services.AddPercolatorRelayServer(...)` (removing manual endpoint/store wiring); expose the relay's pinned `RelaySigningPublicKey` to `TestPersonaNode` during relay linking.
     - `Harness/TestPersonaNode.cs`: **delete `DeferredAppRouter`** and delegate Application service registration to `services.AddPercolatorApplication()`, wiring the Infrastructure SQLite & gRPC client adapters (including `SqlitePeerDeviceRegistrationStore`, `GrpcRelayTransferCredentialClient`, `IUploadFormClient`, `IDecryptionErrorReceiptSender`, `IRelayAnonymousPreKeyClient`, `IRelayDeliveryCertificateClient`, `IUnauthenticatedRelayClient`, `IRelayAccountManagementClient`).
     - Update all existing tests in `Percolator.ApplicationIntegrationTests` to compile and pass against `(PublicIdentityId, DeviceId)`, `PeerInvitation` (3 fields, zero `RoutingToken`), channel-level `SetDisappearingTimerAsync`, and `GroupSendEndorsement` MRM.
  2. **New Security Regression Tests (2 Focused Test Classes)**:
     - Create `ProtocolSecurityRegressionTests.cs` covering:
       1. **Sealed Group Privacy**: Assert zero plaintext `sender_id`, `sender_public_key`, or `conversation_id` bytes in relay mailbox queues; assert tampered or wrong-recipient `GroupSendFullToken` is rejected with `GROUP_SEND_TOKEN_INVALID`.
       2. **DoS & Token Replay Protection**: Assert unauthenticated and replayed `UploadFormToken` / `RelayTransferCredential` are rejected (`UPLOAD_TOKEN_INVALID` / `TRANSFER_CREDENTIAL_INVALID`) on `UploadProfile`, `UploadBlindBlob`, `SwarmAnnounce`, and `OpenPipe`.
       3. **PEX / `RelayOnly` & Untrusted URL Guard**: Assert loopback/link-local `PexPeersFrame` / `DirectEndpointCandidate` are rejected; `RelayOnly` emits/dials zero direct candidates; unknown external `source_endpoint` / `relay_endpoint_uri` is never auto-fetched.
       4. **FileTransfer Cert-to-`SenderPeerId` Binding**: Assert a group member presenting their own valid cert while spoofing another member's `SenderPeerId` in `HandshakeFrame` is rejected (`HANDSHAKE_CERT_PEER_MISMATCH`).
     - Create `MultiDeviceAndSelfHealingIntegrationTests.cs` covering:
       1. **Multi-Device & Anti-Injection**: Link secondary `DeviceId(2)` via `GetDeviceProvisioningCode` → `LinkDevice`; assert sender triggers atomic `MismatchedDevices` (zero duplicates), fetches pre-key via `FetchPreKeyBundleAnonymous`, and delivers to both devices; assert relay-injected device with forged `SPK` signature is rejected; assert wrong-relay `SenderCertificate` is rejected; assert `UnlinkDevice` stops delivery to the removed device.
       2. **Self-Healing, Ephemeral, Channel Timer & Account Deletion**: Assert corrupted ratchet/sender-key emits rate-limited `PLAINTEXT_CONTENT` `DecryptionErrorReceipt` and auto-recovers; assert `ephemeral = true` drops when offline; assert channel-level disappearing timer expires subsequent messages non-retroactively; assert `DeleteAccount` purges queues and pre-keys.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.ApplicationIntegrationTests/Percolator.ApplicationIntegrationTests.csproj --no-restore --verbosity minimal` exits `0` with `0` failures and `0` skipped tests.

---

### Ticket `PROTO-INT-01B1` — Domain Single-Queue Port & `RelayMailboxQueue` Retirement

- **Dependencies**: `PROTO-INT-01`.
- **Rationale (Signal-Server Alignment)**: `signal-server` maintains a single account/device registry (`AccountsManager`) and a single durable message queue + live pub/sub store (`MessagesManager` + `MessageAvailabilityListener`). Running both in-memory `RelayMailboxQueue` and SQLite-backed `IRelayMailboxCapabilityStore` caused duplicate delivery on reconnect and split UAK/device state across two stores.
- **Allowed Projects to Modify**: `Percolator.Domain`, `Percolator.Domain.Tests` **ONLY**. Do **not** edit `Infrastructure`, `Application`, `Apps.*`, or tests outside `Percolator.Domain.Tests`.
- **Must Compile & Pass Testing**: `Percolator.Domain`, `Percolator.Domain.Tests` **ONLY**. (`Percolator.Infrastructure*` is intentionally broken until `PROTO-INT-01B2` / `01B3`.)
- **Concrete Changes**:
  1. **Extend `Percolator.Domain/Delivery/Ports/IRelayMailboxCapabilityStore.cs`** with 6 explicit methods:
     - `ValueTask<DomainResult> RegisterDeviceAsync(RelayDeviceAccountId account, RegistrationId registrationId, DeliveryToken accountUak, DrainToken drainToken, DrainToken? existingDrainToken = null, CancellationToken ct = default);`
     - `ValueTask<DomainResult> LinkDeviceAsync(PublicIdentityId ownerIdentityId, DeviceId newDeviceId, RegistrationId newRegistrationId, DrainToken newDrainToken, CancellationToken ct = default);`
     - `ValueTask<DomainResult> UnlinkDeviceAsync(RelayDeviceAccountId account, CancellationToken ct = default);`
     - `ValueTask<IReadOnlyList<(DeviceId DeviceId, RegistrationId RegistrationId)>> ListDevicesAsync(PublicIdentityId ownerIdentityId, CancellationToken ct = default);`
     - `ValueTask DeleteAccountAsync(PublicIdentityId ownerIdentityId, CancellationToken ct = default);`
     - `ValueTask<DomainResult<MismatchedDeviceSet?>> EnqueueMultiDeviceAsync(PublicIdentityId targetIdentityId, DeliveryToken presentedUak, IReadOnlyDictionary<DeviceId, (RegistrationId RegistrationId, MailboxEnvelope Envelope)> deviceEnvelopes, long maxMailboxBytes, bool ephemeral, CancellationToken ct = default);`
  2. **Delete** `Percolator.Domain/Delivery/Hosting/RelayMailboxQueue.cs` and `Percolator.Domain.Tests/Delivery/RelayMailboxQueueTests.cs`.
- **Acceptance Criteria**:
  - [ ] `git grep -n "RelayMailboxQueue" -- source/Percolator.Domain/ source/Percolator.Domain.Tests/` returns **0 matches** (excluding `unit-testing.md` / doc comments).
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore --verbosity minimal` exits `0`.

---

### Ticket `PROTO-INT-01B2` — SQLite Single-Queue Store & Invariant Tests

- **Dependencies**: `PROTO-INT-01B1`.
- **Allowed Projects to Modify**: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, `Percolator.Infrastructure.Windows.Tests` **ONLY** — specifically `RelayEntities.cs`, `SqliteRelayMailboxCapabilityStore.cs`, both `FakeRelayMailboxCapabilityStore.cs` files, and `SqliteRelayMailboxCapabilityStoreTests.cs`.
- **Hard-Break EF Rule**: Use `IDbContextFactory<PercolatorDbContext>` — **zero EF migrations**.
- **Concrete Changes**:
  1. **Entity (`Persistence/Entities/RelayEntities.cs`)**: Add `public uint RegistrationId { get; set; } = 1u;` to `RelayMailboxCapabilityEntity` and `public DateTimeOffset? ExpiresAtUtc { get; set; }` to `RelayQueuedEnvelopeEntity` (if not already present).
  2. **SQLite Store (`Persistence/Repositories/SqliteRelayMailboxCapabilityStore.cs`)**: Inject `IDateTimeProvider` (non-nullable required) alongside `IDbContextFactory<PercolatorDbContext>` and implement all 6 new `IRelayMailboxCapabilityStore` methods:
     - `RegisterDeviceAsync`: validate `registrationId.IsValid` (`1..16383`, matching Signal's 14-bit registration ID); persist `(OwnerIdentityId, DeviceId, RegistrationId, DrainToken)` and update the account-wide `DeliveryToken` (UAK) across **all** registered device rows for `account.OwnerIdentityId` so `ProfileKey`/UAK rotation never leaves secondary devices with a stale UAK.
     - `LinkDeviceAsync`: validate `newRegistrationId.IsValid`; register `(ownerIdentityId, newDeviceId, newRegistrationId, newDrainToken)` while **preserving** the existing account-wide UAK from the primary device (fail with `ACCOUNT_NOT_REGISTERED` if no primary device exists; never invent a random placeholder UAK).
     - `UnlinkDeviceAsync`: removes the device's capability row and purges only that device's queued envelopes.
     - `ListDevicesAsync`: returns all active `(DeviceId, RegistrationId)` rows for `ownerIdentityId`.
     - `DeleteAccountAsync`: deletes all capability rows, authorized tokens, and queued envelopes for `ownerIdentityId` (matching `signal-server`'s `AccountsManager.delete` returning void).
     - `EnqueueMultiDeviceAsync`:
       1. Inside a **single SQLite transaction** (`BeginTransactionAsync`):
          - Constant-time verify `presentedUak` (`CryptographicOperations.FixedTimeEquals`) against the account-wide UAK (`DELIVERY_TOKEN_INVALID`).
          - Load registered `(DeviceId → RegistrationId)` map for `targetIdentityId` and compute `MissingDevices`, `ExtraDevices`, `StaleDevices`.
          - If any mismatch exists, roll back / return `DomainResult<MismatchedDeviceSet?>.Success(mismatch)` with **0** database writes (atomic).
          - If exact match and `ephemeral == false`: enforce `maxMailboxBytes` (`MAILBOX_QUOTA_EXCEEDED`), persist each device's envelope (with `ExpiresAtUtc`) to `RelayQueuedEnvelopes`, and commit the transaction.
       2. **Post-commit live push**:
          - When `ephemeral == true`: push via `TryWrite` to live `SubscribeMailbox` subscribers only; if offline, drop silently and return `Success(null)` (**0** SQLite writes, zero presence leak).
          - When `ephemeral == false`: push to live `SubscribeMailbox` subscribers **only after `CommitAsync` succeeds** (preventing phantom live pushes on failed commits).
     - `GetEnvelopesAsync`: filter out (and do not deliver) any queued envelope whose `ExpiresAtUtc <= _timeProvider.UtcNow`.
  3. **Test Doubles**: Implement the 6 methods in `Percolator.Infrastructure.Tests/Fakes/FakeRelayMailboxCapabilityStore.cs` and `Percolator.Infrastructure.Windows.Tests/Fakes/FakeRelayMailboxCapabilityStore.cs`.
  4. **Invariant Tests (`Percolator.Infrastructure.Tests/Persistence/SqliteRelayMailboxCapabilityStoreTests.cs`)**: Add focused tests covering: (a) drain-auth separation (UAK cannot drain; per-device `DrainToken` can), (b) atomic `MismatchedDeviceSet` rejection (missing/extra/stale → 0 rows written), (c) `LinkDeviceAsync` preserves account UAK and `RegisterDeviceAsync` UAK rotation propagates to all linked devices, (d) `ephemeral = true` drops when offline (0 rows written) and delivers when online, (e) expired-envelope TTL filtering (`ExpiresAtUtc <= UtcNow` dropped on drain — migrated from `RelayMailboxQueueTests.cs`), and (f) `DeleteAccountAsync` purges all devices and envelopes.
- **Acceptance Criteria**:
  - [ ] `SqliteRelayMailboxCapabilityStore.cs` and both `FakeRelayMailboxCapabilityStore.cs` compile cleanly against the updated `IRelayMailboxCapabilityStore` (full test run runs after `PROTO-INT-01B3` removes `RelayMailboxQueue` from endpoints).

---

### Ticket `PROTO-INT-01B3` — Relay Endpoint Single-Queue Wiring & Anti-Shortcut Remediation

- **Dependencies**: `PROTO-INT-01B2`.
- **Allowed Projects to Modify**: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, `Percolator.Infrastructure.Windows.Tests`, `Percolator.ApplicationIntegrationTests` **ONLY**.
- **Anti-Shortcut Discipline Rule #1**: **Zero nullable required constructor parameters** (`Type? dep = null`). Every required dependency must be non-nullable with `ArgumentNullException.ThrowIfNull`, and all DI/test call sites updated explicitly.
- **Concrete Changes**:
  1. **`Transport/Endpoints/AuthenticatedRelayEndpoint.cs`**:
     - Remove `_mailboxQueue` field/parameter and remove the temporary static `_accountUaks` dictionary.
     - Route `RegisterMailbox`, `LinkDevice`, `UnlinkDevice`, `ListDevices`, and `DeleteAccount` exclusively through `_capabilityStore`.
     - In `ConnectMailboxStream`: subscribe to `_capabilityStore.SubscribeMailbox(account, liveChannel.Writer)` first, drain persisted envelopes **once** from `_capabilityStore.GetEnvelopesAsync(account)` (recording sent `QueueId`s in a `HashSet<string>`), emit `QueueEmpty = true`, and stream live pushes skipping any `QueueId` already sent during initial drain. Treat `Ack(QueueId)` for an unpersisted `ephemeral = true` envelope (`AcknowledgeEnvelopeAsync == false`) as a harmless no-op.
  2. **`Transport/Endpoints/UnauthenticatedDeliveryEndpoint.cs`**:
     - Remove `_mailboxQueue` field/parameter.
     - In `EnqueueMailbox`: delegate directly to `_capabilityStore.EnqueueMultiDeviceAsync(...)` (passing `request.Ephemeral` and `policy.MaxMailboxBytes`).
  3. **DI & Test Wiring**:
     - Remove `RelayMailboxQueue` singleton registrations from `RelayServerServiceCollectionExtensions.cs` and `InfrastructureServiceCollectionExtensions.cs`.
     - Remove `RelayMailboxQueue` arguments/registrations from `AuthenticatedRelayEndpointTests.cs`, `UnauthenticatedDeliveryEndpointTests.cs`, `RelayBlobClientTests.cs`, and `WindowsPeerGrpcTofuRoundTripTests.cs`.
  4. **Anti-Shortcut Rule #1 Remediation**:
     - Make `IPreKeyBundleProvider` non-nullable required in `TransportDispatcher` constructor; update `TransportDispatcherTests.cs` / `OutboxDispatchHostTests.cs`.
     - Make `IRelayTransferCredentialClient` non-nullable required in `GrpcSwarmTrackerClient` and `TransferPeerTransport` constructors; update any test call sites explicitly.
- **Acceptance Criteria**:
  - [ ] `git grep -n "RelayMailboxQueue\|_accountUaks" -- source/Percolator.Domain/ source/Percolator.Domain.Tests/ source/Percolator.Infrastructure/ source/Percolator.Infrastructure.Tests/ source/Percolator.Infrastructure.Windows.Tests/ source/Percolator.ApplicationIntegrationTests/` returns **0 matches**.
  - [ ] All 8 Layer 1–5 test suites exit `0` with `0` failures and `0` skipped tests (including `Percolator.ApplicationIntegrationTests` 42/42).

---

### Ticket `PROTO-INT-02A` — Integration Tests & Single-Queue Unification Self-Audit Gate

- **Dependencies**: `PROTO-INT-01`, `PROTO-INT-01B1`, `PROTO-INT-01B2`, `PROTO-INT-01B3`.
- **Allowed Projects to Modify**: `Percolator.Domain`, `Percolator.Infrastructure*`, `Percolator.ApplicationIntegrationTests` **ONLY** (bug fixes only — if all checks below pass, make **zero code edits**).
- **Must Compile & Pass Testing**: All Layer 1–5 test projects (`Percolator.Domain.Tests`, `Percolator.Application.Tests`, `Percolator.Apps.Chat.Tests`, `Percolator.Apps.FileTransfer.Tests`, `Percolator.Infrastructure.Tests`, `Percolator.Infrastructure.Windows.Tests`, `Percolator.Domain.IntegrationTests`, `Percolator.ApplicationIntegrationTests`) **ONLY**. Do **not** build `Percolator.sln`, `Simulator`, or `Desktop*` yet.
- **Self-Audit Checklist (Run Exact Commands & Critical Review in Order)**:
  1. Zero legacy router/token/skipped-test markers in `Percolator.ApplicationIntegrationTests`:
     - `git grep -n "DeferredAppRouter\|BlindedRoutingToken\|\[Ignore(" -- source/Percolator.ApplicationIntegrationTests/` → **0 matches**.
  2. Zero retired `RelayMailboxQueue` or static UAK-cache remnants across all production & test code:
     - `git grep -n "RelayMailboxQueue\|_accountUaks" -- source/Percolator.Domain/ source/Percolator.Domain.Tests/ source/Percolator.Infrastructure/ source/Percolator.Infrastructure.Tests/ source/Percolator.Infrastructure.Windows.Tests/ source/Percolator.ApplicationIntegrationTests/` → **0 matches**.
  3. Zero Anti-Shortcut Rule #1 nullable-default required dependencies in modified Infrastructure constructors (`TransportDispatcher`, `GrpcSwarmTrackerClient`, `TransferPeerTransport`, `AuthenticatedRelayEndpoint`, `UnauthenticatedDeliveryEndpoint`).
  4. **Critical Review of `PROTO-INT-01B1..01B3` Single-Queue Implementation** (manual code inspection against `signal-server`):
     - Verify `SqliteRelayMailboxCapabilityStore.EnqueueMultiDeviceAsync` performs UAK verification in constant time, computes `MissingDevices`/`ExtraDevices`/`StaleDevices` atomically, writes **0** rows on any mismatch, and drops `ephemeral = true` envelopes when no live subscriber is connected (zero SQLite writes).
     - Verify `LinkDeviceAsync` preserves the existing account-wide UAK and never overwrites it with a placeholder.
     - Verify `AuthenticatedRelayEndpoint.ConnectMailboxStream` subscribes before draining, drains from `_capabilityStore` **once**, emits `QueueEmpty = true`, and skips overlap `QueueId`s from the live channel without ever delivering an envelope twice.
     - Verify `DeleteAccountAsync` purges all device bindings, UAKs, and queued envelopes for the account.
  5. Physical file hygiene (excluding `bin`/`obj`):
     - `Get-ChildItem -Path source -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and ($_.Length -eq 0 -or $_.Name -match '\.(new|bak|tmp)$') }` → **0 files**.
  6. All 8 Layer 1–5 test suites exit `0` with `0` failures and `0` skipped tests:
     - `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore --verbosity minimal`
     - `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore --verbosity minimal`
     - `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore --verbosity minimal`
     - `dotnet test source/Percolator.Apps.FileTransfer.Tests/Percolator.Apps.FileTransfer.Tests.csproj --no-restore --verbosity minimal`
     - `dotnet test source/Percolator.Infrastructure.Tests/Percolator.Infrastructure.Tests.csproj --no-restore --verbosity minimal`
     - `dotnet test source/Percolator.Infrastructure.Windows.Tests/Percolator.Infrastructure.Windows.Tests.csproj --no-restore --verbosity minimal`
     - `dotnet test source/Percolator.Domain.IntegrationTests/Percolator.Domain.IntegrationTests.csproj --no-restore --verbosity minimal`
     - `dotnet test source/Percolator.ApplicationIntegrationTests/Percolator.ApplicationIntegrationTests.csproj --no-restore --verbosity minimal`
- **Pass Rule**: If checks 1–6 all pass, record the verification counts in `PROTO-INT-02A` and stop (no refactoring or extra tests). If any check fails, fix only the failing item and re-run checks 1–6.

---

## Layer 6: `Percolator.Simulator` & `Percolator.Simulator.Tests`

### Ticket `PROTO-SIM-01` — Simulator Hosts, Facades & Scenario Updates

- **Dependencies**: `PROTO-INT-02A`.
- **Allowed Projects to Modify**: `Percolator.Simulator`, `Percolator.Simulator.Tests` **ONLY**. Do **not** edit lower layers or `Desktop*` without stopping to ask.
- **Must Compile & Pass Testing**: `Percolator.Simulator`, `Percolator.Simulator.Tests`, and all lower layers **ONLY**. Do **not** build `Percolator.sln` or `Desktop*` yet.
- **Concrete Changes**:
  1. **Hosts & DI (`Features/RelayedChat/` & `Features/Topology/`)**:
     - `Features/RelayedChat/SimulatedRelayHost.cs`: delegate relay service & gRPC endpoint registration to `services.AddPercolatorRelayServer(...)`; expose the relay's pinned `RelaySigningPublicKey` for persona linking.
     - `Features/Topology/SimulatedPersonaHost.cs`: **delete `DeferredAppRouter`** and delegate Application service registration to `services.AddPercolatorApplication()`, wiring all Infrastructure SQLite & gRPC client adapters (including `SqlitePeerDeviceRegistrationStore`, `GrpcRelayTransferCredentialClient`, `IUploadFormClient`, `IDecryptionErrorReceiptSender`, `IRelayAnonymousPreKeyClient`, `IRelayDeliveryCertificateClient`, `IUnauthenticatedRelayClient`, `IRelayAccountManagementClient`).
  2. **Facades & Exchange Inspector (`Features/Nodes/` & `Features/ExchangeInspector/`)**:
     - Update `Features/Nodes/PersonaNodeFacade.cs`, `Features/Nodes/ExchangeNodeFacade.cs`, and Exchange Inspector read models to compile and display Account-ACI `(PublicIdentityId, DeviceId)`, `SenderCertificate`, `UploadFormToken`, `RelayTransferCredential`, and Sealed MRM with `GroupSendEndorsement` (removing all `BlindedRoutingToken` / `ExpireAfterSeconds` / `SubscribeGroupStream` references).
  3. **Scenarios (`Features/Scenarios/` & `Scenarios/`)**:
     - Update `Features/Scenarios/ScenarioRunnerService.cs` (`SendDisappearingMessageStep`) and `Scenarios/04-rich-chat-and-virtual-clock.json` to call channel-level `IChatService.SetDisappearingTimerAsync(...)` before sending messages (no per-message `ExpireAfterSeconds`).
  4. **Zero-Peeking Invariant**: Preserve all zero-peeking rules (zero `WorldState`, `_worldState`, `CreateScope(` in `Scenarios/`/`*Inspector/`, `// Passed`, `DeterministicForDirect`, or `DeferredAppRouter`).
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Simulator.Tests/Percolator.Simulator.Tests.csproj --no-restore` exits `0` with `0` failures.

---

### Ticket `PROTO-SIM-02A` — Simulator Real-Network & Zero-Peeking Gate

- **Dependencies**: `PROTO-SIM-01`.
- **Allowed Projects to Modify**: `Percolator.Simulator*` **ONLY** (bug fixes only — if all checks below pass, make **zero code edits**).
- **Must Compile & Pass Testing**: `Percolator.Simulator*` + all lower layers + all 6 headless scenarios **ONLY**. Do **not** build `Percolator.sln` or `Desktop*` yet.
- **Self-Audit Checklist (Run Exact Commands in Order)**:
  1. Run all 6 headless scenarios on Windows (`--framework net10.0-windows10.0.19041.0`) — confirm 100% pass:
     ```powershell
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/02-relayed-stealth-and-chat.json
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/03-prekey-depletion.json
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/04-rich-chat-and-virtual-clock.json
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/05-advanced-chat-and-profiles.json
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/06-group-chat-and-epochs.json
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/08-swarm-file-transfer.json
     ```
  2. Zero-peeking greps return **0 matches**:
     - `git grep -n "WorldState\|_worldState\|// Passed\|DeterministicForDirect\|DeferredAppRouter" -- source/Percolator.Simulator/` → **0 matches**.
     - `git grep -n "CreateScope(" -- source/Percolator.Simulator/Features/Scenarios/ source/Percolator.Simulator/Features/ExchangeInspector/` → **0 matches**.
  3. Physical file hygiene (excluding `bin`/`obj`):
     - `Get-ChildItem -Path source -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and ($_.Length -eq 0 -or $_.Name -match '\.(new|bak|tmp)$') }` → **0 files**.
- **Pass Rule**: If checks 1–3 all pass, record the verification results in `PROTO-SIM-02A` and stop (zero code edits).

---

## Layer 7: `Percolator.Desktop` & Full-Solution Gate

### Ticket `PROTO-DESK-01` — Desktop Verification & Full-Solution Gate

- **Dependencies**: `PROTO-SIM-02A`.
- **Allowed Projects/Files to Modify**: `Percolator.Desktop`, `Percolator.Desktop.Tests` (only if broken by upstream signature changes; otherwise no-op), **plus** deployable QMS `Design.md` files (`source/Percolator.*/spec/Design.md`) if any doc sync is needed. Do **not** edit any lower-layer C# code.
- **Must Compile & Pass Testing**: **Entire solution** (`source/Percolator.sln`) + QMS compliance script.
- **Acceptance Criteria (Run Exact Commands in Order)**:
  - [ ] `dotnet test source/Percolator.sln --no-restore --verbosity minimal` exits `0` with `0` failed tests across all projects.
  - [ ] Repo-wide code sweep (excluding `*.md` docs): `git grep -n "BlindedRoutingToken\|IHandshakeService\|VersionGroupBroadcast\|SubscribeGroupStream" -- source/ ':!*.md'` returns **0 matches**.
  - [ ] QMS Design sync: `source/.gemini/skills/qms-implementation-review-cycle/scripts/validate-qms-compliance.ps1` exits `0`.
  - [ ] Physical file hygiene (excluding `bin`/`obj`): `Get-ChildItem -Path source -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and ($_.Length -eq 0 -or $_.Name -match '\.(new|bak|tmp)$') }` returns **0 files**.
