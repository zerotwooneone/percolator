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
    A2["PROTO-APP-02: Application SenderCert, Sealed MRM (GSE), DecryptionErrorReceipt"]
    A3["PROTO-APP-03: Application Upload Tenancy"]
    A4["PROTO-APP-04A: Application Gate"]
    C1["PROTO-CHAT-01: Apps.Chat Drop Redundant Sender IDs, Channel Timers, URL Guard"]
    F1["PROTO-FT-01: Apps.FileTransfer TTL Creds, Cert-to-Peer Binding, PEX/SSRF/RelayOnly"]
    AP2["PROTO-APPS-02A: Apps.* Gate"]
    I1["PROTO-INFRA-01: Infrastructure Signal.Interop SealedSender/GSE, Protos, Endpoints, Clients & SQLite"]
    I2["PROTO-INFRA-02A: Infrastructure Gate"]
    T1["PROTO-INT-01: ApplicationIntegrationTests Harness & Security Regression Suite"]
    T2["PROTO-INT-02A: Integration Tests Gate"]
    S1["PROTO-SIM-01: Simulator Hosts, Facades & Scenarios"]
    S2["PROTO-SIM-02A: Simulator Real-Network & Hygiene Gate"]
    DK["PROTO-DESK-01: Desktop Verification (Likely No-Op) & Full-Solution Gate"]

    Q0 --> D1 --> D2 --> D3 --> A1 --> A2 --> A3 --> A4 --> C1 --> F1 --> AP2 --> I1 --> I2 --> T1 --> T2 --> S1 --> S2 --> DK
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
  3. File hygiene: `Get-ChildItem -Path source -Recurse -File | Where-Object { $_.Length -eq 0 -or $_.Name -match '\.(new|bak|tmp)$' }` returns **0 files**.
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
       - `DeleteAccountAsync(RelayEndpoint, RelayDeviceAccountId primaryAccount, DrainToken primaryDrainToken, ReadOnlyMemory<byte> ikProofSignature64, CancellationToken)` → `Task<DomainResult>`
  4. **Unit Tests (`Percolator.Application.Tests`)**: **Delete** low-value stub tests `NullRelayMailboxClientTests.cs` and `NullRelayMailboxProvisionerTests.cs`. Update remaining existing tests to compile/pass with the new signatures. Do **not** add mock-wiring tests for `MismatchedDeviceSet` fan-out (covered end-to-end in `PROTO-INT-01`).
- **Implementation Outcome (DONE — exact ports for `PROTO-INFRA-01`)**:
  - New Application ports: `IPeerDeviceRegistrationStore` (`Ports/IPeerDeviceRegistrationStore.cs`), `IRelayAnonymousPreKeyClient` (`Delivery/Ports/IRelayAnonymousPreKeyClient.cs`), `IRelayAccountManagementClient` (`Delivery/Ports/IRelayAccountManagementClient.cs`), `IHandshakeInitiator`, `IHandshakeResponder`.
  - `ITransportDispatcher`: keeps `SendAsync(OutboxJob)` for group/non-fan-out and adds `SendMultiDeviceAsync(IReadOnlyList<OutboxJob>)` → `ValueTask<DomainResult<MismatchedDeviceSet?>>`.
  - `MismatchedDeviceHealer` (`Delivery/MismatchedDeviceHealer.cs`) reconciles `Extra`/`Stale`/`Missing` devices via `IPeerDeviceRegistrationStore` (authoritative over `PeerContact.RegisteredDevices` when non-empty in `PairwisePayloadSender`).
- **Acceptance Criteria**:
  - [x] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [x] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.

---

### Ticket `PROTO-APP-02` — `SenderCertificate`, Sealed Group MRM (`GroupSendEndorsement`) & Self-Healing Decryption Error Receipts

