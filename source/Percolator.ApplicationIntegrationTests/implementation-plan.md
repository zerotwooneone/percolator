# ApplicationIntegrationTests — Provider-Parity Hardening Plan

Branch: `feature/app-integration-tests` (merged into `main` through `113be8e4`;
this file is the living spec for the remaining slices).

## 0. Current State (verified against code)

- `TestRelayServer` boots/tears down through the real
  `RelayStartupWorkflow`/`RelayShutdownWorkflow` (`Harness/TestRelayServer.cs:80-111`).
- `PostgresIntegrationFixture` (`PostgresIntegrationFixture.cs`): `[SetUpFixture]`
  → `PERCOLATOR_TEST_POSTGRES_CS` else Testcontainers `postgres:17-alpine`.
  API: `PostgresIntegrationFixture.Options` (`PostgresRelayStorageOptions?`),
  `RequirePostgres()` (fails on `CI=true`, `Assert.Ignore` locally),
  `ResetAsync()` (TRUNCATEs all 13 relay tables).
- `TestRelayServer.StartAsync` already accepts
  `PostgresRelayStorageOptions? postgresOptions` and composes
  `AddPercolatorRelayPostgresPersistence` on that leg (`TestRelayServer.cs:83,187`).
- Personas reach relays over **real TCP/TLS**: `TestPersonaNode.LinkRelayAsync`
  (`Harness/TestPersonaNode.cs:295`) → `IRelayDirectory` →
  `GrpcRelayMailboxProvisioner` → `IPeerGrpcChannelFactory` →
  `relay.Endpoint` (`127.0.0.1:{KestrelPeerTransportServer.BoundPort}`).
- Provider-parameterized `[TestCase]` precedent exists:
  `Hosting/ExchangeRegistrationModerationServiceIntegrationTests.cs:21-38`
  (local `RelayPersistenceProvider { Sqlite, Postgres }` enum + `[TestCase]`).
- No `[Parallelizable]`/`LevelOfParallelism` attributes anywhere in the project —
  fixtures run sequentially, so shared-DB Postgres tests cannot interleave.
  **Do not add parallelization** — `ResetAsync` TRUNCATEs a shared DB.

**Postgres schema landmine (verified):** `relay_mailbox_capabilities` (PK
`RoutingToken`), `relay_prekeys`/`relay_pq_onetime_prekeys` (PK
`(RoutingToken, DeviceId)`), `relay_aci_identity_key_pins` (PK `Aci`) are
**not partitioned by `RelayId`** — one Postgres database models exactly one
relay. Rule: **max one Postgres relay per database, ever.**

**Harness drift (verified):** `TestRelayServer` registers
`IAuthenticatedMemberRateLimiter`/`IMailboxNotificationBroker` by interface only
(`TestRelayServer.cs:201` + `AddPercolatorRelayServer`'s `TryAdd` at
`RelayServerServiceCollectionExtensions.cs:42`), while `ServeComposition.cs:90-95`
registers the **concretes** first and forwards interfaces — so
`RelayOpsSnapshotProvider` can't see the live instances in tests. The Postgres
leg also keeps `ILocalIdentityKeyStore` + in-memory secrets
(`TestRelayServer.cs:190-191,206-208`), where production
(`AddPercolatorRelayPostgresPersistence`, comment at
`Postgres/DependencyInjection/*:36`) deliberately registers **no**
`ILocalIdentityKeyStore` and `ServeComposition` loads secrets via
`AddConfigFileRelaySecrets` (`ServeComposition.cs:136`).

## Upstream fix in place — `8b3b5a5f` merged

`fix(relay): treat pending mailbox registration as a recoverable status` is on
this branch: `IRelayMailboxProvisioner`/`GrpcRelayMailboxProvisioner` return
`DomainResult<MailboxProvisioningStatus>` (`Provisioned` vs `PendingApproval`);
`RelayDirectoryService.EnsureMailboxProvisionedAsync` leaves
`MailboxProvisionedUtc` **unset** on pending and fails with
`RELAY_REGISTRATION_PENDING_APPROVAL`. S6/S7 assert on that contract.

## 1. Work Slices

### S1 — Rewire `TestRelayServerPostgresSwitchTests` ✅ done

### S2 — Re-home misplaced infrastructure tests ✅ done

