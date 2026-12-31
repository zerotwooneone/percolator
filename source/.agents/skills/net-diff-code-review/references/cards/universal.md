# Card U — Universal (Every Slice)

From `source/.agents/skills/anti-shortcut-discipline/SKILL.md` (16 rules) + QMS principles:

- **Deps:** required collaborators non-nullable ctor params, no `= null` (r1); no `IServiceProvider`/service-locator in domain/app services (r9).
- **Realism:** no fake/`Task.FromResult` outward adapters; every outward adapter needs a happy-path round-trip test; fail fast on missing preconditions, no synthetic aggregates (r3).
- **Scoping:** fanouts iterate owned contacts/joined channels only (r4); no cross-host RAM peeking or remote DI access (r2, r13); no coordinator side-channel state (r14).
- **CQRS:** reads use `*QueryService` flat DTOs — domain repos are write-only (r8).
- **Durability:** outbound payloads stage as `OutboxJob` before dispatch (r11, `DEC-OUTBOX-FIRST`).
- **Reactive:** `.Subscribe` anchored `.AddTo(ref Disposables)` (r10); deterministic signal awaiting, no magic sleeps (r15); `IDbContextFactory` injected directly — no captive-scope facades (r16, `[REPO-001]`).
- **Tests:** capability containment, not `HaveCount(N)` (r12).
- **QMS:** zero in-code requirement tags; requirement IDs live in spec registers only.

## Privacy probes (every slice)
- New persisted columns/entities holding raw tokens, keys, or secrets (`DEP-INFRA-RELAY-DRAIN-TOKEN-DIGEST`, `DEC-RELAY-DRAIN-TOKEN-DIGEST`, `DEP-INFRA-RELAY-ROOT-SECRET-EXCLUSION`).
- New wire DTO/proto/envelope fields carrying sender identifiers or social-graph data (`SYS-BLINDED-RELAY-ENVELOPES`, `HAZ-RELAY-HEADER-CORRELATION`).
- In-memory caches/state keyed without persona where data is persona-private (`SYS-ISOLATED-PERSONAS`, `UISS-007`).
- New outbound fetches/connections to peer-supplied locations without consent gate (`SYS-UNTRUSTED-ENDPOINT-CONSENT`, `SYS-UNTRUSTED-ENDPOINT-SSRF-DENIAL`, `HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK`).

## Performance probes (flag only with a named unbounded input)
- `await` inside `foreach` over query results or member lists where count is caller-influenced (N+1).
- New filtered/sorted columns without an index in the same migration (`[REPO-006]`).
- O(collection) rebuild/`.ToList()` executed per event on UI-bound paths.
- New caches/registries/dictionaries without a stated bound.
- Blocking on async (`.Result`/`.Wait()`/`GetResult()`) outside `Main` composition.