- **Dependencies**: `PROTO-APP-01`.
- **Allowed Projects to Modify**: `Percolator.Application`, `Percolator.Application.Tests` **ONLY**. Do **not** edit `Domain`, `PluginSdk`, `Apps.*`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application`, and `Percolator.Application.Tests`.
- **Architectural Ownership Decisions (Zero Ambiguity)**:
  - **Outbox-First Drain-Time Sealing (`DEC-OUTBOX-FIRST`)**: `OutboundEgressPipeline.SendGroupBroadcastAsync` continues to encrypt the `SenderKeyMessage` (preserving encrypted inner `ChannelId` inside `GroupSessionPackageProto` / `UnidentifiedSenderMessageContent.group_id` — *"zero `ChannelId` or `Epoch` on wire"* means **zero plaintext `ChannelId`/`Epoch` in the relay-visible `SendMultiRecipientMessageRequestProto` RPC**, NOT removing encrypted inner correlation!) and persists one `OutboxJob`. Actual `SignalCrypto.SealedSenderMultiRecipientEncrypt` + `SendMultiRecipientMessageAsync` runs at drain time inside `TransportDispatcher` (`PROTO-INFRA-01`), which resolves recipient identity keys from `PeerContact.PrimaryPublicKey` first, falling back to `RatchetSession.RemoteIdentityKey` (for contactless group co-members), failing closed / skipping any member lacking both.
  - **GSE Producer Split**: `PROTO-APP-02` defines `IGroupSendEndorsementStore`, updates the anonymous group relay response records, and adds `GroupSendEndorsementCoordinator`; `PROTO-CHAT-01` wires `GroupLifecycleService` (`CreateGroup`, `AcceptGroupInvitation`, `CommitRosterMutation`, `FetchGroupState`) to call `IngestEndorsementsAsync(...)` passing `ServerPublicParamsBytes` from `IAuthCredentialStore`.
  - **Trust-Root & Certificate Plumbing**: `RelayDirectoryEntry.RelaySigningPublicKey` **IS** the native `libsignal` `trustRootPublicKey32` for that Sovereign Relay (no global hardcoded trust root; mandatory for sealed-sender verification — fail closed if missing). `ISealedEnvelopeUnwrapper.Unwrap` gains `RelayEndpoint relayEndpoint` (Infrastructure resolves `RelaySigningPublicKey` from `IRelayDirectory`), and `InboundEnvelope` gains `IdentityKey? SenderCertificateIdentityKey`, `byte ContentHint`, and `byte MessageType`.
- **Concrete Changes**:
  1. **Delivery Certificate Provider, Ingress Cert Policy & Handshake Replay Guard**:
     - Add `IRelayDeliveryCertificateClient` (`GetDeliveryCertificateAsync(RelayEndpoint, RelayDeviceAccountId, DrainToken, CancellationToken)` → `Task<DomainResult<SenderCertificateBytes>>`), **in-memory** `IDeliveryCertificateStore` (`InMemoryDeliveryCertificateStore`, keyed by `(RelayEndpoint, RelayDeviceAccountId)`, 24h TTL, refresh `< 6h`), and `DeliveryCertificateProvider` (**lazy fetch on first use** after startup via `GetOrRefreshAsync`, consumed by `TransportDispatcher` in `PROTO-INFRA-01`).
     - Update `ISealedEnvelopeUnwrapper.Unwrap` to accept `RelayEndpoint` and populate `SenderCertificateIdentityKey`, `ContentHint`, and `MessageType` on `InboundEnvelope`. In `InboundIngressPipeline`, enforce policy: for known contacts, `envelope.SenderCertificateIdentityKey == contact.PrimaryPublicKey` (else `SENDER_CERT_INVALID`); for unknown first-contact handshakes, `envelope.SenderCertificateIdentityKey == handshake.SenderIdentityKey` (then TOFU-pinned upon approval).
     - Replace `IHandshakeReplayFilter` / `MemoryHandshakeReplayFilter` with bounded in-memory handshake replay guard (10,000-entry LRU / 7-day TTL keyed by `(SenderIdentityId, InitiatorEphemeralKey)`, applied when `OneTimePreKeyId == null`; reject with `HANDSHAKE_REPLAY_DETECTED`).
  2. **`GroupSendEndorsement` Contracts & Coordinator**:
     - Add `GroupSendEndorsementsResponseBytes? GroupSendEndorsements` to `CreateGroup`, `CommitRosterMutation`, and `FetchGroupState` response records, plus **in-memory** `IGroupSendEndorsementStore` (`InMemoryGroupSendEndorsementStore`, keyed by `(ChannelId, PublicIdentityId localOwnerId)` storing `(IReadOnlyDictionary<PublicIdentityId, GroupSendEndorsementBytes> PerMember, ulong ExpirationEpochSeconds)` — zero SQLite table).
     - Add `GroupSendEndorsementCoordinator` (`IngestEndorsementsAsync`, `BuildCombinedTokenAsync` deduplicating recipient ACIs across multi-device entries and excluding self, `BuildSingleMemberTokenAsync` for single-member anonymous pre-key fetch) and register it + both in-memory stores in `AddPercolatorApplication()`.
     - Add `SendMultiRecipientMessageAsync(RelayEndpoint, ReadOnlyMemory<byte> sealedMrmPayload, GroupSendFullTokenBytes groupSendToken, DeliveryFlags, CancellationToken)` on the unauthenticated relay client port (zero `ChannelId` or `Epoch` in the RPC).
  3. **Self-Healing `DecryptionErrorReceipt` (`PLAINTEXT_CONTENT`, Best-Effort Control Path)**:
     - Add `IDecryptionErrorReceiptSender` port (`SendReceiptAsync(RelayEndpoint, PublicIdentityId recipientId, DeviceId recipientDeviceId, ChannelId channelId, DecryptionErrorReceipt receipt, CancellationToken)` — best-effort control path via `EnqueueMailbox` with `envelope_type = PLAINTEXT_CONTENT (2)` and `DeliveryFlags.Disappearing`, **not** durable outbox; wire format is `DecryptionErrorReceiptProto` in `session.proto` carrying `original_sender_id`, `original_sender_device_id`, `original_timestamp_unix_ms`, `content_hint`, `channel_id`).
     - **Emit triggers (in `InboundIngressPipeline`)**: Emit **ONLY** after sender authentication succeeds (valid `SenderCertificate` + known non-blocked contact or active group member) AND session decryption fails (`SESSION_NOT_FOUND`, ratchet/skipped-key failure, AES-GCM `DECRYPTION_FAILED`, or native SenderKey decrypt failure). **Never** emit for blocked/unknown contacts, `SENDER_CERT_INVALID`, `HANDSHAKE_REPLAY_DETECTED`, oversized payloads, or malformed outer envelopes. Rate-limit in-memory (`max 1 per (peerId, channelId)` per 60s via `IDateTimeProvider`).
     - **Recovery actions on inbound valid receipt** (ignored for blocked/unknown contacts):
       - `DecryptionErrorContentHint.Implicit` (2 — Group): trigger SKDM re-distribution to the requesting `(peerId, deviceId)` over their 1:1 channel (no original plaintext resend).
       - `DecryptionErrorContentHint.Resendable` (1 — 1:1): delete broken session via `IRatchetSessionRepository.DeleteSessionAsync`, fetch fresh bundle via `IRelayAnonymousPreKeyClient.FetchPreKeyBundleAnonymousAsync`, and initiate a fresh handshake with **no initial payload** via `IHandshakeInitiator.InitiateHandshakeAsync` (restores session only; no original plaintext resend).
  4. **Unit Tests (`Percolator.Application.Tests`)**: Add **1** deterministic TTL test (using `FakeDateTimeProvider`) for `DecryptionErrorReceipt` 60s rate-limiting. Do **not** add mock-wiring tests for MRM/GSE (covered end-to-end with real `Signal.Interop` in `PROTO-INT-01`).
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.

---

### Ticket `PROTO-APP-03` — Authenticated Upload Tenancy (`IUploadFormClient`)

- **Dependencies**: `PROTO-APP-02`.
- **Allowed Projects to Modify**: `Percolator.Application`, `Percolator.Application.Tests` **ONLY**.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application`, and `Percolator.Application.Tests`.
- **Concrete Changes**:
  1. Add `IUploadFormClient.cs` (`GetUploadFormAsync(RelayEndpoint, RelayDeviceAccountId, DrainToken, long maxBytes, CancellationToken)` → `Task<DomainResult<UploadFormToken>>`) and require `UploadFormToken` on `IRelayBlobClient.UploadBlobAsync` (`IProfileDeliveryClient.UploadProfileAsync` was updated in `PROTO-DOM-02`).
  2. Update `Percolator.Application.Tests`.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.