### S8a — Delete dead `Infrastructure/` dir ✅ done

### S3h — Harness alignment ✅ done (`8a19635e` + `5e94bd92` pin fix)

All edits in `Harness/TestRelayServer.cs` and `Harness/TestNetworkTopology.cs`.

**1. `TestNetworkTopology.CreateRelayAsync` (`TestNetworkTopology.cs:45-52`)**
adds an optional parameter, forwarded verbatim:

```csharp
public async Task<TestRelayServer> CreateRelayAsync(
    RelayHostingPolicy? initialPolicy = null,
    AuthenticatedMemberRateLimiterOptions? rateLimiterOptions = null,
    PostgresRelayStorageOptions? postgresOptions = null)
{
    var relay = await TestRelayServer.StartAsync(
        initialPolicy, rateLimiterOptions, postgresOptions).ConfigureAwait(false);
    ...
}
```

(Needs `using Percolator.Infrastructure.Postgres;` — already transitively used by
`TestRelayServer.cs:34`.)

**2. `PeerTransportServerOptions` passthrough.** Add
`PeerTransportServerOptions? transportOptions = null` to both `StartAsync`
(`:80`) and `ComposeAsync` (`:121`, append after `identityPin` — keep optional so
`TestRelayServerIdentityPinTests` call sites compile unchanged). Use at `:235`:

```csharp
var server = new KestrelPeerTransportServer(
    certProvider, serviceProvider, transportOptions ?? new PeerTransportServerOptions());
```

`PeerTransportServerOptions` surface (`Transport/PeerTransportServerOptions.cs`):
`BindAddress`, `MaxConcurrentConnections` (long?), `Http2`
(`MaxStreamsPerConnection`, `InitialConnectionWindowSize`,
`InitialStreamWindowSize`, `KeepAlivePingDelay`, `KeepAlivePingTimeout`),
`MaxReceiveMessageSize` (int? bytes; null → framework 4 MiB default).
`StartTransportStep` still binds `IPAddress.Loopback` — the passthrough is for
limits, not bind address.

**3. Concrete-singleton ops wiring** — mirror `ServeComposition.cs:88-95,173-177`
exactly. Replace `TestRelayServer.cs:200-201` with:

```csharp
services.AddSingleton(rateLimiterOptions ?? new AuthenticatedMemberRateLimiterOptions());
// Concretes first, interfaces forwarded — IRelayOpsSnapshot must observe the
// same live instances the endpoints resolve (ServeComposition parity).
services.AddSingleton<InMemoryAuthenticatedMemberRateLimiter>();
services.AddSingleton<IAuthenticatedMemberRateLimiter>(
    sp => sp.GetRequiredService<InMemoryAuthenticatedMemberRateLimiter>());
services.AddSingleton<InMemoryMailboxNotificationBroker>();
services.AddSingleton<IMailboxNotificationBroker>(
    sp => sp.GetRequiredService<InMemoryMailboxNotificationBroker>());
```

(The pre-existing `IMailboxNotificationBroker` `TryAdd` inside
`AddPercolatorRelayServer` at `:223` then yields.) After line 223 add:

```csharp
services.AddSingleton<IRelayOpsSnapshot>(sp => new RelayOpsSnapshotProvider(
    sp.GetRequiredService<InMemoryTransferPipeBroker>(),
    sp.GetRequiredService<InMemorySwarmTrackerRegistry>(),
    sp.GetRequiredService<InMemoryMailboxNotificationBroker>(),
    sp.GetRequiredService<InMemoryAuthenticatedMemberRateLimiter>()));
```

`RelayOpsSnapshot` record fields (`Transport/RelayOpsSnapshotProvider.cs:38-46`):
`ActivePipeCount`, `PendingPipeCount`, `ActiveSwarmCount`,
`NotificationSubscriberCount`, `DroppedLivePushCount`, `RateLimitedDropCount`.

**4. Real file-bound secrets on the Postgres leg.** Replace
`TestRelayServer.cs:158-162` key generation with
`RelayKeyMaterialGenerator.Generate()` (public,
`Infrastructure/Security/RelayKeyMaterialGenerator.cs`) once for both legs:

```csharp
var material = RelayKeyMaterialGenerator.Generate();
var relayPub = IdentityKey.FromSpan(material.SigningPublicKey);
var relayIdentityId = RelayRegistration.DeriveRelayIdentityId(relayPub);
```

