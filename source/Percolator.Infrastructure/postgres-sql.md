Completed on `sql-split` (commits `313b9cd2`–`e30a5b7b`): this plan hardened the Postgres relay per §3's threat model — D-0 synced QMS Requirements/Design entries for the new invariants before any code; D-1 dropped the dead `relay_mailbox_bindings` table; D-2 latched pending registrations so decided rows cannot be re-opened on either provider; D-3 stored `DrainToken` as a SHA-256 digest at rest on both providers and removed `GetDrainTokenAsync` from the capability-store port; D-4 made `expires_at_utc` mandatory with a 30-day default on the record-overload enqueue path plus an expiry index on both providers; D-5 introduced the two-member `IRelaySigningKeyProvider` Domain port with a `LocalIdentityStoreRelaySigningKeyProvider` adapter and made it a required (non-nullable) dependency of both relay endpoints; and D-6 externalized all root secrets to deployment files via `RelaySecretsOptions` + `AddConfigFileRelaySecrets` (strict 32-byte key files, `ServerSecretParams` validated structurally through `SignalCrypto.DeserializeServerSecretParams`, all read buffers zeroized after VO construction), deleted `vault_identity_keys`/`relay_server_secret_params` and their Postgres providers, and squash-regenerated the migration to exactly 13 operational tables — verified throughout by the shared contract suite, Testcontainers Postgres tests, `psql \dt`, the env-gated provider-switch boot test, and the QMS compliance audit, with one repo-hygiene fix along the way (`408729ea`) un-ignoring the `*.sqlite`-swallowed `Percolator.Infrastructure.Sqlite` csproj and composition root. The post-completion tickets below are also implemented: D-7 (`e622eec5`) added the batched `PruneExpiredEnvelopesAsync` sweep + hosted `RelayQueuedEnvelopePruner`, and D-8 (`f99ab3f5`) extracted `IMailboxNotificationBroker`/`InMemoryMailboxNotificationBroker` out of both capability stores and slimmed the port � verified throughout by 500 Infrastructure.Tests, 109 Postgres.Tests, and 35 Windows.Tests green (the latter after fixing pre-existing missing endpoint registrations).

---

## Post-completion tickets (each independently committable, suite green after each)

### D-7 — `RelayQueuedEnvelopePruner` (expired-envelope physical sweep)

**Why**: `expires_at_utc` filters reads (`> now` at Postgres :890/:1066, Sqlite :870/:1031) but nothing ever deletes expired rows — the only `ExecuteDeleteAsync` on `relay_queued_envelopes` are mailbox-purge paths. Abandoned mailboxes leak disk on a dedicated relay; Signal-parity TTL cleanup.

- **QMS first** (Workflow A — spec entries before code): add `DEP-INFRA-RELAY-ENVELOPE-PRUNING` to `Percolator.Infrastructure/Requirements.md` and `Design.md`: expired queued envelopes are physically deleted by a periodic hosted sweep (default 1h) using the D-4 `expires_at_utc` index; a non-zero sweep emits `RelayQueuedEnvelopesPrunedEvent`. No `SYS-*` changes.
- **Port** (`Percolator.Domain/Delivery/Ports/IRelayMailboxCapabilityStore.cs`, insert immediately after `PurgeMailboxAsync` ~:114):
  ```csharp
  /// <summary>
  /// Destructively removes every queued envelope whose ExpiresAtUtc is at or before
  /// <paramref name="cutoffUtc"/>. Returns the number of rows removed. Periodic
  /// sweep counterpart to <see cref="PurgeMailboxAsync"/> — the D-4 TTL is enforced
  /// physically, not only on read.
  /// </summary>
  ValueTask<int> PruneExpiredEnvelopesAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default);
  ```