---

### Ticket `PROTO-APP-04A` — Application Layer Self-Audit Gate

- **Dependencies**: `PROTO-APP-03`.
- **Allowed Projects to Modify**: `Percolator.Application*` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, and `Percolator.Application*`.
- **Self-Audit Checklist**:
  1. `git grep -n "DeviceId\.Primary" -- source/Percolator.Application/` matches ONLY `PrimaryLocalDeviceContext.cs` (and XML docs).
  2. `git grep -n "IHandshakeService\|BlindedRoutingToken" -- source/Percolator.Application/` returns **0 matches**.
  3. `git grep -n "DateTime\.UtcNow\|DateTimeOffset\.UtcNow" -- source/Percolator.Application.Tests/` returns **0 matches** (deterministic `FakeDateTimeProvider` per `unit-testing.md`).
  4. File hygiene: `Get-ChildItem -Path source -Recurse -File | Where-Object { $_.Length -eq 0 -or $_.Name -match '\.(new|bak|tmp)$' }` returns **0 files**.
  5. `Percolator.Domain.Tests` and `Percolator.Application.Tests` exit `0` with `0` failures.

---

## Layer 3: `Percolator.Apps.Chat`, `Percolator.Apps.FileTransfer` & Unit Tests

### Ticket `PROTO-CHAT-01` — Drop Redundant Sender IDs, Channel Disappearing Timers, GSE Caching & URL Guard