(`RelayKeyMaterial` = `(byte[] SigningPrivateKey, byte[] SigningPublicKey,
byte[] ServerSecretParams)`.)

- **Sqlite leg** keeps in-memory stores — the key store ctor takes
  `EphemeralPrivateKey`, not `byte[]`, so wrap first:
  `new InMemoryRelayIdentityKeyStore(relayIdentityId,
  EphemeralPrivateKey.FromSpan(material.SigningPrivateKey), relayPub)`.
- **Postgres leg** (`:185-192`): after `AddPercolatorRelayPostgresPersistence`,
  write the three secret files into a per-relay secrets dir and register the
  real file boundary — **omit `ILocalIdentityKeyStore` and the manual
  `IRelaySigningKeyProvider` registration entirely** on this leg:

```csharp
services.AddPercolatorRelayPostgresPersistence(postgresOptions);
var secretsDir = blobDir + "-secrets";
Directory.CreateDirectory(secretsDir);
await File.WriteAllBytesAsync(Path.Combine(secretsDir, "relay_signing_private_key"), material.SigningPrivateKey);
await File.WriteAllBytesAsync(Path.Combine(secretsDir, "relay_signing_public_key"), material.SigningPublicKey);
await File.WriteAllBytesAsync(Path.Combine(secretsDir, "relay_server_secret_params"), material.ServerSecretParams);
services.AddConfigFileRelaySecrets(new RelaySecretsOptions
{
    SigningPrivateKeyFile = Path.Combine(secretsDir, "relay_signing_private_key"),
    SigningPublicKeyFile = Path.Combine(secretsDir, "relay_signing_public_key"),
    ServerSecretParamsFile = Path.Combine(secretsDir, "relay_server_secret_params"),
    // ServeEnvBinder parity: set only when the caller pinned an identity
    // (RELAYIDENTITYID equivalent) — null when Unpinned, so mismatched
    // pins still fail closed at file validation on this leg too.
    ExpectedRelayIdentityId = identityPin is RelayIdentityPin.Pinned p ? p.IdentityId : null,
});
```

After both legs consume `material.SigningPrivateKey` (key-store wrap or file
write): `CryptographicOperations.ZeroMemory(material.SigningPrivateKey);`

`AddConfigFileRelaySecrets` (`Infrastructure/Security/
RelaySecretsServiceCollectionExtensions.cs:22`) validates eagerly and registers
`IRelaySigningKeyProvider` + `IRelayServerSecretParamsProvider` — so the existing
`IServerSecretParamsProvider` adapter (`:197-198`) and
`ResolveRelayIdentityStep` (`:247-251`) are unchanged. `Directory.CreateDirectory`
the secrets dir first. Move the `ILocalIdentityKeyStore`/`IRelaySigningKeyProvider`
registrations (lines 206-208) inside the `postgresOptions is null` branch.
`BootComposition.RelaySigningPublicKey` = `relayPub`. Add a
`SecretsDirectory` (string?) field to `BootComposition` deleted in
`DisposeAsync` alongside `BlobStorageDirectory` (`:374-384`) — or point
`secretsDir` under a shared `relayRoot` and delete that once.

**Acceptance:**
- [x] All existing scenarios pass unchanged on Sqlite.
- [x] `relay.Services.GetRequiredService<IRelayOpsSnapshot>().Capture()` resolves
      and returns counters on both legs.
- [x] Postgres leg: `relay.Services.GetService<ILocalIdentityKeyStore>()` is
      **null** (INV-PG-OPERATIONAL-SCHEMA-ONLY); boot still derives the same
      `RelayIdentityId`/`RelaySigningPublicKey`.

### S3 — Provider-parameterized full-system scenarios ✅ done (`5e94bd92`)

**Mechanics (fixed):** move the `RelayPersistenceProvider` enum out of
`ExchangeRegistrationModerationServiceIntegrationTests` into
`Harness/RelayPersistenceProvider.cs` for reuse (update the moderation fixture's
usings). In each scenario test add:

