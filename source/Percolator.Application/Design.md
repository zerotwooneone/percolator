# Percolator.Application

Spec: [design-spec](../spec/design-spec.md)

## 1. Purpose and Layer Boundary

`Percolator.Application` is the core use-case orchestration and microkernel host layer. It coordinates [`Percolator.Domain`](../Percolator.Domain/Design.md) aggregates, implements the host side of [`Percolator.PluginSdk`](../Percolator.PluginSdk/Design.md), and defines the outbound ports for persistence, wire packaging, in-memory event dispatch, and network transport.

- **In Scope:** Ingress/egress ratchet pipelines, constant-time `AppId` plugin dispatch, PQXDH (`ML-KEM-1024`) handshake orchestration and signed/one-time PQ pre-key replenishment, contact consent & greeting staging, group sender key fanout & out-of-order buffering, transactional outbox coordination, CQRS write/read port definitions, in-memory event bus pub/sub port abstractions (`IEventPublisher`, `IEventSubscriber`, `IApplicationEvent`, including `GroupMemberRemovedApplicationEvent`), group wire packaging (`IGroupWireCodec`), and the `Application.Hosting` relay lifecycle subsystem — sequenced startup/shutdown workflows (`RelayStartupWorkflow`, `RelayShutdownWorkflow`, `IRelayLifecycleStep`, `LifecycleTeardown`) and their outbound host ports (`ILifecycleHandle`, `IStunResponderPort`, `IRelayOpsSnapshot`, `IBlobRootInitializer`, `IServerSecretParamsProvider`, `IExchangeRegistrationModerationService`).
- **Out of Scope:** Cryptographic math implementations, plugin-specific feature workflows (`Percolator.Apps.*`), Protobuf `.proto` compilation, SQLite/SQLCipher drivers, gRPC sockets, and UI state.

---

## 2. Architectural Invariants and Encapsulation