- **Dependencies**: `PROTO-APP-04A`.
- **Allowed Projects to Modify**: `Percolator.Apps.Chat`, `Percolator.Apps.Chat.Tests` **ONLY**. Do **not** edit `Domain`, `PluginSdk`, `Application`, `Apps.FileTransfer`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application*`, `Percolator.Apps.Chat`, and `Percolator.Apps.Chat.Tests`.
- **Concrete Changes**:
  1. Inject `ILocalDeviceContext` in `ChatService`, `ProfileSyncWorkflow`, and `ChatPayloadHandler`; switch `GroupLifecycleService` from `IHandshakeService` to `IHandshakeInitiator`.
  2. Remove redundant self-asserted sender IDs (`AuthorId`, `RequestedBy`, `ReaderId`, `DelivererId`, `InviterId`, `ResponderId`) from chat wire DTOs (`ChatMessageDto`, `EditMessageDto`, `DeleteMessageDto`, `ReactionDto`, `ReadReceiptDto`, `DeliveryReceiptDto`, `GroupInviteDto`, `GroupInviteResponseDto`); derive sender exclusively from authenticated `InboundPayloadContext.SenderIdentityId`.
  3. Remove per-message `ExpireAfterSeconds` from `ChatMessageDto`; add `ChatPayloadType.ExpirationTimerUpdate = 15` (`ExpirationTimerUpdateDto(ChannelId, uint? TimerSeconds, ulong TimestampUnixMs)`) for 1:1 (`IChatService.SetDisappearingTimerAsync`) and wire Admin-only `IGroupLifecycleService.SetGroupDisappearingTimerAsync` using the Domain `ModifyTimer` group mutation (`GroupRosterDocument` wire serialization is handled in `PROTO-INFRA-01`). Compute `ExpiresAtUnixMs` on receipt from the active channel timer (non-retroactive).
  4. Wire `GroupSendEndorsementsResponse` receipt & replace-all caching in `GroupLifecycleService` (on `CreateGroup`, `AcceptGroupInvitation`, `CommitRosterMutation`, `FetchGroupState`).
  5. Validate `ProfileCapabilityDto.SourceEndpoint` and `BlobReference.RelayEndpointUri` via `Percolator.PluginSdk.Security.TrustedEndpointValidator` (`BlockedSsrf` → drop; `RequiresUserConsent` → store without auto-fetch).
  6. **Unit Tests (`Percolator.Apps.Chat.Tests`)**: Update existing tests + add **1** deterministic test (using `FakeDateTimeProvider`) for non-retroactive receipt-based channel disappearing timer expiration. (URL guard is unit-tested in `PROTO-DOM-02`; sender auth is covered in `PROTO-INT-01`.)
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore` exits `0`.

---

### Ticket `PROTO-FT-01` — FileTransfer TTL Credentials, Cert-to-Peer Binding & PEX/SSRF/`RelayOnly` Hardening

- **Dependencies**: `PROTO-CHAT-01`.
- **Allowed Projects to Modify**: `Percolator.Apps.FileTransfer`, `Percolator.Apps.FileTransfer.Tests` **ONLY**.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application*`, `Percolator.Apps.Chat*`, `Percolator.Apps.FileTransfer`, and `Percolator.Apps.FileTransfer.Tests`.
- **Concrete Changes**:
  1. Add `IRelayTransferCredentialClient` (`Percolator.Apps.FileTransfer/Ports/IRelayTransferCredentialClient.cs`: `GetTransferCredentialAsync(RelayEndpoint, RelayDeviceAccountId, DrainToken, CancellationToken)` → `Task<DomainResult<RelayTransferCredential>>`); update `FileTransferActionHandler` to acquire a short-lived `RelayTransferCredential` and pass it into `IDistributedTrackerPort.AnnounceAsync` and `ITransferPipePort` (`OpenPipe`).
  2. In `TransferSessionCoordinator.AuthenticateHandshakeAsync`: replace flat allowed-cert set with `Dictionary<CertificateSha256, PublicIdentityId>` populated from E2EE `FileTransferOffer`/`Accept`/`PeerJoin`; reject with `HANDSHAKE_CERT_PEER_MISMATCH` unless `certToPeerMap[authenticatedCertSha256] == handshake.SenderPeerId`; disconnect both WebRTC and `TransferPipe` streams on Group V2 eviction.
  3. Block loopback (`127.0.0.0/8`, `::1`), link-local (`169.254.0.0/16`, `fe80::/10`), and non-IP hostnames on inbound `DirectEndpointCandidate` and `PexPeersFrame` unless explicit LAN mode is enabled; suppress all direct/PEX emission and dialing in `RelayOnly` mode.
  4. Validate `relay_endpoint_uri` / `pipe_endpoint_uri` via `Percolator.PluginSdk.Security.TrustedEndpointValidator` (`BlockedSsrf` → reject; `RequiresUserConsent` → refuse auto-connect without explicit approval).
  5. **Unit Tests (`Percolator.Apps.FileTransfer.Tests`)**: Update existing tests + add **2** pure invariant tests: `TransferSessionCoordinator.AuthenticateHandshakeAsync` (`HANDSHAKE_CERT_PEER_MISMATCH`) and parameterized `[TestCase]` PEX loopback/link-local/`RelayOnly` filtering.
- **Acceptance Criteria**:
  - [ ] All 4 test projects (`Domain`, `Application`, `Apps.Chat`, `Apps.FileTransfer`) exit `0`.

---

### Ticket `PROTO-APPS-02A` — Apps Layer Self-Audit Gate

- **Dependencies**: `PROTO-FT-01`.
- **Allowed Projects to Modify**: `Percolator.Apps.Chat*`, `Percolator.Apps.FileTransfer*` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application*`, `Percolator.Apps.Chat*`, `Percolator.Apps.FileTransfer*`.
- **Self-Audit Checklist**:
  1. `git grep -n "DeviceId\.Primary" -- source/Percolator.Apps.Chat/` returns **0 matches**.
  2. `git grep -n "ExpireAfterSeconds\|BlindedRoutingToken\|IHandshakeService" -- source/Percolator.Apps.Chat/ source/Percolator.Apps.FileTransfer/` returns **0 matches**.
  3. File hygiene: `Get-ChildItem -Path source -Recurse -File | Where-Object { $_.Length -eq 0 -or $_.Name -match '\.(new|bak|tmp)$' }` returns **0 files**.
  4. All 4 test projects exit `0` with `0` failures.