```csharp
[TestCase(RelayPersistenceProvider.Sqlite)]
[TestCase(RelayPersistenceProvider.Postgres)]
public async Task ScenarioName(RelayPersistenceProvider provider)
{
    PostgresRelayStorageOptions? pg = null;
    if (provider == RelayPersistenceProvider.Postgres)
    {
        pg = PostgresIntegrationFixture.RequirePostgres();
        await PostgresIntegrationFixture.ResetAsync().ConfigureAwait(false);
    }
    await using var topology = new TestNetworkTopology();
    var relay = await topology.CreateRelayAsync(postgresOptions: pg)...
}
```

- **`FullSystemGroupAndSwarmLifecycleIntegrationTests`** (339 lines): parameterize
  the whole file's tests. Verify no Sqlite-only probes (`GetStoredOneTimePreKeysAsync`
  throws on Postgres by design — `TestRelayServer.cs:332-345`); `GetQueueDepthAsync`
  and `GetAvailableOneTimePreKeyCountAsync` are provider-agnostic (capability-store /
  repo ports).
- **`MultiDeviceAndAccountLifecycleIntegrationTests`** (137 lines): same treatment —
  the test already uses `relay.GetQueueDepthAsync` only (provider-safe).
- **`MultiRelayIsolationAndOfflineRecoveryIntegrationTests`** (55 lines): keep
  ONE `[Test]` but make it heterogeneous — `relayA = CreateRelayAsync()` (Sqlite),
  `relayB = CreateRelayAsync(postgresOptions: PostgresIntegrationFixture.RequirePostgres())`
  after `ResetAsync()`. `relayB.StopAsync()`/`RestartAsync()` are transport-only
  (`TestRelayServer.cs:301-306`) and work identically on Postgres. The rest of the
  body is unchanged. (Schema landmine forbids two Postgres relays on one DB.)

**Acceptance:**
- [x] `FullSystem` + `MultiDevice` green on both providers; Postgres legs hit real
      Testcontainers Postgres.
- [x] Heterogeneous `MultiRelay` leg green incl. Postgres-relay restart recovery.

**Notes for future readers:** shared `RelayPersistenceProvider` enum +
`TestRelayServerBootstrap.ResolvePostgresOptionsAsync` live in `Harness/`;
the moderation fixture was migrated to them. `FullSystem` keeps its
`[SetUp]`/`[TearDown]`-managed `_topology` field (not shadowed).

### S4 — `IRelayOpsSnapshot` under real gRPC traffic

New test file `Hosting/RelayOpsSnapshotIntegrationTests.cs`. Resolve
`relay.Services.GetRequiredService<IRelayOpsSnapshot>()` and assert
`Capture()` movements:

- **`NotificationSubscriberCount`**: linked personas keep `ConnectMailboxStream`
  open via `MailboxDrainService`/`DrainScheduler` (subscription at
  `AuthenticatedRelayEndpoint.cs:335`). Poll `Capture()` until
  `> 0` (stream opens async — bounded retry, ~10s); assert it drops toward 0
  after `persona.StopDrainAsync()`.