1. **`INV-PAYLOAD-OPACITY` (Application Payload Opacity):** The host pipeline authenticates and decrypts transport envelopes but treats inner plugin payloads as opaque byte buffers tagged by `AppId` (per [`INV-APPID-ISOLATION`](../Percolator.PluginSdk/Design.md#2-architectural-invariants-and-encapsulation)), never inspecting or mutating plugin-specific schemas.
2. **`INV-CQRS-SEPARATION` (CQRS Write vs. Read Separation):** Write commands mutate state exclusively through domain aggregates and repository ports; read queries (`IContactQueryService`, `IOutboxQueryService`, etc.) project flat, immutable read-model records directly from persistence without hydrating domain aggregates. `#cqrs-projection`
3. **`INV-CHANNEL-SERIALIZATION-GATE` (Per-Channel Concurrency Serialization):** Because cryptographic ratchets are sequential state machines, all ingress and egress pipeline steps acquire a key-scoped asynchronous lock (`IChannelConcurrencyGate`) per channel/session while allowing unrelated channels to proceed in parallel.
4. **`INV-PLAINTEXT-ZEROIZATION` (Immediate Plaintext Zeroization & Sanitized Logging):** Transient plaintext and key buffers are zeroized immediately after plugin dispatch or persistence, and logs record only sanitized metadata (identifiers, sequence numbers, byte counts)—never keys, tokens, or plaintext. `#session-lock`
5. **`INV-APP-EVENT-BUS-DECOUPLING` (Thread-Agnostic Asynchronous Pub/Sub Ports & Non-Captive Subscriptions):** Events represent immutable point-in-time facts (`IApplicationEvent`), strictly isolated from domain events (`IDomainEvent`). Event dispatching via `IEventPublisher` is asynchronous (`ValueTask`), thread-agnostic (executing on caller / pool threads), and sequential. Subscription and fault-registration mechanisms (`IEventSubscriber.Subscribe` and `RegisterFaultHandler`) must return deterministic `IDisposable` tokens to prevent captive lifetime memory leaks on singleton container scopes.

---

## 3. Key Technical Design Choices

1. **`DEC-OUTBOX-FIRST` (Always Outbox First — At-Least-Once Transactional Delivery):**
   - *Design Choice:* Every outbound message, handshake frame, or sender key distribution is atomically persisted to `IOutboxRepository` *before* network transmission is attempted. Active transport streams serve as an opportunistic fast path, with background outbox workers handling exponential-backoff retries. `#offline-delivery`
   - *Rejected Alternative:* Direct socket writes immediately after advancing a ratchet, which permanently loses messages on transient socket failure because a ratchet step cannot be rolled backward.
2. **`DEC-PRECRYPTO-REPLAY-FILTER` (Pre-Crypto Ephemeral Replay Filtering):**
   - Inbound handshake requests are checked against a sliding-window ephemeral key cache (`IReplayFilter`) *before* executing PQXDH scalar multiplications / ML-KEM-1024 decapsulation or consuming one-time pre-keys, defeating CPU and pre-key exhaustion DoS attacks at the ingress edge.
3. **`DEC-GREETING-CONSENT-STAGING` (Unapproved Contact Greeting Preservation):**
   - Inbound handshakes from unknown peers stage the initial encrypted greeting payload in a pending-consent state rather than discarding it or auto-establishing a full channel, decrypting and dispatching the greeting only after explicit local user approval. The active-group-co-member carve-out also covers `Rejected` contacts: a rejected 1:1 decision does not revoke the trust basis of a shared group's membership, so co-member senders bypass consent restaging.
4. **`DEC-OUT-OF-BAND-FAULT-ISOLATION` (Non-Recursive Out-of-Band Fault Telemetry):**
   - *Design Choice:* Trapped subscriber faults are emitted out-of-band via registered fault handlers (`RegisterFaultHandler`) rather than re-publishing error events onto the bus, mathematically preventing cyclic cascade loops (`HAZ-BUS-RECURSIVE-EVENT-STORMS`).
   - *Rejected Alternative:* Re-publishing failure events onto the main application bus (which risks infinite async cascade loops) or letting subscriber exceptions bubble to the publisher (which would disrupt calling command handlers or abort active database transactions).
5. **`DEC-GENESIS-BLOB-TENANCY` (Pre-Persistence Genesis Blob Tenancy Delegation):**
   - *Design Choice:* Group genesis avatars must be encrypted and uploaded to the target relay *before* the channel aggregate exists in the repository, because the resulting `BlobReference` is embedded in the epoch-0 ledger entry committed atomically with group creation. The normal upload path's channel-topology lookup cannot resolve a not-yet-persisted channel, so genesis uploads delegate tenancy authorization to the initiating owner: the caller supplies the target `RelayEndpoint` directly and the initiator identity, which must hold exactly one active mailbox binding on a locally registered relay matching that endpoint.
   - *Rejected Alternative:* Persisting a partial channel row before the upload (orphaned channel state if the subsequent relay commit fails) or bypassing the tenancy gate entirely for genesis uploads (any forged channel id could upload under another owner's binding). `#group-genesis`
6. **`DEC-REHANDSHAKE-SHARE-BACK` (Responder Share-Back on Fresh Peer Initiations):**
   - *Design Choice:* When a verified fresh peer initiation (new `InitiatorBaseKey`) commits on the direct pairwise path for a non-quarantined contact, the responder sends the same `IInitialHandshakePayloadProvider` share-back `AcceptRequestAsync` sends after approval, closing the initiator's cryptographic-turn activation loop (libsignal `tahini` parity: the responder holds a fully functional session and can send immediately).
   - *Rejected Alternative:* Initiator-side optimistic activation — abandons the `PendingAcceptance`/`PendingOutbound` consent semantics of `DEC-GREETING-CONSENT-STAGING`. Share-back stays approval-gated: `PendingApproval`/`Rejected`/blocked senders and group-co-member-only envelopes receive nothing. *Residual:* a lost share-back (dispatch failure, dropped relay traffic) leaves the initiator pending until either side next sends — outbound traffic re-wraps as `PreKey` while `PendingPreKey` is unacknowledged and `MaxUnacknowledgedAge` (30 days) forces re-initiation; the both-sides-silent stall is accepted rather than emitting a retry beacon.