---

## Layer 4: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, `Percolator.Domain.IntegrationTests`

### Ticket `PROTO-INFRA-01` — Native `Signal.Interop` Sealed Sender/GSE, Protos, Endpoints, Clients & SQLite

- **Dependencies**: `PROTO-APPS-02A` (vendored `source/vendor/Signal.Interop` already exports both `GroupSendEndorsement` and `SealedSender` v1/v2).
- **Allowed Projects to Modify**: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, `Percolator.Domain.IntegrationTests` **ONLY**. Do **not** edit `Domain`, `PluginSdk`, `Application`, `Apps.*`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.PluginSdk`, `Percolator.Application*`, `Percolator.Apps.*`, `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, and `Percolator.Domain.IntegrationTests`.
- **Zero DLL Reflection & Hard-Break Rules**: Read `source/vendor/Signal.Interop/readme.md` for all `SignalCrypto.*` signatures. Update EF Core entities via `IDbContextFactory<PercolatorDbContext>` — **zero EF migrations**.
- **Opaque Anti-DoS Tenancy Tokens & Ephemeral Relay Stores (Zero Bespoke Crypto, Zero `RelaySigningKeyPair` Reuse, Zero SQLite Tables)**:
  - `UploadFormToken`: Relay issues an **opaque random 32-byte single-use bearer token** stored in a bounded 15m TTL in-memory dictionary (`token → (maxBytes, expiresAtUtc)`), intentionally unbound to `ACI` for upload privacy and removed on first use; reject invalid/replayed/oversize with `UPLOAD_TOKEN_INVALID`.
  - `RelayTransferCredential`: Relay issues an **opaque random 32-byte TTL bearer token** stored in a bounded 15m TTL in-memory dictionary (reusable within its 15m TTL for multiple chunks/announces; never `RelaySigningKeyPair`), rate-limited at issuance; reject invalid/expired with `TRANSFER_CREDENTIAL_INVALID`.
  - `DeviceProvisioningCode`: Relay issues a short-lived single-use random provisioning code stored in a bounded 10m TTL in-memory dictionary (`code → (PublicIdentityId ownerId, DateTimeOffset expiresAtUtc)`), removed on first use in `LinkDevice`.
- **Canonical Account-`IK` Proof-of-Possession Payloads (Sovereign-Relay Ownership Proof)**:
  - `RegisterMailbox` (first-time account claim): XEd25519 signature by account `IK` over `"Percolator.RegisterMailbox" || owner_identity_id(16) || device_id(be32) || registration_id(be32)`.
  - `DeleteAccount`: XEd25519 signature by account `IK` over `"Percolator.DeleteAccount" || owner_identity_id(16) || timestamp_unix_seconds(be64)` (±5 min clock skew).
