# Signal.Interop SOUP Specification

Spec: [soup-spec](../spec/soup-spec.md)

## 1. Component Identification and Provenance

| Property | Value |
| :--- | :--- |
| **Component Name** | `Signal.Interop` (Managed C# Wrapper) and `signal_shim.dll` / `libsignal_shim.so` (Native Rust C-ABI Bridge) |
| **Supplier / Maintainer** | `zerotwooneone` (`https://github.com/zerotwooneone/libsignal-csharp`) wrapping upstream Signal Messenger LLC (`libsignal` & `zkgroup`) |
| **Safety Classification & Rationale** | **Class C** (IEC 62304 Clause 4.3).<br/>*Rationale:* The component provides the core cryptographic engine for Curve25519/XEd25519 identity signing and X25519 Diffie-Hellman, post-quantum ML-KEM-1024 (PQXDH), Sealed Sender v1/v2 MRM, Zero-Knowledge Credential and GroupSendEndorsement verification via ZkGroup, and SenderKey multi-party group messaging. An unmitigated software failure, unhandled crash, or key-schedule corruption directly results in compromise of secret identity keys, permanent session desynchronization, or unauthorized interception of confidential user communications. |
| **Approved Version & Hash** | `1.1.0` (PQXDH + GroupSendEndorsement + Sealed Sender v1/v2)<br/>`Signal.Interop.dll` SHA-256: `E67B708716A6DCFE80ED9DF812BCC3C4928D31F5C535F9385F59BA5025261B93`<br/>`runtimes/win-x64/native/signal_shim.dll` SHA-256: `5ECBDB30B59EB5A8A38001E811AA42F1CA850196DC0ED63252CD998A1F9E00CE`<br/>`runtimes/linux-x64/native/libsignal_shim.so` SHA-256: `3CDB1E8C161B81DA166D3D67EAB2D7E206AF51BB785B7B315817085CE487F08A` |
| **License Model** | GPL-3.0 / AGPL-3.0 |
| **Delivery & Linking Format** | Pre-compiled managed assembly (`net9.0`) + unmanaged dynamic link libraries (`runtimes/win-x64/native/signal_shim.dll` and `runtimes/linux-x64/native/libsignal_shim.so` via P/Invoke C-ABI) |
| **Upstream Repository URL** | `https://github.com/zerotwooneone/libsignal-csharp` |

## 2. Hardware and Software Prerequisites

- **Supported Operating Systems & Runtimes:** Windows 10/11 64-bit (x64) with Microsoft Visual C++ 2015–2022 Redistributable (`vcruntime140.dll` / Windows Universal CRT), and Linux 64-bit (x86_64, glibc 2.35+, e.g., Ubuntu 22.04 LTS+); Microsoft .NET 9.0 / .NET 10.0 Runtime.
- **Hardware Architecture:** x86-64 (AMD64) architecture with 64-bit address space.
- **Native / Unmanaged Prerequisites:** Native dynamic libraries (`signal_shim.dll` on Windows, `libsignal_shim.so` on Linux) deployed under the `runtimes/{RID}/native/` convention in the application output directory and resolved dynamically by `Signal.Interop.NativeLibraryResolver`; unmanaged heap allocations with standard C allocator (`malloc`/`free`).

## 3. Specified Functional and Performance Capabilities

### 3.1 Active Functional & Capacity Envelope

1. **`SOUP-SIGNAL-ED25519-KEYGEN` (Deterministic Clamped Ed25519 Key Generation):** [Verify: Integration]
   The SOUP component provides allocation-free generation of 32-byte Ed25519 private keys and corresponding 32-byte public keys with native curve clamping required for Sealed Sender identity establishment.
   - *Capacity & Concurrency Constraints:* Destination spans must be exactly 32 bytes each. Function is stateless and reentrant across concurrent threads.
   - *Architectural Quarantine Adapter:* `SignalCryptoEngine` in `Percolator.Infrastructure`.

2. **`SOUP-SIGNAL-ED25519-SIGN` (Ed25519 Digital Signature Generation):** [Verify: Integration]
   The SOUP component generates 64-byte Ed25519 signatures over arbitrary non-empty message byte spans using a 32-byte clamped private key without managed heap allocation, realizing inner-payload authentication ([`FACT-SIGNAL-SEALED-SENDER-INNER-AUTHENTICATION`](../facts/signal-sealed-sender.md#2-axioms-and-platform-invariants)).
   - *Capacity & Concurrency Constraints:* Input message span must be non-empty ($\ge 1$ byte); private key must be exactly 32 bytes; signature buffer must be exactly 64 bytes. Function is stateless and thread-safe.
   - *Architectural Quarantine Adapter:* `SignalCryptoEngine` in `Percolator.Infrastructure`.

3. **`SOUP-SIGNAL-ED25519-VERIFY` (Ed25519 Signature Verification):** [Verify: Integration]
   The SOUP component validates 64-byte Ed25519 signatures against message byte spans and 32-byte public keys, returning a boolean status without throwing exceptions on cryptographic mismatch, enabling high-performance relay validation ([`FACT-CLR-EXCEPTION-HOTPATH-OVERHEAD`](../facts/platform-runtime.md#2-axioms-and-runtime-invariants)).
   - *Capacity & Concurrency Constraints:* Public key span must be 32 bytes; signature span must be 64 bytes. Function is stateless and thread-safe.
   - *Architectural Quarantine Adapter:* `SignalCryptoEngine` in `Percolator.Infrastructure`.

4. **`SOUP-SIGNAL-ZKGROUP-CREDENTIALS` (Anonymous Group Credential and Presentation Generation):** [Verify: Integration]
   The SOUP component provides Groups V2 zero-knowledge group membership proofs and anonymous profile credential presentations (`AuthCredentialWithPni`), enabling member verification without revealing long-term identity keys to untrusted group relays.
   - *Capacity & Concurrency Constraints:* Master keys are fixed at 32 bytes; anonymous presentations are bounded serialized byte arrays. Handle instances own native heap memory and must not be concurrently disposed during active operations.
   - *Architectural Quarantine Adapter:* `ZkgroupCryptographyService` in `Percolator.Infrastructure`.

5. **`SOUP-SIGNAL-SENDER-KEY` (SenderKey Ratchet Group Message Encryption):** [Verify: Integration]
   The SOUP component performs SenderKey ratchet encryption and decryption for multi-party group messaging, using VTable-based unmanaged callback structures (`SenderKeyStoreVTable`) for key state persistence and distribution record serialization.
   - *Capacity & Concurrency Constraints:* Sender device ID must fall in the Signal protocol range `[1, 127]`; UUIDs must be exactly 16 bytes. Store delegates must be pinned in memory via `GCHandle.Alloc` for the active store lifetime.
   - *Architectural Quarantine Adapter:* `SignalSenderKeyStoreAdapter` in `Percolator.Infrastructure`.

6. **`SOUP-SIGNAL-SAFE-HANDLES` (Deterministic Unmanaged Pointer Lifecycle):** [Verify: StaticAnalysis]
   All native heap pointers created by `signal_shim.dll` / `libsignal_shim.so` are encapsulated within derived `SafeHandle` instances (`GroupSecretParamsSafeHandle`, `SenderKeyRecordSafeHandle`, `GroupMasterKeySafeHandle`), ensuring zero native memory leaks upon garbage collection or explicit disposal.
   - *Architectural Quarantine Adapter:* `Percolator.Infrastructure` cryptographic services.

7. **`SOUP-SIGNAL-X25519` (Constant-Time Curve25519 Diffie-Hellman):** [Verify: Integration]
   The SOUP component provides Curve25519 key generation and constant-time X25519 Diffie-Hellman key agreement backed by `libsignal_core::curve` (`x25519-dalek`), compatible with Signal's XEd25519 signing convention over the same 32-byte Curve25519 identity keypair.
   - *Capacity & Concurrency Constraints:* All key and shared-secret spans must be exactly 32 bytes. Stateless and thread-safe.
   - *Architectural Quarantine Adapter:* `SignalCryptoEngine` in `Percolator.Infrastructure`.

8. **`SOUP-SIGNAL-MLKEM-1024` (Post-Quantum ML-KEM-1024 / Kyber-1024 for PQXDH):** [Verify: Integration]
   The SOUP component provides NIST ML-KEM-1024 key generation, encapsulation, and decapsulation backed by `libsignal_protocol::kem` (`libcrux-ml-kem`), enabling hybrid post-quantum PQXDH session establishment.
   - *Capacity & Concurrency Constraints:* Secret key = `3169` bytes, public key = `1569` bytes, ciphertext = `1568` bytes, shared secret = `32` bytes (wire-prefixed `0x08` key format matching `libsignal`). Stateless and thread-safe.
   - *Architectural Quarantine Adapter:* `SignalCryptoEngine` in `Percolator.Infrastructure`.

9. **`SOUP-SIGNAL-GROUP-SEND-ENDORSEMENT` (Anonymous Group Send Endorsements):** [Verify: Integration]
   The SOUP component provides Groups V2 `GroupSendEndorsement` issuance, client-side receipt/verification, homomorphic combination/removal, `GroupSendFullToken` derivation, and relay-side verification backed by `zkgroup::groups::GroupSendEndorsement`, authorizing anonymous group broadcasts without exposing `GroupId` or `Epoch`.
   - *Capacity & Concurrency Constraints:* Member ACIs are 16-byte UUIDs; `UuidCiphertext` entries are 65 bytes. Stateless and thread-safe.
   - *Architectural Quarantine Adapter:* `ZkgroupCryptographyService` in `Percolator.Infrastructure`.

10. **`SOUP-SIGNAL-SEALED-SENDER` (Native Signal Sealed Sender v1 `0x11` & v2 MRM `0x23`/`0x22`):** [Verify: Integration]
    The SOUP component provides `ServerCertificate` and `SenderCertificate` issuance/validation, Sealed Sender v1 (`0x11`) single-recipient encryption, Sealed Sender v2 (`0x23`) multi-recipient encryption, relay-side MRM parsing/slicing (`SealedSenderV2SentMessage::parse` $\rightarrow$ per-recipient `0x22`), and unified v1/v2 decryption backed directly by `libsignal_protocol::sealed_sender`.
    - *Capacity & Concurrency Constraints:* Curve25519 keys are 32 bytes; ACIs are 16 bytes; `DeviceId` $\in [1, 127]$; `RegistrationId` $\in [1, 16383]$. Stateless and thread-safe.
    - *Architectural Quarantine Adapter:* `Percolator.Infrastructure` sealed-sender framing and relay delivery services.

### 3.2 Unused and Prohibited Capabilities (FDA OTS Guidance §V.A.2)

1. **Server Secret Parameter Generation & Issuance:**
   - *Prohibited Functions:* `SignalCrypto.GenerateServerSecretParams`, `SignalCrypto.GetServerPublicParams`, `SignalCrypto.SerializeServerPublicParams`, `SignalCrypto.DeserializeServerPublicParams`, and `SignalCrypto.IssueAuthCredentialWithPni`.
   - *Quarantine Enforcement:* These functions exist for server-side verification and integration test fixtures. They are strictly excluded from client dependency injection. The client host container never registers or invokes these APIs, ensuring they remain dormant in client runtime binaries.
2. **Direct P/Invoke and Raw Pointer Exports:**
   - *Prohibited Functions:* Raw unmanaged C-ABI exports in `signal_shim.dll` / `libsignal_shim.so`.
   - *Quarantine Enforcement:* The domain and application layers have zero assembly references to `Signal.Interop` or the native shim binaries. All operations are strictly mediated by `ISignalCryptoEngine` and `IZkgroupCryptographyService` interfaces implemented in `Percolator.Infrastructure`.

## 4. Known Anomalies and Cybersecurity Evaluation

1. **`SOUP-SIGNAL-ANO-EMPTY-SPAN` (Null Pointer Status Code 1 on Empty Input Spans):**
   - **External Reference / Defect:** `signal_shim` Rust FFI null-check boundary enforcement.
   - **Supplier Summary:** In `signal_shim`, passing a null pointer (which C# produces when pinning `Span.Empty` or `ReadOnlySpan<byte>.Empty`) causes an immediate status code `1` (`invalid argument`) failure.
   - **Relevance & Reachability:** Reachable if the application attempts to sign or verify a 0-byte message payload without prior length checks.
   - **Safety & Security Impact:** Premature operation abort leading to transient transmission failure ([`HAZ-CRASH-STATE-DESYNC`](../RiskRegister.md#2-endpoint-availability-and-integrity-hazards)).
   - **Compensating Risk Control:** Inherent defensive validation in `SignalCryptoEngine`: input spans are validated for non-zero length before invoking `SignalCrypto.Ed25519Sign` or `SignalCrypto.Ed25519Verify`.

2. **`SOUP-SIGNAL-ANO-RAW-SEED` (RFC 8032 Raw Seed Incompatibility):**
   - **External Reference / Defect:** Upstream `libsignal` clamped Ed25519 key representation.
   - **Supplier Summary:** `SignalCrypto.Ed25519Sign` and `Ed25519Verify` expect private keys formatted and clamped by `SignalCrypto.GenerateEd25519KeyPair`. Raw 32-byte RFC 8032 test seeds passed directly will fail signature verification.
   - **Relevance & Reachability:** Reachable during test execution or if external raw seeds are injected into identity creation flows.
   - **Safety & Security Impact:** Identity verification failure and denial of communication ([`HAZ-KEY-SUBSTITUTION-MITM`](../RiskRegister.md#1-cryptographic-identity-and-privacy-hazards)).
   - **Compensating Risk Control:** Infrastructure adapters strictly generate and persist key pairs exclusively through `SignalCrypto.GenerateEd25519KeyPair`.

3. **`SOUP-SIGNAL-ANO-VTABLE-GC` (Premature Garbage Collection of Unmanaged Function Pointers):**
   - **External Reference / Defect:** CLR interop delegate lifetime management.
   - **Supplier Summary:** The function pointers in `SenderKeyStoreVTable` (`LoadSenderKey`, `StoreSenderKey`) will cause an unmanaged Access Violation (process crash) if their underlying managed delegates are collected by the CLR garbage collector while native Rust code holds the store pointer.
   - **Relevance & Reachability:** Reachable during asynchronous or long-running group message encryption/decryption cycles.
   - **Safety & Security Impact:** Abrupt process termination ([`HAZ-CRASH-STATE-DESYNC`](../RiskRegister.md#2-endpoint-availability-and-integrity-hazards)).
   - **Compensating Risk Control:** The infrastructure adapter pins all delegate references using `GCHandle.Alloc` upon VTable creation and maintains them alive until the adapter container is explicitly disposed.

4. **`SOUP-SIGNAL-ANO-HEAP-RESIDUE` (Transient Key Retention in Managed Memory):**
   - **External Reference / Defect:** CLR garbage collection lack of automatic secret erasure.
   - **Supplier Summary:** While native Rust code securely zeroes memory on drop, managed buffers passed to or returned from interop calls remain on the managed heap or stack until overwritten ([`FACT-DEAD-STORE-ELIMINATION`](../facts/platform-runtime.md#2-axioms-and-runtime-invariants)).
   - **Relevance & Reachability:** Reachable on every cryptographic signing or key derivation operation.
   - **Safety & Security Impact:** Forensic memory disclosure after session lock ([`HAZ-POST-LOCK-MEMORY-RESIDUE`](../RiskRegister.md#2-endpoint-availability-and-integrity-hazards), [`HAZ-SESSION-KEY-COMPROMISE`](../RiskRegister.md#1-cryptographic-identity-and-privacy-hazards)).
   - **Compensating Risk Control:** Infrastructure adapters utilize stack-allocated spans (`stackalloc byte[32]`) and execute `CryptographicOperations.ZeroMemory` immediately following operation completion.

5. **`SOUP-SIGNAL-ANO-PANIC-STATUS` (Unmanaged Rust Panic Handling):**
   - **External Reference / Defect:** Rust panic boundary in `signal_shim`.
   - **Supplier Summary:** Panics within upstream Rust code are caught via `catch_unwind` and translated to status code `2`, returning cleanly across the C-ABI rather than aborting the process.
   - **Relevance & Reachability:** Reachable if malformed serialized structures or unexpected states trigger internal Rust assertion panics.
   - **Safety & Security Impact:** Cryptographic operation failure.
   - **Compensating Risk Control:** `Signal.Interop` converts status code `2` into a managed `CryptographicException`, which `Percolator.Infrastructure` catches and maps to a clean `DomainResult.Failure` without unhandled crash.

## 5. Maintenance and Obsolescence Plan

- **Vulnerability Monitoring Cadence:** The engineering team reviews upstream repositories (`https://github.com/zerotwooneone/libsignal-csharp` and upstream `signalapp/libsignal`) quarterly and monitors GitHub Security Advisories and RustSec databases for reported vulnerabilities.
- **Patch Qualification & Regression Verification:** Before any updated `Signal.Interop.dll` or native bridge binary (`signal_shim.dll` or `libsignal_shim.so`) is accepted into `vendor/Signal.Interop`, the full solution test suite (`Percolator.Infrastructure.Tests`) must be executed with 100% pass rate, validating key generation, Ed25519 roundtrips, presentation generation/verification, and memory boundary sanitization.
- **Obsolescence & Deprecation Contingency:** All `Signal.Interop` functionality is quarantined behind `Percolator.Domain` port interfaces (`ISignalCryptoEngine`, `IZkgroupCryptographyService`). In the event that upstream maintenance ceases, the repository retains the complete C-ABI bindings and can recompile `signal_shim` / `libsignal_shim` directly from source or replace the infrastructure adapter with another compliant FFI binding without modifying domain core logic.