- **Postgres impl** (`PostgresRelayMailboxCapabilityStore.cs`, adjacent to `PurgeMailboxAsync` :898) — **batched**, matching the `SqliteRelayProfileRepository.PruneExpiredAsync` template (:130-160: select-500-keys → `RemoveRange` stubs → `SaveChanges` → loop until short batch), not a single unbounded `ExecuteDeleteAsync` (lock/WAL spike on large backlogs):
  ```csharp
  public async ValueTask<int> PruneExpiredEnvelopesAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default)
  {
      var totalPurged = 0;
      while (!ct.IsCancellationRequested)
      {
          await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
          var stale = await db.RelayQueuedEnvelopes
              .Where(e => e.ExpiresAtUtc <= cutoffUtc)
              .OrderBy(e => e.ExpiresAtUtc)
              .Select(e => e.QueueId)
              .Take(500)
              .ToListAsync(ct)
              .ConfigureAwait(false);
          if (stale.Count == 0)
          {
              break;
          }

          var stubs = stale.Select(queueId => new RelayQueuedEnvelopeEntity { QueueId = queueId });
          db.RelayQueuedEnvelopes.RemoveRange(stubs);
          await db.SaveChangesAsync(ct).ConfigureAwait(false);
          totalPurged += stale.Count;

          if (stale.Count < 500)
          {
              break;
          }
      }
      return totalPurged;
  }
  ```
  Identical body in `SqliteRelayMailboxCapabilityStore` (adjacent to its `PurgeMailboxAsync` :878) — `ExpiresAtUtc` is non-nullable `DateTimeOffset` and `QueueId` (string) is the PK on both entity types.
- **Decorator** (`SimulatorNotifyingRelayCapabilityStoreDecorator`): pass-through `public ValueTask<int> PruneExpiredEnvelopesAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default) => _inner.PruneExpiredEnvelopesAsync(cutoffUtc, ct);`
- **Fakes** (both `Percolator.Infrastructure.Tests/Fakes/` and `Percolator.Infrastructure.Windows.Tests/Fakes/FakeRelayMailboxCapabilityStore.cs`): `MailboxEntry.Envelopes` becomes `List<(RelayQueuedEnvelopeRecord Record, DateTimeOffset ExpiresAtUtc)>` — the fake currently drops `MailboxEnvelope.ExpiresAtUtc` at :170/:199, a latent fidelity bug this ticket fixes. Byte-overload enqueue paths pass `envelope.ExpiresAtUtc`; the record-overload (`EnqueueEnvelopeAsync(account, RelayQueuedEnvelopeRecord, ct)` :137) defaults to `record.EnqueuedAtUtc + RelayMailboxDefaults.DefaultEnvelopeTtl` (matching real stores). Every reader of `entry.Envelopes` iterates `.Record`. `PruneExpiredEnvelopesAsync` removes tuples with `ExpiresAtUtc <= cutoffUtc` under `entry.Lock`, returns the total removed.
- **Event** (`Percolator.Application/Delivery/Events/RelayQueuedEnvelopesPrunedEvent.cs`), verbatim shape of `RelayProfileSlotsPrunedEvent`:
  ```csharp
  public sealed record RelayQueuedEnvelopesPrunedEvent(
      Guid EventId, DateTimeOffset OccurredOnUtc, int PurgedCount) : IApplicationEvent;
  ```