- **Concrete Changes**:
  1. **Delete `SealedWireFraming.cs` Bespoke Crypto & Wire Native `Signal.Interop`**:
     - Replace `SealedWireFraming` with a thin adapter delegating directly to `SignalCrypto.CreateServerCertificate`, `CreateSenderCertificate`, `SealedSenderEncryptV1` (`0x11`), `SealedSenderMultiRecipientEncrypt` (`0x23`), `SealedSenderParseAndSliceMrm` (`0x23` → per-recipient `0x22`), and `SealedSenderDecrypt` (zero `VersionGroupBroadcast`!).
     - Implement `IZkProofEngine` & `IZkGroupVerifier` `GroupSendEndorsement` methods in `ZkgroupCryptographyService.cs` delegating directly to `SignalCrypto.*GroupSend*`.
  2. **Protobuf Contracts (`Percolator.Infrastructure/Protos/`, Hard-Break Policy: Reuse/Renumber Deleted Fields Freely)**:
     - `authenticated_relay.proto`: Replace `routing_token` with `bytes owner_identity_id` + `uint32 device_id` (+ `uint32 registration_id` on `RegisterMailboxRequest` / `PublishPreKeyBundleRequest`, keeping PQXDH fields `9`/`10`, `4`, `7`/`8`/`9`); add `GetDeliveryCertificate`, `GetUploadForm`, `GetTransferRelayCredential`, `GetDeviceProvisioningCode`, `LinkDevice`, `UnlinkDevice`, `ListDevices`, `DeleteAccount`; add `queue_empty = 4` and `server_time_epoch_millis = 5` to `MailboxStreamServerMessage`; add `envelope_type = 4` (`1 = UNIDENTIFIED_SENDER`, `2 = PLAINTEXT_CONTENT`), `ephemeral = 5`, `urgent = 6` to `QueuedSealedEnvelopeProto`.
     - `unauthenticated_delivery.proto`: Upgrade `EnqueueMailboxRequestProto` to `(target_identity_id = 1, delivery_token = 2, ephemeral = 4, urgent = 5, envelope_type = 6, map<uint32, DeviceEnvelopeProto> device_envelopes = 7)` (each `DeviceEnvelopeProto` carries `uint32 registration_id = 1; bytes payload = 2;`) returning atomic `MismatchedDevicesProto`; add `SendMultiRecipientMessage` (`bytes mrm_payload = 1; bool ephemeral = 2; bool urgent = 3; bytes group_send_token = 4;`, deduplicating recipient ACIs before `VerifyGroupSendFullToken`, rejecting with `GROUP_SEND_TOKEN_INVALID`); add `FetchPreKeyBundleAnonymous` (`target_identity_id = 1`, `device_id = 2`, `oneof auth { bytes delivery_token = 3; bytes group_send_token = 4; }`); add `bytes upload_token = 7` to `ProfileUploadRequestProto` and `bytes upload_token = 5` to `BlindBlobChunkProto`.
     - `anonymous_group.proto`: **Delete `SubscribeGroupStream` and `DispatchGroupMessage` RPCs/messages**; add `GROUP_MUTATION_ACTION_MODIFY_TIMER = 6`; add `bytes group_send_endorsements_response` (`= 3` on `CreateGroupResponse`, `= 5` on `CommitRosterMutationResponse`, `= 4` on `FetchGroupStateResponse`).
     - `chat.proto`, `group_wire.proto` & `session.proto`: Remove redundant sender-ID fields from `chat.proto`; replace `expire_after_seconds` with `ExpirationTimerUpdateProto`; add `optional uint32 disappearing_timer_seconds = 3` to `GroupRosterDocument`; add `DecryptionErrorReceiptProto` (`original_sender_id`, `original_sender_device_id`, `original_timestamp_unix_ms`, `content_hint`, `channel_id`) to `session.proto`.
     - `file_transfer_tracker.proto`: Add `string relay_transfer_credential` (`= 4` on `SwarmAnnounceRequestProto`, `= 3` on `PipeChunkProto`).
  3. **Endpoints, gRPC Clients, `TransportDispatcher`, DI & SQLite**:
     - Update all 5 endpoints, gRPC clients, `ProtobufPayloadSerializer`, `ProtobufSessionWirePacker`, `TransportDispatcher`, `PreKeyBundleProviderAdapter`, and SQLite entities (`IDbContextFactory`).
     - Add canonical **`services.AddPercolatorRelayServer(...)`** (`Percolator.Infrastructure/DependencyInjection/RelayServerServiceCollectionExtensions.cs`) registering all relay services and 5 gRPC endpoints so `SimulatedRelayHost`, `TestRelayServer`, and future standalone `Percolator.RelayServer` share one composition root.
  4. **Tests**: **Delete** low-value/obsolete `CoreProtoCompilationTests.cs`, `SealedEnvelopeUnwrapperTests.cs`, and the deleted `SubscribeGroupStream`/`DispatchGroupMessage` test methods in `AnonymousGroupRelayEndpointTests.cs`. Update remaining `Percolator.Infrastructure.Tests` and `Percolator.Domain.IntegrationTests` to compile/pass. Do **not** add redundant wrapper unit tests for `Signal.Interop` (already 43/43 tested in `libsignal-csharp`) or gRPC endpoints (covered end-to-end in `PROTO-INT-01`).