- **`RateLimitedDropCount`**: boot relay with
  `new AuthenticatedMemberRateLimiterOptions { MaxRequestsPerMinute = 2 }`
  (`Transport/InMemoryAuthenticatedMemberRateLimiter.cs:12-16`; limiter keys on
  `{memberId}:{operation}`). One linked persona bursts `FetchPreKeyBundleAsync`
  (auth via `OwnerIdentityId`+`DeviceId`+`DrainToken` in-request —
  `AuthenticatedRelayEndpoint.cs:585`; tokens from
  `IRelayDirectory.GetMailboxTokensAsync`, channel from
  `persona.Services.GetRequiredService<IPeerGrpcChannelFactory>()
  .GetOrCreateChannel(uri)` + generated
  `AuthenticatedRelayService.AuthenticatedRelayServiceClient`).
  **Required:** `TargetIdentityId` must be a valid 16-byte id (e.g. the
  caller's own `IdentityId`) — the endpoint validates its length *before*
  `TryConsumeAsync` (`AuthenticatedRelayEndpoint.cs:579-586`), so a malformed
  target gets `InvalidArgument`, not a counted drop. ≥3 calls → later calls get
  `RpcException` `ResourceExhausted` and `RateLimitedDropCount` rises.
- **`ActiveSwarmCount` / `ActivePipeCount`** — prerequisites the naive approach
  misses: `FullSystem` uses direct WebRTC ICE, so `ActivePipeCount` is always 0
  unless the relay boots with `RelayFeatureFlags.TransferPipe` (add
  `enabledFeatures: DefaultCore | SwarmTracker | TransferPipe` to the relay
  policy) **and** personas are built `.WithBlockedDirectIce()` so transfers take
  the relayed pipe path. Do NOT race a mid-transfer capture — the deterministic
  point is *after* `AcceptAndAwaitVerifiedSeedingAsync(...)` returns:
  participants remain in `TransferSessionState.Seeding` with swarm registrations
  and mTLS `OpenTransferPipe` duplex streams still held open
  (`InMemoryTransferPipeBroker`, `FileTransferBundleBuilder`). Assert
  `ActiveSwarmCount > 0 && ActivePipeCount > 0` there, then call
  `StopSeedingAndAssertCleanTeardownAsync` and assert both return to 0.

**Acceptance:**
- [ ] All four counters observed moving under real traffic — zero synthetic pokes.

### S5 — H-1 transport-limit enforcement over real TLS 1.3

New test (fits in `Hosting/` or `Harness/`): boot
`TestRelayServer.StartAsync(transportOptions: new PeerTransportServerOptions {
MaxReceiveMessageSize = 128 })`. Assert:

- A small RPC still succeeds: `IRelayMailboxProvisioner.ProbeRelayIdentityAsync`
  (32B nonce request, well under 128B).
- An oversized request is rejected on the wire: `RegisterMailbox` (~200B: 16B
  owner + 4B device + 4B reg-id + 16B delivery + 32B drain + 32B identity key +
  64B PoP + framing). Assert on the `DomainResult` — `persona.LinkRelayAsync`
  **throws** `InvalidOperationException` on failure, so drive the S6
  `ApplyForMailboxAsync`/`EnsureMailboxProvisionedAsync` helper instead and
  assert `RELAY_REGISTER_FAILED` with `ResourceExhausted` in the detail
  (`GrpcRelayMailboxProvisioner` formats `[{StatusCode}]: {Detail}`).

**Acceptance:**
- [ ] Rejection is observed client-side as `ResourceExhausted` — proving
      `ApplyTransportLimits`/`ApplyGrpcLimits` take effect through Kestrel +
      real TLS 1.3, not just config plumbing.

### S6 — P-3 lifecycle, wire-driven *(uses the `8b3b5a5f` fix — merged)*

New test file `Hosting/PendingRegistrationLifecycleIntegrationTests.cs`,
`[TestCase]` over `{Sqlite, Postgres}`.

- Relay policy:
  `new RelayHostingPolicy(registrationStrategy: RelayRegistrationStrategy.ApprovalRequired,
  autoApproveLocalhost: false, maxPendingRegistrations: 2)`
  (defaults keep `EnabledFeatures=DefaultCore`, TTL 7d — `RelayHostingPolicy.cs:77-103`).
- **Harness generalization (prerequisite — S6 does it, S7 reuses it):**
  `LinkRelayAsync`, `CreateInvitationAsync`,
  `DirectChatScenarioDriver.ConnectViaInviteUrlAsync`, and
  `TestNetworkTopology.PairPersonasAsync`/`ConnectViaInviteUrlAsync` all take a
  `TestRelayServer` today — but S7 runs `Percolator.Relay` (Program.RunAsync),
  not `TestRelayServer`, and `ApplyForMailboxAsync` alone skips the prekey
  publish (`IPreKeyMaintenanceService.EvaluateAsync(..., forced: true)` in
  `LinkRelayAsync`) that `ConnectWithInvitationAsync` needs. Generalize each to
  accept `(RelayEndpoint endpoint, PublicIdentityId relayIdentityId)` /
  `(RelayEndpoint endpoint, IdentityKey signingKey)` as appropriate, keeping
  thin `TestRelayServer` overloads that forward `relay.Endpoint`/
  `relay.RelaySigningPublicKey`/`relay.RelayIdentityId`. Then implement:
- Persona "apply" = a new `TestPersonaNode` helper
  `ApplyForMailboxAsync(RelayEndpoint endpoint, IdentityKey signingKey)`
  (generalized signature — `TestRelayServer` exposes `Endpoint`/
  `RelaySigningPublicKey`, and S7 needs the raw-endpoint form) containing the
  first three calls of `LinkRelayAsync` (`TestPersonaNode.cs:295-310`):
  `RegisterRemoteRelayAsync` → `LinkIdentityAsync` →
  `EnsureMailboxProvisionedAsync`, returning the `DomainResult` instead of
  throwing (no prekey publish — pending applicants have no capability so publish
  can't succeed anyway). Post-`8b3b5a5f`, assert the pending applicant's result
  is failure **`RELAY_REGISTRATION_PENDING_APPROVAL`** — binding unmarked,
  the intended wire-level signal.
- **DrainScheduler race (required):** `LinkIdentityAsync` publishes
  `MailboxBindingChangedEvent(Linked)` → wakes the persona's background
  `DrainScheduler` loop, which retries `EnsureMailboxProvisionedAsync` with
  backoff. Call `await persona.StopDrainAsync()` on pending applicants **before
  the pruner sweep** (or don't start drain for unapproved applicants and
  `ResumeDrainAsync` after approval) — otherwise a background retry re-inserts a
  `PendingApproval` row right before Persona 3 tests the freed quota.
  - Pending assert: `relay.Services` scope →
    `IExchangeRegistrationModerationService.GetPendingRegistrationsAsync`
    contains the applicant (row `Status=PendingApproval`).
  - 3rd applicant → `RELAY_REGISTER_FAILED` with `ResourceExhausted` in detail
    (endpoint throws `StatusCode.ResourceExhausted` at
    `AuthenticatedRelayEndpoint.cs:203-208`).
- Re-apply by pending persona: still `PendingApproval`; **single retained
  direct-DB assertion**: `repo.GetByApplicantIdentityIdAsync(id).RequestedAtUtc`
  unchanged across the two applies (proves the wire re-request hit the upsert
  conflict path, not a row refresh).
- Moderation via `IExchangeRegistrationModerationService` (relay scope,
  `Application/Hosting/IExchangeRegistrationModerationService.cs`):
  `ApproveAsync` persona 1 → persona 1 `LinkRelayAsync` completes → prekeys
  publish → `topology.PairPersonasAsync(p1, peer, relay)`-style E2EE chat works.
  `RejectAsync`/`BlockAsync` persona 2 → its next apply gets
  `StatusCode.Unavailable` (`AuthenticatedRelayEndpoint.cs:182-186` — aborted
  connection, surfaced as `RELAY_REGISTER_FAILED`/Unavailable).
- Prune: seed TTL expiry WITHOUT DB writes — construct a pruner with a
  forward-dated clock over the wire-created rows:
  `new RelayPendingRegistrationPruner(repo, eventPublisher,
  new MutableTimeProvider(now + 8d), NullLogger<>.Instance, relay.RelayIdentityId,
  TimeSpan.FromDays(7)).SweepAsync()` (ctor at
  `Infrastructure/Maintenance/RelayPendingRegistrationPruner.cs:26-46`; publisher
  = `relay.Services.GetRequiredService<IEventPublisher>()` which is the
  `InMemoryEventBus`). Add a ~10-line `MutableTimeProvider : TimeProvider` to the
  harness (the existing `TestTimeProvider` doubles are internal to
  `Percolator.Infrastructure.Tests`). Assert: stale `PendingApproval` rows gone,
  `Rejected`/`Blocked`/`Approved` rows preserved,
  `RelayPendingRegistrationsPrunedEvent` observed via `IEventSubscriber`
  subscription on the `InMemoryEventBus`.
- Freed quota: persona 3 applies after the sweep → lands `PendingApproval`.

**Acceptance:**
- [ ] Full lifecycle green on both providers; no direct repo calls except the
      documented `RequestedAtUtc` assertion.

### S7 — End-to-end `Percolator.Relay` operator + client lifecycle on Postgres

**Project wiring:** add `<InternalsVisibleTo Include="Percolator.ApplicationIntegrationTests" />`
to `Percolator.Relay/Percolator.Relay.csproj` (line 26 already has
`Percolator.Relay.Tests`) and a `ProjectReference` to `Percolator.Relay` in the
test csproj. `Program.RunAsync` is `internal static`
(`Percolator.Relay/Program.cs:49`) with signature
`RunAsync(string[] argv, IEnvVarSource env, CancellationToken ct)`;
`IEnvVarSource`/`EnvVarLookupResult`/`EnvVarPresent`/`EnvVarAbsent` are internal —
copy the 15-line `DictionaryEnvVarSource`
(`Percolator.Relay.Tests/Adapters/Environment/DictionaryEnvVarSource.cs`) into the
AppInt harness.

**Verb grammar** (`Adapters/Cli/CliVerbParser.cs`): `serve` (default/empty),
`identity`, `migrate`, `healthcheck`, `init --out <dir>`,
`admin registrations list`, `admin registrations approve|reject|block <id-hex>`.

**Env surface** (`ServeEnvBinder.cs:41-74`, `PostgresEnvBinder.cs:33-43`,
`EnvParsing.cs:26`) — all `PERCOLATOR_RELAY__` prefixed:

| Key | Value for test |
|---|---|
| `SECRETS__SIGNINGPRIVATEKEYFILE` | `<secretsDir>/relay_signing_private_key` |
| `SECRETS__SIGNINGPUBLICKEYFILE` | `<secretsDir>/relay_signing_public_key` |
| `SECRETS__SERVERSECRETPARAMSFILE` | `<secretsDir>/relay_server_secret_params` |
| `POSTGRES__HOST/PORT/DATABASE/USERNAME` | from `PostgresIntegrationFixture.Options` |
| `POSTGRES__PASSWORD` | **never set** — `PostgresEnvBinder` fails closed (`CONFIG_INVALID`) whenever present; secret material is file-mounted only |
| `POSTGRES__PASSWORDFILE` | required — write `Options.Password` to a file, then on Linux `File.SetUnixFileMode(pwFile, UnixFileMode.UserRead)` — `SecretFileReader` rejects any secret file with `(mode & 0o077) != 0` (`SECRET_FILE_UNREADABLE`), and `File.WriteAllText` under default umask yields 0644 |
| `POSTGRES__SSLMODE` | `Disable` — auto-enables `AllowInsecureLoopback` for loopback hosts (`PostgresEnvBinder.cs:122-133`); no separate key |
| `FEATURES` | `DefaultCore` — unset defaults to `All` (SwarmTracker on), which binds the fixed UDP `STUN__PORT` 3478 (`EnvParsing.Port` rejects 0) and collides across concurrent serves. `DefaultCore` keeps STUN off; S7 only tests 1:1 chat |
| `TRANSPORT__PORT` | free loopback port (probe `new TcpListener(IPAddress.Loopback, 0)`) |
| `TRANSPORT__BINDADDRESS` | `127.0.0.1` |
| `BLOBROOT` | temp dir |
| `MIGRATIONPOLICY` | `SkipMigrations` (fixture already ran `MigrateAsync`) |
| `REGISTRATIONSTRATEGY` | `ApprovalRequired` |
| `RELAYIDENTITYID` | pin = the id `init`/`identity` printed |
| `POLICY__AUTOAPPROVELOCALHOST`? | **not a key** — `AutoApproveLocalhost` isn't env-bound; `RegistrationStrategy=ApprovalRequired` suffices (loopback auto-approve also requires `IsAuthorizedAsync`, which a fresh applicant lacks) |

For `admin` verbs: same `POSTGRES__*` + `RELAYIDENTITYID` (or
`SECRETS__SIGNINGPUBLICKEYFILE` to derive — `AdminEnvBinder.cs:44-90`).
For `healthcheck`: only `TRANSPORT__PORT`.
For `identity`: only `SECRETS__SIGNINGPUBLICKEYFILE`.

**Scenario flow** (single `[Test]`, Postgres-gated):
1. `RunAsync(["init","--out",dir], env)` → exit `(int)HostExitCode.Success` (0);
   files exist; on Linux assert
   `File.GetUnixFileMode() == UnixFileMode.UserRead` (0400) — guard **both**
   `GetUnixFileMode`/`SetUnixFileMode` calls in this test with
   `if (OperatingSystem.IsLinux())` (mirroring `SecretFileReader`'s gate) so the
   suite doesn't throw `PlatformNotSupportedException` on Windows hosts.
2. Capture stdout (`Console.SetOut(new StringWriter())` + restore in `finally` —
   process-wide, tests are non-parallel) for `identity` → parse the
   `^RELAYIDENTITYID=` line (printed via `renderer.RenderKeyValue`); assert
   equals `DeriveRelayIdentityId(pubkey)`. All stdout captures in this test
   match **line prefixes** (`^RELAYIDENTITYID=`, `^applicant=`), never whole-
   output equality — `serveTask`'s warning-level logs can interleave while
   `Console.SetOut` is redirected.
3. `RunAsync(["migrate"], env)` → 0. (Options: run before `serve` with
   `MIGRATIONPOLICY` unset on serve... simpler: fixture schema already exists;
   spec `migrate` exit-code assert only — DDL idempotent via EF `MigrateAsync`.)
4. `var serveTask = Task.Run(() => Program.RunAsync(["serve"], env, cts.Token))`
   — blocks in `WaitForShutdownAsync(ct)` (`Program.cs:120-131`); cancel `cts` →
   runs `RelayShutdownWorkflow` → returns 0. Assert `serveTask` completes with 0
   within ~15s of cancel.
5. **Startup race — poll, don't single-shot:** `Task.Run` returns before Kestrel
   binds; an immediate `healthcheck` hits `ConnectionRefused` →
   `HostExitCode.Unhealthy` (8). Loop
   `RunAsync(["healthcheck"], env)` in a bounded retry (e.g. every 200ms up to
   ~10s, bail early `if (serveTask.IsCompleted)` → fail) until it returns 0.
6. Two `TestPersonaNode`s target the relay at `127.0.0.1:{port}` — they apply via
   the S6 `ApplyForMailboxAsync(RelayEndpoint, IdentityKey)` helper (already
   generalized — sign with the relay's public key from step 2's `identity`
   output... actually the public key bytes: read `<secretsDir>/relay_signing_public_key`
   and `IdentityKey.FromSpan` + `RelayPublicKeyCodec`-equivalent raw decode — the
   32 raw bytes from `init` are usable directly).
7. `RunAsync(["admin","registrations","list"], env)` → 0, stdout lists both
   applicant ids; `approve <id-hex>` per persona → 0.
8. Personas re-apply (`ApplyForMailboxAsync` → success) → then run the
   **generalized** full link (the S6 `LinkRelayAsync` overload — its
   `EnsureMailboxProvisionedAsync` succeeds now and
   `IPreKeyMaintenanceService.EvaluateAsync(forced: true)` publishes the
   PreKeyBundle that `ConnectWithInvitationAsync` fetches) → generalized
   `CreateInvitationAsync`/`DirectChatScenarioDriver.ConnectViaInviteUrlAsync`
   → `SendAndAwaitAsync` E2EE message.
9. Cancel serve token → exit 0.

**Acceptance:**
- [ ] One scenario covers the relay executable + Postgres + client stack with
      zero duplicated harness wiring.

### S8 — Remaining cleanup

- **Retire `TestRelayServerPostgresSwitchTests`** once S3/S7 land (its boot-smoke
  role is subsumed). Alternative: repurpose to assert
  `GetService<ILocalIdentityKeyStore>() == null` on the Postgres leg — decide at
  S8b time; prefer delete since S3h acceptance already asserts it.
- Keep `implementation-plan.md` updated; delete it when all slices land.

## 2. Sequencing (user-decided)

`S1 ✅ → S2 ✅ → S8a ✅ →` merged `8b3b5a5f` ✅ `→` **S3h** `→` **S3** (validates
the S3h secrets/Postgres wiring across the full repo+protocol surface) `→`
**S6** (immediately integration-tests `8b3b5a5f` end-to-end on both providers;
builds the `ApplyForMailboxAsync` helper S7 needs) `→` **S7** (real relay exe
lifecycle, reusing S6's helper) `→` **S4 & S5** (fast, independent, either
order) `→` **S8b** (retire switch test, remove this file).

## 3. Non-Goals

- No production changes unless a test surfaces a real defect → fix in its own
  commit (the `RegistrationStatus` defect is the live candidate).
- No new scenario authoring beyond the listed slices.
- No schema changes; no CI changes; no `[Parallelizable]` attributes.

## 4. Verification

- `dotnet test Percolator.ApplicationIntegrationTests` — Sqlite green;
  Postgres legs green with Docker, cleanly skipped without.
- `dotnet test Percolator.Infrastructure.Tests` /
  `Percolator.Infrastructure.Postgres.Tests` — unchanged green (3 pre-existing
  env failures only).
- `pwsh -File run-qms.ps1` stays green if `Design.md`/`Requirements.md` touched.