- **Pruner** (`Percolator.Infrastructure/Maintenance/RelayQueuedEnvelopePruner.cs`): `BackgroundService` mirroring `RelayProfileSlotPruner`. Deliberate simplification: **single ctor** — `RelayQueuedEnvelopePruner(IRelayMailboxCapabilityStore store, IEventPublisher eventPublisher, TimeProvider timeProvider, TimeSpan? pruneInterval = null)` — because `IRelayMailboxCapabilityStore` is a singleton in every composition (the profile pruner's `IServiceScopeFactory` ctor exists only because `IRelayProfileRepository` is scoped). `SweepAsync`: `var totalPurged = await _store.PruneExpiredEnvelopesAsync(_timeProvider.GetUtcNow(), ct)`; if `> 0` publish `RelayQueuedEnvelopesPrunedEvent(Guid.NewGuid(), _timeProvider.GetUtcNow(), totalPurged)`; return `totalPurged`. `ExecuteAsync`: copy the `RelayProfileSlotPruner` loop verbatim — `MinRetryDelay = 5s`, `MaxRetryDelay = 1h`, exponential `Ticks * 2` backoff, `Task.Delay(_pruneInterval, _timeProvider, stoppingToken)`, `OperationCanceledException`-when-stoppingToken break. Default `_pruneInterval = TimeSpan.FromHours(1)`.
- **DI**: `services.AddHostedService<RelayQueuedEnvelopePruner>();` after `RelayProfileSlotPruner` — `SqliteServiceCollectionExtensions` (:272, unqualified; `Percolator.Infrastructure.Maintenance` is imported at :45) and `PostgresServiceCollectionExtensions` (:51, `Maintenance.RelayQueuedEnvelopePruner` qualified like its siblings). `TestRelayServer`/`SimulatedRelayHost` register no pruners today — no change.
- **Tests**: two contract cases on `RelayMailboxCapabilityStoreContractTests` (both provider fixtures inherit automatically): (a) enqueue two envelopes, backdate one's `expires_at_utc` via a per-provider physical UPDATE (extend the existing `ReadStoredEnvelopeExpiryAsync` pattern — add abstract `SetStoredEnvelopeExpiryAsync(string queueId, DateTimeOffset expiry)` on the contract base with Sqlite + Postgres implementations via `ExecuteUpdateAsync` on `RelayQueuedEnvelopes`), `PruneExpiredEnvelopesAsync(now)` returns 1, `GetEnvelopesAsync` returns only the live one; (b) prune with no expired rows returns 0. New `Percolator.Infrastructure.Tests/Maintenance/RelayQueuedEnvelopePrunerTests.cs` mirroring `RelayProfileSlotPrunerTests` (real `SqliteRelayMailboxCapabilityStore` or `FakeRelayMailboxCapabilityStore` + stub `IEventPublisher` + `FakeTimeProvider`): `SweepAsync` returns count and publishes `RelayQueuedEnvelopesPrunedEvent` only when count > 0. `PostgresRelayCompositionTests.Composition_BothRelayPruners_RegisteredAsHostedServices` gains `hosted.Should().Contain(h => h is Maintenance.RelayQueuedEnvelopePruner);` — rename the test `Composition_RelayPruners_RegisteredAsHostedServices`.
- **Verify**: `dotnet test Percolator.Infrastructure.Postgres.Tests` + `Percolator.Infrastructure.Tests` green; QMS validator passes.

### D-8 — `IMailboxNotificationBroker` extracted out of `IRelayMailboxCapabilityStore`

**Why**: both ~1,100-line capability stores carry an identical in-process pub-sub block (`_subscribers` ConcurrentDictionary, `SubscribeMailbox`, `NotifySubscribers`, nested `Subscription` — ~90 lines each). Extracting it keeps stores persistence-only and creates the seam for a future Postgres `LISTEN/NOTIFY` broker for multi-instance relays. **Depends on D-7** (the pruner also touches the port — do D-7 first to avoid a merge dance on the same file).

- **QMS first**: `Percolator.Domain/Design.md` — `INV-NARROW-MAILBOX-NOTIFICATION-PORT` (mirror `INV-NARROW-RELAY-SIGNING-KEY-PORT`): live-envelope push is a separate narrow port, not a persistence concern. `Percolator.Infrastructure/Requirements.md` + `Design.md` — `DEP-INFRA-RELAY-MAILBOX-NOTIFICATION-BROKER`: in-process channel fanout implementation; swappable for cross-instance `LISTEN/NOTIFY` (payload is queue-id only — envelopes exceed the 8000-byte NOTIFY limit; re-fetch on receipt, deferred design note).
- **New port** `Percolator.Domain/Delivery/Ports/IMailboxNotificationBroker.cs` (`namespace Percolator.Domain.Delivery.Ports`, `using System.Threading.Channels;`):
  ```csharp
  /// <summary>
  /// Live-envelope notification fanout for connected mailbox streams. Notification is
  /// best-effort: publishers persist before publishing and pushes go via TryWrite, so
  /// a full channel drops only the live copy — the envelope still arrives on the next
  /// connect's initial replay. Implementations are in-process only; multi-instance
  /// fanout (e.g. Postgres LISTEN/NOTIFY) is a separate provider behind this port.
  /// </summary>
  public interface IMailboxNotificationBroker
  {
      /// <summary>Registers a live-envelope subscriber; dispose to unsubscribe.</summary>
      IDisposable Subscribe(RelayDeviceAccountId account, ChannelWriter<RelayQueuedEnvelopeRecord> writer);

      /// <summary>Pushes an already-persisted envelope to the account's live subscribers.</summary>
      void Publish(RelayDeviceAccountId account, RelayQueuedEnvelopeRecord envelope);
  }
  ```
- **Adapter** `Percolator.Infrastructure/Transport/InMemoryMailboxNotificationBroker.cs` (namespace `Percolator.Infrastructure.Transport`, next to `InMemoryTransferPipeBroker`): ctor `(ILogger<InMemoryMailboxNotificationBroker> logger)` with `ArgumentNullException.ThrowIfNull`. Lift **verbatim** from `PostgresRelayMailboxCapabilityStore`: the `_subscribers` field (:40), `SubscribeMailbox` body (:909-930) renamed `Subscribe`, `NotifySubscribers` (:1074-1103) renamed `Publish` with `_logger` now `ILogger<InMemoryMailboxNotificationBroker>`, and the nested `Subscription` class (:1105-1127).
- **Port slimming**: delete `SubscribeMailbox` + its doc from `IRelayMailboxCapabilityStore` (:118-127); drop `using System.Threading.Channels;` from that file if unused.
- **Both stores**: ctor gains `IMailboxNotificationBroker broker` as the parameter **before** `ILogger<…>` (null-checked like siblings). Delete the `_subscribers` field (Postgres :40, Sqlite :38), `SubscribeMailbox`, `NotifySubscribers`, `Subscription`, and `using System.Threading.Channels;` (Postgres :10; check Sqlite). Replace every `NotifySubscribers(account, X)` call — Postgres :437, :492, :592, :732, :874; Sqlite :393, :454, :560, :706, :854 — with `_broker.Publish(account, X)`. All notify sites stay inside the same post-persist/batch-collect ordering — this is a mechanical rename, no semantic change.
- **Endpoint** (`AuthenticatedRelayEndpoint`): ctor gains required `IMailboxNotificationBroker notificationBroker` **immediately after** `IRelayMailboxCapabilityStore capabilityStore`; `_notificationBroker = notificationBroker ?? throw new ArgumentNullException(nameof(notificationBroker))` after `_capabilityStore`. Call site :322: `_capabilityStore.SubscribeMailbox(account, liveChannel.Writer)` → `_notificationBroker.Subscribe(account, liveChannel.Writer)`. No other endpoint touches subscribe (Anonymous/Unauthenticated verified clean).
- **Decorator** (`SimulatorNotifyingRelayCapabilityStoreDecorator` :307-311): delete the `SubscribeMailbox` pass-through — the port no longer has it.
- **Fakes** (both `FakeRelayMailboxCapabilityStore`): delete `MailboxEntry.Subscribers` (:29), `SubscribeMailbox` (:391-398), `Subscription` (~:437), and the subscriber-snapshot loops at :144 and :308; add ctor param `IMailboxNotificationBroker? broker = null` and call `_broker?.Publish(account, record)` where the snapshot loops pushed envelopes. This keeps endpoint-level live-push coverage honest — the fake publishes through the same port the real stores use.
- **DI registrations** — `services.TryAddSingleton<IMailboxNotificationBroker, InMemoryMailboxNotificationBroker>();` in exactly two places: (a) `RelayServerServiceCollectionExtensions.AddPercolatorRelayServer` in the `TryAddSingleton` infra block (:37-40, beside `InMemoryTransferPipeBroker` — `TryAdd` so a future `LISTEN/NOTIFY` provider pre-registered by the host wins); (b) `SqliteServiceCollectionExtensions` beside `IRelayMailboxCapabilityStore` (:213) because that composition registers the store but never calls `AddPercolatorRelayServer`. `TestRelayServer` (:166), `SimulatedRelayHost` (:343), and `PostgresRelayCompositionTests.BuildProvider` (:84) all reach the broker free through `AddPercolatorRelayServer` — only add the `IMailboxNotificationBroker` resolve assert to `Composition_AllRelayPorts_Resolve`. `PostgresServiceCollectionExtensions` deliberately does NOT register it (transport-layer infra, not persistence). `LiveMailboxPushTests` (:153, :335) constructs the store manually — it must register `IMailboxNotificationBroker` in its ServiceCollection.
- **Call-site fixes for `new` stores** (all gain the broker arg): `SqliteRelayMailboxCapabilityStoreTests` :36, :68, :143; `SimulatedRelayHost` :210; `LiveMailboxPushTests` :153, :335; both `RelayMailboxCapabilityStoreContractTests` fixtures' `CreateStoreAsync` (:246, :283).
- **Single-broker-instance invariant — found in review**: anywhere the store is `new`'d by hand while `AuthenticatedRelayEndpoint` resolves the broker from DI, passing `new InMemoryMailboxNotificationBroker(...)` into the store creates instance A while DI gives the endpoint instance B — the store publishes to A, the endpoint subscribes to B, live push silently breaks.
  - `SimulatedRelayHost` (:208-214): construct `var notificationBroker = new InMemoryMailboxNotificationBroker(logger)` **once**, pass it to `new SqliteRelayMailboxCapabilityStore`, and register that exact instance via `builder.Services.AddSingleton<IMailboxNotificationBroker>(notificationBroker)` **before** `AddPercolatorRelayServer` (:343) so the `TryAddSingleton` yields to it.
  - `LiveMailboxPushTests` (:153, :335): registers the store via a factory lambda — resolve the broker inside it: `sp => new SqliteRelayMailboxCapabilityStore(db.ContextFactory, new SystemDateTimeProvider(), sp.GetRequiredService<IMailboxNotificationBroker>(), NullLogger<…>.Instance)` and register `AddSingleton<IMailboxNotificationBroker, InMemoryMailboxNotificationBroker>()` in the test's ServiceCollection (or rely on `AddPercolatorRelayServer`'s `TryAddSingleton` if that test calls it).
  - `TestRelayServer` is safe as-is: it registers the store **by type** (:128 `AddSingleton<IRelayMailboxCapabilityStore, SqliteRelayMailboxCapabilityStore>`), so DI hands both the store and the endpoint the same singleton.
  - Contract fixtures and `SqliteRelayMailboxCapabilityStoreTests` are safe: the test itself holds the broker instance it passes to the store, and no endpoint is in play — pass `new InMemoryMailboxNotificationBroker(NullLogger<InMemoryMailboxNotificationBroker>.Instance)` and keep a field on it where subscribe assertions live.