- **Acceptance Criteria**:
  - [ ] All 6 test projects (`Domain`, `Application`, `Apps.Chat`, `Apps.FileTransfer`, `Infrastructure`, `Domain.IntegrationTests`) exit `0` with `0` failures.

---

### Ticket `PROTO-INFRA-02A` — Infrastructure Layer Self-Audit Gate

- **Dependencies**: `PROTO-INFRA-01`.
- **Allowed Projects to Modify**: `Percolator.Infrastructure*`, `Percolator.Domain.IntegrationTests` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: All Domain, PluginSdk, Application, Apps.*, Infrastructure, and Domain.IntegrationTests projects.
- **Self-Audit Checklist**:
  1. `git grep -n "SealedWireFraming\|VersionGroupBroadcast\|EncodeGroupBroadcast\|SubscribeGroupStream\|DispatchGroupMessageRequest\|BlindedRoutingToken" -- source/Percolator.Infrastructure/` returns **0 matches**.
  2. `git grep -n "private readonly PercolatorDbContext" -- source/Percolator.Infrastructure/Persistence/Repositories/` returns **0 matches**.
  3. Zero new EF migrations: `git log -n 3 --name-only -- source/Percolator.Infrastructure/Migrations/` returns **0 files** for `PROTO-INFRA-01`.
  4. File hygiene: `Get-ChildItem -Path source -Recurse -File | Where-Object { $_.Length -eq 0 -or $_.Name -match '\.(new|bak|tmp)$' }` returns **0 files**.
  5. All 6 test projects from `PROTO-INFRA-01` exit `0` with `0` failures.

---

## Layer 5: `Percolator.ApplicationIntegrationTests`

### Ticket `PROTO-INT-01` — Integration Harness Migration & Security Regression Suite

- **Dependencies**: `PROTO-INFRA-02A`.
- **Allowed Projects to Modify**: `Percolator.ApplicationIntegrationTests` **ONLY**. Do **not** edit `Domain`, `PluginSdk`, `Application`, `Apps.*`, `Infrastructure`, `Simulator`, or `Desktop*` without stopping to ask.
- **Must Compile & Pass Testing**: All Domain, PluginSdk, Application, Apps.*, Infrastructure, Domain.IntegrationTests, and ApplicationIntegrationTests projects.
- **Coverage Policy**: Preserve and modernize all existing tests; zero new skips.
- **Concrete Changes**:
  1. Update `Harness/TestRelayServer.cs` (delegating to `AddPercolatorRelayServer(...)`) and `Harness/TestPersonaNode.cs` (deleting `DeferredAppRouter` and delegating to `AddPercolatorApplication()`).
  2. Add focused security regression tests covering:
     - **Sealed Group Privacy**: Zero plaintext `sender_id`, `sender_public_key`, or `conversation_id` in relay mailbox queues; tampered/wrong-recipient `GroupSendFullToken` rejected.
     - **DoS & Token Replay Protection**: Unauthenticated and replayed `UploadFormToken` / `RelayTransferCredential` rejected on `UploadProfile`, `UploadBlindBlob`, `SwarmAnnounce`, and `OpenPipe`.
     - **Multi-Device & Anti-Injection**: Secondary `DeviceId(2)` triggers atomic `MismatchedDevices` (zero duplicates), fetches pre-key via `FetchPreKeyBundleAnonymous`, delivers to both devices; relay-injected device with forged `SPK` signature is rejected; wrong-relay `SenderCertificate` is rejected; `UnlinkDevice` stops delivery to removed device.
     - **PEX / `RelayOnly` & Untrusted URL Guard**: Loopback/link-local `PexPeersFrame` / `DirectEndpointCandidate` rejected; `RelayOnly` emits/dials zero direct candidates; unknown external `source_endpoint` / `relay_endpoint_uri` not auto-fetched.
     - **FileTransfer Cert-to-`SenderPeerId` Binding**: Group member presenting own valid cert while spoofing another member's `SenderPeerId` in `HandshakeFrame` rejected (`HANDSHAKE_CERT_PEER_MISMATCH`).
     - **Self-Healing, Ephemeral, Channel Timer & Account Deletion**: Corrupted ratchet/sender-key emits rate-limited `PLAINTEXT_CONTENT` `DecryptionErrorReceipt` and auto-recovers; `ephemeral = true` drops when offline; channel-level disappearing timer expires subsequent messages non-retroactively; `DeleteAccount` purges queues and pre-keys.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.ApplicationIntegrationTests/Percolator.ApplicationIntegrationTests.csproj --no-restore --verbosity minimal` exits `0` with `0` failures.

---

### Ticket `PROTO-INT-02A` — Integration Tests Self-Audit Gate

- **Dependencies**: `PROTO-INT-01`.
- **Allowed Projects to Modify**: `Percolator.ApplicationIntegrationTests` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: All Domain through ApplicationIntegrationTests projects.
- **Self-Audit Checklist**:
  1. `git grep -n "DeferredAppRouter\|BlindedRoutingToken\|\[Ignore(" -- source/Percolator.ApplicationIntegrationTests/` returns **0 matches**.
  2. File hygiene: `Get-ChildItem -Path source -Recurse -File | Where-Object { $_.Length -eq 0 -or $_.Name -match '\.(new|bak|tmp)$' }` returns **0 files**.
  3. `dotnet test source/Percolator.ApplicationIntegrationTests/Percolator.ApplicationIntegrationTests.csproj --no-restore --verbosity minimal` exits `0` with `0` failures.

---

## Layer 6: `Percolator.Simulator` & `Percolator.Simulator.Tests`

### Ticket `PROTO-SIM-01` — Simulator Hosts, Facades & Scenario Updates

- **Dependencies**: `PROTO-INT-02A`.
- **Allowed Projects to Modify**: `Percolator.Simulator`, `Percolator.Simulator.Tests` **ONLY**. Do **not** edit lower layers or `Desktop*` without stopping to ask.
- **Must Compile & Pass Testing**: `Percolator.Simulator`, `Percolator.Simulator.Tests`, and all lower layers.
- **Concrete Changes**:
  1. Update `SimulatedRelayHost.cs` (delegating to `AddPercolatorRelayServer(...)`), `SimulatedPersonaHost.cs` (deleting `DeferredAppRouter` and delegating to `AddPercolatorApplication()`), `PersonaNodeFacade.cs`, `ExchangeNodeFacade.cs`, and Exchange Inspector read models for Account-ACI `(PublicIdentityId, DeviceId)`, `SenderCertificate`, `UploadFormToken`, `RelayTransferCredential`, and Sealed MRM with `GroupSendEndorsement`.
  2. Update `ScenarioRunnerService.cs` (`SendDisappearingMessageStep`) and `Scenarios/04-rich-chat-and-virtual-clock.json` for channel-level `SetDisappearingTimerAsync`.
  3. Preserve all zero-peeking invariants.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Simulator.Tests/Percolator.Simulator.Tests.csproj --no-restore` exits `0` with `0` failures.