- **Endpoint unit tests**: `AuthenticatedRelayEndpointTests.CreateSut` passes `new InMemoryMailboxNotificationBroker(NullLogger<InMemoryMailboxNotificationBroker>.Instance)` as the new second argument.
- **Subscribe test migration**: `SqliteRelayMailboxCapabilityStoreTests` :168/:174/:334 currently assert `store.SubscribeMailbox` pushes on enqueue. Rewrite as broker-level assertions: hold the `InMemoryMailboxNotificationBroker` instance passed to `new SqliteRelayMailboxCapabilityStore`, call `broker.Subscribe(...)`, enqueue via the store, assert channel receipt — this now also proves the store→broker wiring, not just the machinery.
- **Verify**: full `dotnet test` on `Percolator.Infrastructure.Postgres.Tests`, `Percolator.Infrastructure.Tests`, `Percolator.Infrastructure.Windows.Tests` green; `PostgresRelayCompositionTests` asserts broker resolves; QMS validator passes.
- **Explicitly out of scope** (record, don't do): a Postgres `LISTEN/NOTIFY` broker implementation; multi-instance subscriber fanout semantics; `SimulatedRelayHost` chaos-decorator wrapping of the broker port.

---

## Review — implementation commits for D-7 / D-8

| Commit | Ticket | Summary |
|---|---|---|
| `e622eec5` | D-7 | `feat(relay): prune expired queued envelopes via hosted sweep` — `PruneExpiredEnvelopesAsync` on the port, batched 500-row deletes on both providers, `RelayQueuedEnvelopesPrunedEvent` + single-ctor `RelayQueuedEnvelopePruner` hosted service registered in both DI compositions, tuple-envelope fakes (fixing the `ExpiresAtUtc`-drop bug), 4 contract cases + 3 pruner tests. |
| `f99ab3f5` | D-8 | `feat(relay): extract IMailboxNotificationBroker out of capability stores` — new Domain port + `InMemoryMailboxNotificationBroker` adapter, both stores slimmed (~90 lines of pub-sub machinery each) with broker as required ctor dep at all 5 notify sites, endpoint subscribes via broker, `TryAddSingleton` registrations, single-shared-instance wiring in `SimulatedRelayHost`/`LiveMailboxPushTests`, plus fixes to 3 pre-existing Windows.Tests failures (missing `PublicIdentityId`/`IRelaySigningKeyProvider` registrations). |
| `69d0958e` | docs | `docs(postgres): mark D-7/D-8 implemented in plan summary` — extended the completion range to `f99ab3f5`. |

Verification at `f99ab3f5`: 500 Infrastructure.Tests + 109 Postgres.Tests + 35 Windows.Tests green; line-ending linter reports no new violations (22 pre-existing flags unchanged).

### `e622eec5` (D-7) — findings

- **[bug-adjacent] Cancel-mid-loop returns partial count as success**: `while (!ct.IsCancellationRequested)` exits on cancellation and returns the rows purged so far — `SweepAsync` then publishes a `RelayQueuedEnvelopesPrunedEvent` with a partial count indistinguishable from a completed sweep. Matches the sibling `PruneExpiredAsync` convention (consistent), but the caller cannot observe the abort; throwing `OperationCanceledException` after the in-flight batch commits would be more honest.
- **[perf, inherited template] Per-row DELETEs via `RemoveRange` stubs**: matches `SqliteRelayProfileRepository.PruneExpiredAsync`, but on Postgres each 500-row batch issues ~500 round-tripped DELETE statements (EF may batch them) where `ExecuteDeleteAsync(e => stale.Contains(e.QueueId))` is one statement. Acceptable while backlogs stay small; revisit if the sweep ever lags.
- **[fake fidelity gap] `GetEnvelopesAsync` does not filter `ExpiresAtUtc <= now`**: the real stores exclude expired envelopes on read; the fake now stores expiry (fixing the D-7 tuple bug) but still returns expired rows. Fake-based tests can observe state the real store would hide — fix by injecting a time provider into the fake.
- **[lazy pattern, inherited] Bare `catch` in `ExecuteAsync`**: swallows every exception class (including non-transient bug-class errors) and retries forever with backoff — copied verbatim from `RelayProfileSlotPruner`. Constrain to transient persistence exceptions (`DbUpdateException`, `NpgsqlException`, timeout) or at least log the swallowed failure; today it retries silently.
- **[cosmetic] `SweepAsync` reads `_timeProvider.GetUtcNow()` twice**: cutoff and event `OccurredOnUtc` can drift apart by microseconds — harmless but reads sloppy; capture once.
- **[test-shape] `HaveCount(1)` assertions**: usually flagged as rigid, but here exact counts are the behavior under test (purge deleted exactly the expired rows) — acceptable.
- **[convention split] New files CRLF, touched stores stay LF**: preserves each file's existing endings but the repo now provably mixes standards within the same directory; the linter's 22 pre-existing flags keep growing without a normalization pass.

### `f99ab3f5` (D-8) — findings

- **[stale doc, mine] Both store docstrings still claim "Live stream subscriptions are transient and stay in memory"** — false after extraction; subscriptions now live in `IMailboxNotificationBroker`. Direct consequence of the lift — should read "live push is delegated to the injected `IMailboxNotificationBroker`." Trivial follow-up fix.
- **[nullable evasion, ticket-sanctioned] `IMailboxNotificationBroker? broker = null` on the fakes**: soft violation of the no-nullable-required-deps rule — a fake built without a broker silently drops live push, exactly the split-brain failure mode D-8 guards in production. Making it required and fixing the ~5 default-arg sites would close the gap.
- **[port robustness] Stores call `Publish` synchronously on the persistence path**: `InMemory` can't throw (`TryWrite`), but a future LISTEN/NOTIFY broker that throws would break enqueue — the port contract should formally require `Publish` to be non-throwing/best-effort (currently only implied by the doc) or the call sites should isolate faults.
- **[leaky abstraction, carried over] `ChannelWriter<T>` in a Domain port**: BCL concurrency primitive in a Domain interface — inherited from `SubscribeMailbox`, consistent with codebase streaming vocabulary, but a purist hexagonal read prefers `IAsyncEnumerable`/domain-owned subscription types.
- **[duplication, pre-existing] `LiveMailboxPushTests` repeats its ~30-line `ServiceCollection` block twice**: the broker + missing-dep registrations had to be applied identically at :153 and :335 — the same drift that left `PublicIdentityId`/`IRelaySigningKeyProvider` unregistered since D-5. A shared `AddRelayInfra(services)` helper prevents recurrence.
- **[scope bundling] Pre-existing Windows.Tests fixes rode inside the feature commit**: defensible (ticket gate demands a green suite) but muddies `git blame` — a separate `fix(tests): register required endpoint deps` commit would have been cleaner history.
- **[invariant discoverability] The SimulatedRelayHost shared-instance trick is load-bearing but invisible**: `AddSingleton<IMailboxNotificationBroker>(notificationBroker)` before `AddPercolatorRelayServer` only works because `TryAddSingleton` yields — nothing in the code says why the instance must be pre-registered; a one-line comment at the registration site would protect it.
- **[verified clean] Endpoints beyond Authenticated**: `Anonymous`/`UnauthenticatedDelivery` never touched subscribe — confirmed; decorator and both fakes fully removed subscriber machinery with no orphans.

### `69d0958e` / `9d9d494d` (docs) — findings

- Docs-only commits; no findings beyond the trivial: the review table itself duplicates information recoverable from `git log` (maintenance cost if the plan file drifts again).