---

### Ticket `PROTO-SIM-02A` — Simulator Real-Network & Zero-Peeking Gate

- **Dependencies**: `PROTO-SIM-01`.
- **Allowed Projects to Modify**: `Percolator.Simulator*` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: `Percolator.Simulator*` + all lower layers + all 6 headless scenarios.
- **Self-Audit Checklist**:
  1. Run all 6 headless scenarios on Windows (`--framework net10.0-windows10.0.19041.0`) — confirm 100% pass:
     ```powershell
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/02-relayed-stealth-and-chat.json
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/03-prekey-depletion.json
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/04-rich-chat-and-virtual-clock.json
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/05-advanced-chat-and-profiles.json
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/06-group-chat-and-epochs.json
     dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/08-swarm-file-transfer.json
     ```
  2. Zero-peeking greps (`WorldState`, `_worldState`, `CreateScope(` in `Scenarios/`/`*Inspector/`, `// Passed`, `DeterministicForDirect`, `DeferredAppRouter`) all return **0 matches**.
  3. File hygiene: `Get-ChildItem -Path source -Recurse -File | Where-Object { $_.Length -eq 0 -or $_.Name -match '\.(new|bak|tmp)$' }` returns **0 files**.

---

## Layer 7: `Percolator.Desktop` & Full-Solution Gate

### Ticket `PROTO-DESK-01` — Desktop Verification (Likely No-Op) & Full-Solution Gate

- **Dependencies**: `PROTO-SIM-02A`.
- **Allowed Projects to Modify**: `Percolator.Desktop`, `Percolator.Desktop.Tests` (only if broken by upstream signature changes; otherwise no-op).
- **Must Compile & Pass Testing**: **Entire solution** (`source/Percolator.sln`) + QMS compliance script.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.sln --no-restore --verbosity minimal` exits `0` with `0` failed tests across all projects.
  - [ ] Repo-wide sweep: `git grep -n "BlindedRoutingToken\|IHandshakeService\|VersionGroupBroadcast\|SubscribeGroupStream" -- source/ -- ':!source/*.md'` returns **0 matches**.
  - [ ] QMS Design sync: deployable `Design.md` files (`Domain`, `Application`, `Apps.Chat`, `Infrastructure`) match final `PROTO-*` changes, and `source/.gemini/skills/qms-implementation-review-cycle/scripts/validate-qms-compliance.ps1` passes cleanly.
  - [ ] `Get-ChildItem -Path source -Recurse -File | Where-Object { $_.Length -eq 0 -or $_.Name -match '\.(new|bak|tmp)$' }` returns **0 files**.
