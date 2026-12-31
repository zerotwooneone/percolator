# Code Review Plan — Retrospective Audit of `main` since `4899f202`

Branch: `code-review` (worktree `code-review`, forked from `main` @ `238349f5`)
Base: `4899f202d2c3fc4b756092c309c0d5198e20d599` — **116 commits** under review.

## Goal

Critically review every commit since the base SHA. Each commit is one ticket below.
The reviewer reads the commit diff, judges it against the specs of the layer(s) it
touches, and records concerns under **Findings**.

## How to work a ticket

1. Inspect the change: `git show <full-sha>` (for merge tickets, also `git diff <sha>^1 <sha>`).
   Read surrounding code in the worktree when the diff alone is ambiguous.
2. Read **all** specs listed in the ticket before judging — they are the contract for that
   layer. Cite the breached clause (`[VM-017]`, `DEP-*`, `SYS-*`, `RH-*`, `INV-*`, `DEC-*`) when a
   finding violates one.
3. Always apply the two repo skills as checklists:
   - `source/.agents/skills/anti-shortcut-discipline/SKILL.md` — 16 rules
     (nullable deps, RAM peeking, synthetic entities, omniscient fanouts, CQRS read
     violations, service locators, unanchored subscriptions, outbox bypass, magic-number
     assertions, transport bypasses, coordinator backdoors, magic sleeps, captive facades).
   - `source/.agents/skills/qms-implementation-review-cycle/SKILL.md` — Workflow B audit
     (reality vs spec, memory/loop scalability, leaked concrete symbols in requirements,
     fake adapters, missing round-trip tests, in-code QMS tags).
4. Record only genuine concerns in **Findings** — defects, spec violations, shortcut
   anti-patterns, missing boundary tests, security/privacy regressions. Not style nits.
5. If the commit is clean, write `- None` under Findings. Then set **Status** to `done`.

### Finding format

```
- [blocker|high|medium|low] `path/to/file.cs:123` — concern. Spec: <SPEC-ID or rule #>.
```

Merge tickets: the side-branch commits are reviewed under their own tickets. Review only
the merge seam — conflict-resolution correctness, duplicated/dropped hunks, signature
drift between the merged branches.

## Tickets

### CR-001 — `ee33e892` fix(outbox): bound group-fanout defer to viable pairwise deliveries

- **Status:** pending
- **Commit:** `ee33e892ccb05a2a0f739e6c74ff1f291cb56e68` (2026-12-28)
- **Scope:** Application, Infrastructure.Sqlite — 4 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Infrastructure.Sqlite/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-002 — `eec8e237` fix(groups): seal MRM fanout only to distributed sender-key recipients

- **Status:** pending
- **Commit:** `eec8e237ffe3ccda8aac06e604341758b5bab9da` (2026-12-28)
- **Scope:** Application, Infrastructure (shared), Simulator — 5 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Simulator/Design.md`
  - `source/Percolator.Simulator/ui-design.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-003 — `d03bd597` feat(relay): scaffold Percolator.Relay console host with approved linux-relay plan

- **Status:** pending
- **Commit:** `d03bd597ad794533422beee627bb2179d3e0a3bd` (2026-12-28)
- **Scope:** Relay host, Solution/build — 4 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-004 — `a35789ca` docs(relay): move shared lifecycle/moderation/ops pieces to Application+Infrastructure layers

- **Status:** pending
- **Commit:** `a35789ca6039a4d89e5fd2ba95ef37054954c123` (2026-12-28)
- **Scope:** Relay host — 1 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-005 — `68ff2a17` test(transport): cover undistributed-member exclusion; gate invite convergence on drain state

- **Status:** pending
- **Commit:** `68ff2a17f59cd01c167da91642927f8314723207` (2026-12-28)
- **Scope:** Infrastructure (shared), Simulator — 2 file(s)
- **Layer specs:**
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Simulator/Design.md`
  - `source/Percolator.Simulator/ui-design.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-006 — `fbeb8565` docs(relay): fix cross-assembly step signatures and inner-WebApplication log clamp

- **Status:** pending
- **Commit:** `fbeb8565ee75a8de6ee6a2651be60f3ba5c0879b` (2026-12-28)
- **Scope:** Relay host — 1 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-007 — `03145e1e` docs(relay): add parallel implementation wave/ticket breakdown

- **Status:** pending
- **Commit:** `03145e1e6891bdcda0b6e52d3e46b3c7bdfa1683` (2026-12-28)
- **Scope:** Relay host — 1 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-008 — `116a3e24` docs(relay): decouple T2C from T2A via TransportLimits VO; file-level T2A/T2B ownership

- **Status:** pending
- **Commit:** `116a3e241502118b336950f82a0cb9ff276872f3` (2026-12-28)
- **Scope:** Relay host — 1 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-009 — `f437c067` Merge branch 'main' into feature/relay

- **Status:** pending
- **Commit:** `f437c067b2d73b43167a78a5ee2d0b8ffe07244f` (2026-12-28)
- **Merge commit** — review only the seam (conflict resolution, drift), not the merged content.
- **Scope:** Repo root, Application, Docs/plans (Application), Chat app, File transfer, Desktop generators, Desktop UI, Domain, Domain kernel, Infrastructure.Postgres, Infrastructure.Sqlite, Infrastructure (shared), Infrastructure.Windows, PluginSdk, Simulator, Source generators, Test harness — 84 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/spec/implementation-plan.spec.md`
  - `source/Percolator.Apps.Chat/Design.md`
  - `source/Percolator.Apps.FileTransfer/Design.md`
  - `source/Percolator.Apps.FileTransfer.Domain/Design.md`
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Domain/Design.md`
  - `source/Percolator.Domain.Kernel/Design.md`
  - `source/Percolator.Infrastructure.Postgres/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure.Sqlite/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure.Windows/Design.md`
  - `source/Percolator.PluginSdk/Design.md`
  - `source/Percolator.Simulator/Design.md`
  - `source/Percolator.Simulator/ui-design.md`
  - `source/Percolator.SourceGenerators/Design.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-010 — `ce87c10a` chore(relay): retarget to net11.0 + Hosting 11.0.1 after main merge

- **Status:** pending
- **Commit:** `ce87c10aed99e778f78965c805bfb85e80e7bfb7` (2026-12-28)
- **Scope:** Relay host — 1 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-011 — `f1d67130` docs(relay): retarget plan to net11.0 / dotnet 11.0 images

- **Status:** pending
- **Commit:** `f1d67130f454ae9df856c8bd0fa67d6f77e52d5d` (2026-12-28)
- **Scope:** Relay host — 1 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-012 — `37b432eb` remove complete plan

- **Status:** pending
- **Commit:** `37b432ebd2b0ab0d96f67ecd2410537b0ad04023` (2026-12-28)
- **Scope:** Docs/plans (Application) — 1 file(s)
- **Layer specs:**
  - `source/spec/implementation-plan.spec.md`
  - `source/Percolator.Application/Design.md`
- **Findings:**
  - _pending review_

### CR-013 — `71c988e2` feat(relay): T0 skeleton — Relay.Tests project, sln wiring, ServerGC + InternalsVisibleTo

- **Status:** pending
- **Commit:** `71c988e27b11341656a3f0a131582f4655ca48a2` (2026-12-28)
- **Scope:** Relay host, Solution/build — 3 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-014 — `76d59fca` feat(relay): T1B host-local domain VOs + error codes

- **Status:** pending
- **Commit:** `76d59fca96e55dfd385b1a062c310df6939eabcb` (2026-12-28)
- **Scope:** Repo root, Relay host — 14 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-015 — `05e5a74e` feat(app): T1A shared relay lifecycle engine in Percolator.Application/Hosting

- **Status:** pending
- **Commit:** `05e5a74e99f1f4370b8db389e58baa469ac06a5b` (2026-12-28)
- **Scope:** Repo root, Application — 24 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-016 — `6aa8a183` Merge branch 'relay/t1a' into feature/relay

- **Status:** pending
- **Commit:** `6aa8a183b944ded00f23a8702a703e49c3522367` (2026-12-28)
- **Merge commit** — review only the seam (conflict resolution, drift), not the merged content.
- **Scope:** Repo root, Application — 24 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-017 — `2adc7c2d` feat(infra): T2A transport bounds + privacy log clamp + STUN adapter

- **Status:** pending
- **Commit:** `2adc7c2dce97364156fb9bfdbeec0dd287604596` (2026-12-28)
- **Scope:** Infrastructure (shared) — 7 file(s)
- **Layer specs:**
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-018 — `49788b97` feat(relay): T2D CLI + hosting adapters + serve step + ops logger

- **Status:** pending
- **Commit:** `49788b97f0317dd712da1becd5645f198c45ca34` (2026-12-28)
- **Scope:** Relay host — 16 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-019 — `80293aea` feat(infra): T2B blob-root sweep + ops snapshot + pooled factory

- **Status:** pending
- **Commit:** `80293aea060261bf190a108dff14c93865b8d503` (2026-12-28)
- **Scope:** Infrastructure.Postgres, Infrastructure.Sqlite, Infrastructure (shared) — 13 file(s)
- **Layer specs:**
  - `source/Percolator.Infrastructure.Postgres/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure.Sqlite/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-020 — `636b86cd` feat(relay): T2C environment adapters + binders

- **Status:** pending
- **Commit:** `636b86cd7d6b2d0a4646c936c57f334f6b8cac04` (2026-12-28)
- **Scope:** Relay host — 15 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-021 — `e8a8ea47` feat(relay): T2E docker deploy artifacts

- **Status:** pending
- **Commit:** `e8a8ea4711f55099804ee19f91e3d0a90fd2f191` (2026-12-28)
- **Scope:** Relay host — 7 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-022 — `9eea7838` Merge branches 'relay/t2a', 'relay/t2b', 'relay/t2c', 'relay/t2d' and 'relay/t2e' into feature/relay

- **Status:** pending
- **Commit:** `9eea7838c2cc6bbf3e8b48afa08b6320441a54c6` (2026-12-28)
- **Merge commit** — review only the seam (conflict resolution, drift), not the merged content.
- **Scope:** Infrastructure.Postgres, Infrastructure.Sqlite, Infrastructure (shared), Relay host — 51 file(s)
- **Layer specs:**
  - `source/Percolator.Infrastructure.Postgres/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure.Sqlite/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-023 — `8dc34384` test(app-integration): T3B TestRelayServer on shared lifecycle + matrix

- **Status:** pending
- **Commit:** `8dc3438434e44a7f786b0a3a796e89c347f2208e` (2026-12-28)
- **Scope:** Application — 7 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-024 — `9ef5c286` feat(relay): T3A composition + Program

- **Status:** pending
- **Commit:** `9ef5c2867ef55c79e33c558c619da2d988868d7d` (2026-12-28)
- **Scope:** Relay host — 6 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-025 — `331f537f` Merge branches 'relay/t3a' and 'relay/t3b' into feature/relay

- **Status:** pending
- **Commit:** `331f537f0d82de5d9a77aa978625dddf63db7eda` (2026-12-28)
- **Merge commit** — review only the seam (conflict resolution, drift), not the merged content.
- **Scope:** Application — 7 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-026 — `b5a01b02` fix(relay): unbreak container boot — EF pin, digest pins, secrets-init staging

- **Status:** pending
- **Commit:** `b5a01b0253345ceca81c4818889857ace018992a` (2026-12-28)
- **Scope:** Infrastructure.Postgres, Relay host — 4 file(s)
- **Layer specs:**
  - `source/Percolator.Infrastructure.Postgres/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-027 — `9fde225c` fix(relay): QMS remediation — honest telemetry, non-nullable loggers

- **Status:** pending
- **Commit:** `9fde225c01d1710aa95beb556cab56ed4c8a0329` (2026-12-28)
- **Scope:** Application, Infrastructure (shared), Relay host — 14 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-028 — `f195c692` fix(relay): review remediation — rollback token, secret TOCTOU, privacy echoes

- **Status:** pending
- **Commit:** `f195c692575fb3af1f7a1d494b9df00493df86a8` (2026-12-28)
- **Scope:** Application, Infrastructure.Postgres, Infrastructure (shared), Relay host — 18 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Infrastructure.Postgres/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-029 — `c7281ed6` add relay solution folder

- **Status:** pending
- **Commit:** `c7281ed6918000ed25bcfb2cfd2caf4ca26b1756` (2026-12-28)
- **Scope:** Solution/build — 1 file(s)
- **Layer specs:** none on file — judge against general repo conventions
- **Findings:**
  - _pending review_

### CR-030 — `4b82a4ed` feat(relay): bootstrap verbs, compose split, and onboarding polish

- **Status:** pending
- **Commit:** `4b82a4ed138c282e1f442bf9d48ae8bde38e3522` (2026-12-28)
- **Scope:** Repo root, Infrastructure (shared), Relay host — 25 file(s)
- **Layer specs:**
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-031 — `0d1bb308` fix(relay): atomic 0400 secret writes, shared base64 key codec, doc/init fixes

- **Status:** pending
- **Commit:** `0d1bb308405648bb24d47774ac21b33af7d9ecb4` (2026-12-28)
- **Scope:** Relay host — 10 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-032 — `6ccfc922` fix(relay): tolerate trailing whitespace in base64 secret files

- **Status:** pending
- **Commit:** `6ccfc92276ddb9b9a832f7ad0be03cfbcfb0ec17` (2026-12-28)
- **Scope:** Infrastructure (shared), Relay host — 2 file(s)
- **Layer specs:**
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
- **Findings:**
  - _pending review_

### CR-033 — `a2118586` feat(relay): bound pending-registration backlog (P-3)

- **Status:** pending
- **Commit:** `a21185868ac24163d87887d881707872ff50ba10` (2026-12-28)
- **Scope:** Application, Domain, Infrastructure.Postgres, Infrastructure.Sqlite, Infrastructure (shared), Infrastructure.Windows, Relay host, Simulator — 19 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Domain/Design.md`
  - `source/Percolator.Domain.Kernel/Design.md`
  - `source/Percolator.Infrastructure.Postgres/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure.Sqlite/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure.Windows/Design.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/Percolator.Simulator/Design.md`
  - `source/Percolator.Simulator/ui-design.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-034 — `ca3de05e` chore(relay): drop implementation plan now that the feature is complete

- **Status:** pending
- **Commit:** `ca3de05ea015814756511f763195c21d40c49705` (2026-12-28)
- **Scope:** Relay host — 1 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-035 — `96bfd9f1` Merge https://github.com/zerotwooneone/percolator

- **Status:** pending
- **Commit:** `96bfd9f1e19eaf41f861999bc633465226b406e7` (2026-12-28)
- **Merge commit** — review only the seam (conflict resolution, drift), not the merged content.
- **Scope:** Docs/plans (Application) — 1 file(s)
- **Layer specs:**
  - `source/spec/implementation-plan.spec.md`
  - `source/Percolator.Application/Design.md`
- **Findings:**
  - _pending review_

### CR-036 — `52d2f2b1` test(integration): share Postgres fixture, re-home misplaced infra tests (S1+S2)

- **Status:** pending
- **Commit:** `52d2f2b1131ccf984e92656f9de714f82783ded2` (2026-12-28)
- **Scope:** Application, Docs/plans (Application), Infrastructure.Postgres, Infrastructure (shared) — 5 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/spec/implementation-plan.spec.md`
  - `source/Percolator.Infrastructure.Postgres/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-037 — `7c50a02b` improve dev instructions

- **Status:** pending
- **Commit:** `7c50a02bdb835e07e608690c7a8033be4debeb0d` (2026-12-28)
- **Scope:** Relay host — 3 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-038 — `e880c1be` allow auto registration in dev

- **Status:** pending
- **Commit:** `e880c1be5ebcbce0b0588ffc15e0eec54193729a` (2026-12-28)
- **Scope:** Relay host — 1 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-039 — `6564b6e6` test(integration): revise plan for harness drift; delete dead Infrastructure dir (S8a)

- **Status:** pending
- **Commit:** `6564b6e61ca166dcd82fa6b7ac654c017f065230` (2026-12-28)
- **Scope:** Application, Docs/plans (Application), Infrastructure (shared) — 5 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/spec/implementation-plan.spec.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-040 — `42ddc079` Merge branch 'main' into feature/app-integration-tests

- **Status:** pending
- **Commit:** `42ddc0795d2bc8e4a325dcc4386f1d0cfa43b186` (2026-12-28)
- **Merge commit** — review only the seam (conflict resolution, drift), not the merged content.
- **Scope:** Relay host — 4 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-041 — `113be8e4` Stage relay blob uploads inside the blob root

- **Status:** pending
- **Commit:** `113be8e441648f587f5359a80f7b1aa4370d6247` (2026-12-28)
- **Scope:** Application, Infrastructure (shared), Relay host, Simulator — 10 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/Percolator.Simulator/Design.md`
  - `source/Percolator.Simulator/ui-design.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-042 — `8b3b5a5f` fix(relay): treat pending mailbox registration as a recoverable status

- **Status:** pending
- **Commit:** `8b3b5a5fdc8d699d4bc12e8c64618030733aaf5e` (2026-12-28)
- **Scope:** Application, Domain, Infrastructure (shared), QMS registers — 11 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Domain/Design.md`
  - `source/Percolator.Domain.Kernel/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/spec/qms-spec.md`
  - `source/spec/design-spec.md`
  - `source/spec/risk-register-spec.md`
  - `source/spec/system-requirements-spec.md`
  - `source/spec/decision-register-spec.md`
  - `source/spec/user-needs-spec.md`
  - `source/spec/intended-use-spec.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-043 — `44caf016` test(integration): deepen plan with verified code-level detail

- **Status:** pending
- **Commit:** `44caf016cc75c81e34f1f53b2cac4d00cae2e6c8` (2026-12-28)
- **Scope:** Docs/plans (Application) — 1 file(s)
- **Layer specs:**
  - `source/spec/implementation-plan.spec.md`
  - `source/Percolator.Application/Design.md`
- **Findings:**
  - _pending review_

### CR-044 — `8a19635e` test(integration): align TestRelayServer with ServeComposition (S3h)

- **Status:** pending
- **Commit:** `8a19635e5e22f842ffa694279dc2397f6f60d76c` (2026-12-28)
- **Scope:** Application — 3 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-045 — `5e94bd92` test(integration): pin-honoring secrets options + plan corrections

- **Status:** pending
- **Commit:** `5e94bd929be44c89e074af44e30ee5b5fb6d0b22` (2026-12-28)
- **Scope:** Application, Docs/plans (Application) — 8 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/spec/implementation-plan.spec.md`
- **Findings:**
  - _pending review_

### CR-046 — `544d9e24` test(integration): tick S3h+S3 acceptance in plan

- **Status:** pending
- **Commit:** `544d9e24bf4ca0d0704d6ac885b370a10517f15e` (2026-12-28)
- **Scope:** Docs/plans (Application) — 1 file(s)
- **Layer specs:**
  - `source/spec/implementation-plan.spec.md`
  - `source/Percolator.Application/Design.md`
- **Findings:**
  - _pending review_

### CR-047 — `1b7ef8ec` test(integration): S6 wire-driven pending-registration lifecycle

- **Status:** pending
- **Commit:** `1b7ef8ec1a402327058320b8b51428b20a0cad04` (2026-12-28)
- **Scope:** Application, Docs/plans (Application) — 6 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/spec/implementation-plan.spec.md`
- **Findings:**
  - _pending review_

### CR-048 — `195b0958` test(integration): S7 end-to-end Percolator.Relay verb lifecycle on Postgres

- **Status:** pending
- **Commit:** `195b095845ffc5984d622f1a1cae623633c5145f` (2026-12-28)
- **Scope:** Application, Docs/plans (Application), Relay host — 5 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/spec/implementation-plan.spec.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
- **Findings:**
  - _pending review_

### CR-049 — `7653b088` test(integration): S4 ops counters + S5 transport receive cap

- **Status:** pending
- **Commit:** `7653b0881259cff976511aa94f9e763bab57cfa8` (2026-12-28)
- **Scope:** Application, Docs/plans (Application) — 3 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/spec/implementation-plan.spec.md`
- **Findings:**
  - _pending review_

### CR-050 — `8823f2b8` test(integration): S8b retire switch test and completed plan

- **Status:** pending
- **Commit:** `8823f2b8330230c7b5330c7662b1e7a2dd863175` (2026-12-29)
- **Scope:** Application, Docs/plans (Application) — 3 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/spec/implementation-plan.spec.md`
- **Findings:**
  - _pending review_

### CR-051 — `9520054b` test(integration): fix secrets-dir leak and Docker-free MultiRelay coverage

- **Status:** pending
- **Commit:** `9520054b1f5f4300ca699e99554eea27ffe3304a` (2026-12-29)
- **Scope:** Application — 2 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-052 — `2af1bf75` docs(relay): internet-exposure hardening ticket backlog

- **Status:** pending
- **Commit:** `2af1bf75a202f2a989ce8bce096fb78dd782948d` (2026-12-29)
- **Scope:** Relay host — 1 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-053 — `3893b6c1` fix(relay): close confirmed low-risk internet-exposure gaps

- **Status:** pending
- **Commit:** `3893b6c1e4db8e7f6f0e52cc5323979bc653cd76` (2026-12-29)
- **Scope:** File transfer, Infrastructure (shared) — 10 file(s)
- **Layer specs:**
  - `source/Percolator.Apps.FileTransfer/Design.md`
  - `source/Percolator.Apps.FileTransfer.Domain/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-054 — `41d268b5` docs(desktop): add refined chat UX polish plan (5-lens approved)

- **Status:** pending
- **Commit:** `41d268b588b5edc2d739c6267f0fa272c47f3679` (2026-12-29)
- **Scope:** Docs/plans (Desktop UI) — 1 file(s)
- **Layer specs:**
  - `source/spec/implementation-plan.spec.md`
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
- **Findings:**
  - _pending review_

### CR-055 — `17ec895a` feat(chat): lock Wave-0 inner-ring contracts for desktop UX polish

- **Status:** pending
- **Commit:** `17ec895a4a9a5cbc577a86bf0f99fae3f41f366e` (2026-12-29)
- **Scope:** Chat app, Desktop UI, Domain, Infrastructure.Sqlite, Infrastructure (shared), PluginSdk, Simulator — 26 file(s)
- **Layer specs:**
  - `source/Percolator.Apps.Chat/Design.md`
  - `source/SystemRequirements.md`
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Domain/Design.md`
  - `source/Percolator.Domain.Kernel/Design.md`
  - `source/RiskRegister.md`
  - `source/Percolator.Infrastructure.Sqlite/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.PluginSdk/Design.md`
  - `source/Percolator.Simulator/Design.md`
  - `source/Percolator.Simulator/ui-design.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-056 — `a2654026` feat(media): add client-side EXIF/IPTC/XMP metadata sanitizer for relayed attachments

- **Status:** pending
- **Commit:** `a265402657d5e18471cd41c543562922f2e63f50` (2026-12-29)
- **Scope:** Chat app — 2 file(s)
- **Layer specs:**
  - `source/Percolator.Apps.Chat/Design.md`
  - `source/SystemRequirements.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-057 — `1c5ebf9e` feat(media): add composable relayed attachment upload workflow

- **Status:** pending
- **Commit:** `1c5ebf9e6a9a8595a35850b7f463528aa9df7d06` (2026-12-29)
- **Scope:** Chat app — 8 file(s)
- **Layer specs:**
  - `source/Percolator.Apps.Chat/Design.md`
  - `source/SystemRequirements.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-058 — `f9448afd` feat(chat): order timelines by receive time with composite page cursor

- **Status:** pending
- **Commit:** `f9448afd08a319842bd0e365067cd8d68e3a74fd` (2026-12-29)
- **Scope:** Infrastructure.Sqlite, Infrastructure (shared) — 4 file(s)
- **Layer specs:**
  - `source/Percolator.Infrastructure.Sqlite/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-059 — `933855b6` feat(chat): publish read/timer events and honor ReadReceiptPolicy

- **Status:** pending
- **Commit:** `933855b66e41ce6b43e71a7959057699216a620c` (2026-12-29)
- **Scope:** Chat app, PluginSdk — 5 file(s)
- **Layer specs:**
  - `source/Percolator.Apps.Chat/Design.md`
  - `source/SystemRequirements.md`
  - `source/Percolator.PluginSdk/Design.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-060 — `f4b6e7bf` feat(groups): add encrypted avatar/description state to domain and relay ledger

- **Status:** pending
- **Commit:** `f4b6e7bfdb5f4a570983e096e728b9f375fe8bdc` (2026-12-29)
- **Scope:** Application, Domain — 14 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Domain/Design.md`
  - `source/Percolator.Domain.Kernel/Design.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-061 — `7ce76fb5` feat(groups): wire encrypted group avatar/description end to end

- **Status:** pending
- **Commit:** `7ce76fb56cd3e164050f7eb70425aeea185385e7` (2026-12-29)
- **Scope:** Chat app, Infrastructure.Postgres, Infrastructure.Sqlite, Infrastructure (shared) — 34 file(s)
- **Layer specs:**
  - `source/Percolator.Apps.Chat/Design.md`
  - `source/SystemRequirements.md`
  - `source/Percolator.Infrastructure.Postgres/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure.Sqlite/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-062 — `24e3c104` feat(simulator): thread group avatar/description through persona facade

- **Status:** pending
- **Commit:** `24e3c104889188d0c26eeebddf249ad8c0f7c688` (2026-12-29)
- **Scope:** Simulator — 5 file(s)
- **Layer specs:**
  - `source/Percolator.Simulator/Design.md`
  - `source/Percolator.Simulator/ui-design.md`
- **Findings:**
  - _pending review_

### CR-063 — `3fb2c871` Merge branch 'polish/wave1-media-attachments' into polish/desktop-ux

- **Status:** pending
- **Commit:** `3fb2c87111a2c1549f6576dcc1969e1d61ace7d5` (2026-12-29)
- **Merge commit** — review only the seam (conflict resolution, drift), not the merged content.
- **Scope:** Chat app — 10 file(s)
- **Layer specs:**
  - `source/Percolator.Apps.Chat/Design.md`
  - `source/SystemRequirements.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-064 — `9b6f8578` Merge branch 'polish/wave1-group-profiles' into polish/desktop-ux

- **Status:** pending
- **Commit:** `9b6f8578532990f01057dde89139034ad21bd97e` (2026-12-29)
- **Merge commit** — review only the seam (conflict resolution, drift), not the merged content.
- **Scope:** Application, Chat app, Domain, Infrastructure.Postgres, Infrastructure.Sqlite, Infrastructure (shared), Simulator — 53 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Apps.Chat/Design.md`
  - `source/Percolator.Domain/Design.md`
  - `source/Percolator.Domain.Kernel/Design.md`
  - `source/Percolator.Infrastructure.Postgres/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure.Sqlite/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Simulator/Design.md`
  - `source/Percolator.Simulator/ui-design.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-065 — `cfa6c71a` feat(desktop): freeze Wave-2 chat UI contracts for disjoint worktrees

- **Status:** pending
- **Commit:** `cfa6c71af1206dda5ceaa24c2f950a2c25ce1041` (2026-12-29)
- **Scope:** Desktop UI — 10 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-066 — `ecbe0041` fix(desktop): dedupe chat reload path and keep transfers alive on LRU eviction

- **Status:** pending
- **Commit:** `ecbe00414eb29205dfdc390236e688126f14d4fa` (2026-12-29)
- **Scope:** Desktop UI — 7 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-067 — `4c23a97d` docs(relay): settle phase-3 hardening decisions and execution waves

- **Status:** pending
- **Commit:** `4c23a97d50c8d60e4dbfa11f7ec15ed7bd94aff1` (2026-12-30)
- **Scope:** Relay host — 1 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-068 — `150b101c` docs(qms): codify internet-hardening decisions in spec registers

- **Status:** pending
- **Commit:** `150b101c1a41a9c6ed1f3010c3e04e4908791a05` (2026-12-30)
- **Scope:** QMS registers, Infrastructure (shared), Relay host — 4 file(s)
- **Layer specs:**
  - `source/spec/qms-spec.md`
  - `source/spec/design-spec.md`
  - `source/spec/risk-register-spec.md`
  - `source/spec/system-requirements-spec.md`
  - `source/spec/decision-register-spec.md`
  - `source/spec/user-needs-spec.md`
  - `source/spec/intended-use-spec.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
- **Findings:**
  - _pending review_

### CR-069 — `ade9fefb` feat(desktop): add ChatTranscriptView virtualized transcript + scroll engine

- **Status:** pending
- **Commit:** `ade9fefb69dcf3303c892f31f239fc73310ecb35` (2026-12-30)
- **Scope:** Desktop UI — 7 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-070 — `ff84cee1` feat(desktop): unified ChatMessageBubble control + theme (Slice F1)

- **Status:** pending
- **Commit:** `ff84cee11eed671142d9847fcd56a85a97cc9c98` (2026-12-30)
- **Scope:** Desktop UI — 10 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-071 — `b6e8297e` feat(desktop): searchable EmojiPickerFlyout + curated catalog (Slice F4)

- **Status:** pending
- **Commit:** `b6e8297e69062d716cd790c050f80c4336a25fa3` (2026-12-30)
- **Scope:** Desktop UI — 12 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-072 — `924f99ef` feat(desktop): ChatComposerViewModel + rewritten composer (Slice F3)

- **Status:** pending
- **Commit:** `924f99efc15757709ca0e18bbde66e5cdbf3d432` (2026-12-30)
- **Scope:** Desktop UI, QMS registers — 7 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/spec/qms-spec.md`
  - `source/spec/design-spec.md`
  - `source/spec/risk-register-spec.md`
  - `source/spec/system-requirements-spec.md`
  - `source/spec/decision-register-spec.md`
  - `source/spec/user-needs-spec.md`
  - `source/spec/intended-use-spec.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-073 — `8349cc8e` feat(domain): enforce canonical 5100-5199 relay port range end-to-end (RH-001, W1)

- **Status:** pending
- **Commit:** `8349cc8e0531ab9ec8765ce8c0acb6380a5278b1` (2026-12-30)
- **Scope:** Application, Chat app, File transfer, Desktop UI, Domain, Infrastructure (shared), Relay host — 60 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Apps.Chat/Design.md`
  - `source/Percolator.Apps.FileTransfer/Design.md`
  - `source/Percolator.Apps.FileTransfer.Domain/Design.md`
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/Percolator.Domain/Design.md`
  - `source/Percolator.Domain.Kernel/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/unit-testing.md`
- **Cited IDs:** RH-001 — verify the cited register entries match what the commit implements
- **Findings:**
  - _pending review_

### CR-074 — `1a8a3f0d` feat(desktop): collapsible sidebar, apply-on-select timer, group admin UI

- **Status:** pending
- **Commit:** `1a8a3f0d052e5cc3c3bfbdd5f7b045d8987367f9` (2026-12-30)
- **Scope:** Desktop UI — 15 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-075 — `2e58edbb` Merge branch 'polish/wave2-chat-transcript' into polish/desktop-ux

- **Status:** pending
- **Commit:** `2e58edbb5bb9a50c3f14a200a9b54ce25d033d7b` (2026-12-30)
- **Merge commit** — review only the seam (conflict resolution, drift), not the merged content.
- **Scope:** Desktop UI — 7 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-076 — `d699499a` Merge branch 'polish/wave2-chat-bubble' into polish/desktop-ux

- **Status:** pending
- **Commit:** `d699499aa87e54e1dbae5d1d6274b0b47060e191` (2026-12-30)
- **Merge commit** — review only the seam (conflict resolution, drift), not the merged content.
- **Scope:** Desktop UI — 10 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-077 — `6c93d99c` Merge branch 'polish/wave2-emoji-picker' into polish/desktop-ux

- **Status:** pending
- **Commit:** `6c93d99c5f5ca3246a64df50132cdd3f76f4aadc` (2026-12-30)
- **Merge commit** — review only the seam (conflict resolution, drift), not the merged content.
- **Scope:** Desktop UI — 12 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-078 — `1f0a6827` Merge branch 'polish/wave2-chat-composer' into polish/desktop-ux

- **Status:** pending
- **Commit:** `1f0a6827e1dd4bef0722b7d373aeef6fa2e65036` (2026-12-30)
- **Merge commit** — review only the seam (conflict resolution, drift), not the merged content.
- **Scope:** Desktop UI, QMS registers — 7 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/spec/qms-spec.md`
  - `source/spec/design-spec.md`
  - `source/spec/risk-register-spec.md`
  - `source/spec/system-requirements-spec.md`
  - `source/spec/decision-register-spec.md`
  - `source/spec/user-needs-spec.md`
  - `source/spec/intended-use-spec.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-079 — `ee5ca152` Merge branch 'polish/wave2-sidebar-inspector' into polish/desktop-ux

- **Status:** pending
- **Commit:** `ee5ca152e4609dc57fa51bab2e1d9c0fb9f0199a` (2026-12-30)
- **Merge commit** — review only the seam (conflict resolution, drift), not the merged content.
- **Scope:** Desktop UI — 15 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-080 — `47a9b492` chore(desktop): dedupe ItemsRepeater package ref after Wave-2 merges

- **Status:** pending
- **Commit:** `47a9b49294dac42d1121eebdb36da961127ba676` (2026-12-30)
- **Scope:** Desktop UI — 1 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-081 — `6b98ca8b` feat(relay): bind swarm peer slots to SHA-256(peer_key) and hash ephemeral token store keys (RH-401, RH-402, RH-210, W2)

- **Status:** pending
- **Commit:** `6b98ca8b31038f89028b12a9e530da5a55efb2f9` (2026-12-30)
- **Scope:** File transfer, Infrastructure (shared), Relay host — 11 file(s)
- **Layer specs:**
  - `source/Percolator.Apps.FileTransfer/Design.md`
  - `source/Percolator.Apps.FileTransfer.Domain/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/unit-testing.md`
- **Cited IDs:** RH-210, RH-401, RH-402, SHA-256 — verify the cited register entries match what the commit implements
- **Findings:**
  - _pending review_

### CR-082 — `e9e66860` feat(relay): hash delivery tokens at rest, pin account IK on capability rows, harden broker and STUN (RH-004, RH-201, RH-203, RH-601, W2)

- **Status:** pending
- **Commit:** `e9e668603ff547e0b16d4d599b0922cab6b0daf3` (2026-12-30)
- **Scope:** Domain, Infrastructure.Postgres, Infrastructure.Sqlite, Infrastructure (shared), Relay host, Simulator — 17 file(s)
- **Layer specs:**
  - `source/Percolator.Domain/Design.md`
  - `source/Percolator.Domain.Kernel/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/Percolator.Infrastructure.Postgres/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure.Sqlite/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/Percolator.Simulator/Design.md`
  - `source/Percolator.Simulator/ui-design.md`
  - `source/unit-testing.md`
- **Cited IDs:** RH-004, RH-201, RH-203, RH-601 — verify the cited register entries match what the commit implements
- **Findings:**
  - _pending review_

### CR-083 — `8cfe52ae` feat(relay): add blinded pre-auth limiter and bounded cost-bucket member limiter (RH-003, RH-206, W2)

- **Status:** pending
- **Commit:** `8cfe52ae85cd699799245144fe2f6f180ae4cf23` (2026-12-30)
- **Scope:** Domain, Infrastructure (shared), Infrastructure.Windows, Relay host — 10 file(s)
- **Layer specs:**
  - `source/Percolator.Domain/Design.md`
  - `source/Percolator.Domain.Kernel/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Infrastructure.Windows/Design.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/unit-testing.md`
- **Cited IDs:** RH-003, RH-206 — verify the cited register entries match what the commit implements
- **Findings:**
  - _pending review_

### CR-084 — `9d6c557f` feat(desktop): Wave 3 — ChatView rewrite + composer factory seam

- **Status:** pending
- **Commit:** `9d6c557f9727174549be3a5ef0c8750170cd9f72` (2026-12-30)
- **Scope:** Desktop UI — 20 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-085 — `35db8405` Merge branch 'polish/wave3-chat-integration' into polish/desktop-ux

- **Status:** pending
- **Commit:** `35db8405bd3983b8748f2b900e371f5ecfa1a2ef` (2026-12-30)
- **Merge commit** — review only the seam (conflict resolution, drift), not the merged content.
- **Scope:** Desktop UI — 20 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-086 — `c4368ba0` fix(desktop): Wave-4 spec-compliance fixes from verifier audit

- **Status:** pending
- **Commit:** `c4368ba036a1a0e99bbe09e0ff31de56ef3bd2a8` (2026-12-30)
- **Scope:** Desktop UI — 9 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-087 — `54e13cab` fix(desktop): PR-blocker fixes — reaction picker, tail-read, hover pill, lifecycle

- **Status:** pending
- **Commit:** `54e13cabfe19497779fd5082aa3873ab6765d894` (2026-12-30)
- **Scope:** Desktop UI — 7 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-088 — `379c4a46` feat(relay): wire pre-auth limiter, Tier-1 byte buckets, oracle fixes, device gates (W3)

- **Status:** pending
- **Commit:** `379c4a46abf90a57be6ed407ad36a597a0e38142` (2026-12-30)
- **Scope:** Application, Domain, Infrastructure.Postgres, Infrastructure.Sqlite, Infrastructure (shared), Infrastructure.Windows, Relay host, Simulator — 31 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Domain/Design.md`
  - `source/Percolator.Domain.Kernel/Design.md`
  - `source/Percolator.Infrastructure.Postgres/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure.Sqlite/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure.Windows/Design.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/Percolator.Simulator/Design.md`
  - `source/Percolator.Simulator/ui-design.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-089 — `e6ec2c42` docs(plan): refined implementation plan for channel-scoped relay in file transfer

- **Status:** pending
- **Commit:** `e6ec2c42ddcfb73927a2e736240221a20b9e051b` (2026-12-30)
- **Scope:** Docs/plans (Desktop UI) — 1 file(s)
- **Layer specs:**
  - `source/spec/implementation-plan.spec.md`
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
- **Findings:**
  - _pending review_

### CR-090 — `e77d6e9c` docs(plan): restructure as ordered implementation sequence

- **Status:** pending
- **Commit:** `e77d6e9cd408c588634bd926348c8ad10cc43bab` (2026-12-30)
- **Scope:** Docs/plans (Desktop UI) — 1 file(s)
- **Layer specs:**
  - `source/spec/implementation-plan.spec.md`
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
- **Findings:**
  - _pending review_

### CR-091 — `0de6c314` docs(relay): record W3-W5 implementation notes, audits, and dispositions (W5)

- **Status:** pending
- **Commit:** `0de6c314521535c7d8ab9033d7e379bdd0f472f7` (2026-12-30)
- **Scope:** Relay host — 1 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-092 — `90c6d17e` docs(plan): restore technical detail dropped in dense restructure

- **Status:** pending
- **Commit:** `90c6d17e0aea0eb8e766634fd5afc7cebe01e223` (2026-12-30)
- **Scope:** Docs/plans (Desktop UI) — 1 file(s)
- **Layer specs:**
  - `source/spec/implementation-plan.spec.md`
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
- **Findings:**
  - _pending review_

### CR-093 — `13a529a5` Fix InvalidCastException on transcript message-row realization

- **Status:** pending
- **Commit:** `13a529a5c1fcd7c2208207b1698b458b700a0ff2` (2026-12-30)
- **Scope:** Desktop UI — 9 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-094 — `c0ed3585` chore(relay): remove completed internet-hardening plan file

- **Status:** pending
- **Commit:** `c0ed3585cd69b39d3d84dc866f855b969735c420` (2026-12-30)
- **Scope:** Relay host — 1 file(s)
- **Layer specs:**
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/RiskRegister.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-095 — `73d4d81a` Fix simulator clipboard crash: make Main synchronous so [STAThread] applies

- **Status:** pending
- **Commit:** `73d4d81a89b60b0d03daeca1ae4ff5f7aeef5b1d` (2026-12-30)
- **Scope:** Simulator — 1 file(s)
- **Layer specs:**
  - `source/Percolator.Simulator/Design.md`
  - `source/Percolator.Simulator/ui-design.md`
- **Findings:**
  - _pending review_

### CR-096 — `50f0b514` Fix KeyNotFoundException on first incoming bubble: alias accent brushes

- **Status:** pending
- **Commit:** `50f0b51454a4c53255d85f4cc47405859c634d26` (2026-12-30)
- **Scope:** Desktop UI — 2 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-097 — `1aff8f3f` Fix InvalidCastException from DynamicResource dictionary aliases

- **Status:** pending
- **Commit:** `1aff8f3f1c8baeb2a850be51c0095d690ed17abb` (2026-12-30)
- **Scope:** Desktop UI — 2 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-098 — `3ec7e9e4` Delete redundant theme-variant dictionaries; add headless realization sweep

- **Status:** pending
- **Commit:** `3ec7e9e4dafc38d5c525d498a39c27e38244d9f0` (2026-12-30)
- **Scope:** Desktop UI — 3 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-099 — `b51b0dbc` Fix InvalidOperationException from ^ selectors in Button.Styles

- **Status:** pending
- **Commit:** `b51b0dbc23f351b151aa401e8f016b603402608d` (2026-12-30)
- **Scope:** Desktop UI — 2 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-100 — `dc29d673` Marshal persona facade event handlers to the UI thread

- **Status:** pending
- **Commit:** `dc29d673741fcdb942cd08c77eaf34c3c799a196` (2026-12-30)
- **Scope:** Simulator — 4 file(s)
- **Layer specs:**
  - `source/Percolator.Simulator/Design.md`
  - `source/Percolator.Simulator/ui-design.md`
- **Findings:**
  - _pending review_

### CR-101 — `b614e138` fix(filetransfer): resolve all relay coordination endpoints from channel state

- **Status:** pending
- **Commit:** `b614e138f124c0aa01325842a1acd0c4d5dcc78a` (2026-12-30)
- **Scope:** Application, File transfer, Desktop UI, Domain, Infrastructure.Sqlite, Infrastructure (shared) — 31 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Apps.FileTransfer/Design.md`
  - `source/Percolator.Apps.FileTransfer.Domain/Design.md`
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/Percolator.Domain/Design.md`
  - `source/Percolator.Domain.Kernel/Design.md`
  - `source/Percolator.Infrastructure.Sqlite/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-102 — `10b94849` Fix Wave 5 quick wins: picker anchor, snippet font, chromeless buttons, relay header, transcript rows

- **Status:** pending
- **Commit:** `10b9484953459e0b484108bd0d5ea697bf9ed2e6` (2026-12-30)
- **Scope:** Desktop UI — 9 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-103 — `520874d9` fix(filetransfer): close pre-announce resource and state leaks

- **Status:** pending
- **Commit:** `520874d9e44ff3b80bec041aef7c01bf711cd485` (2026-12-30)
- **Scope:** File transfer — 1 file(s)
- **Layer specs:**
  - `source/Percolator.Apps.FileTransfer/Design.md`
  - `source/Percolator.Apps.FileTransfer.Domain/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
- **Findings:**
  - _pending review_

### CR-104 — `0cfc950f` Merge branch 'main' into fix/transfer-channel-relay

- **Status:** pending
- **Commit:** `0cfc950f462a392a8934c55982da3b76ecdff590` (2026-12-30)
- **Merge commit** — review only the seam (conflict resolution, drift), not the merged content.
- **Scope:** QMS registers, Application, Chat app, File transfer, Desktop UI, Domain, Infrastructure.Postgres, Infrastructure.Sqlite, Infrastructure (shared), Infrastructure.Windows, Relay host, Simulator — 116 file(s)
- **Layer specs:**
  - `source/spec/qms-spec.md`
  - `source/spec/design-spec.md`
  - `source/spec/risk-register-spec.md`
  - `source/spec/system-requirements-spec.md`
  - `source/spec/decision-register-spec.md`
  - `source/spec/user-needs-spec.md`
  - `source/spec/intended-use-spec.md`
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Apps.Chat/Design.md`
  - `source/Percolator.Apps.FileTransfer/Design.md`
  - `source/Percolator.Apps.FileTransfer.Domain/Design.md`
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/Percolator.Domain/Design.md`
  - `source/Percolator.Domain.Kernel/Design.md`
  - `source/Percolator.Infrastructure.Postgres/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure.Sqlite/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure.Windows/Design.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/Percolator.Simulator/Design.md`
  - `source/Percolator.Simulator/ui-design.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-105 — `73433869` Plan hover-pill adjacent placement (Wave 5.1)

- **Status:** pending
- **Commit:** `73433869dce73ba4101e9aa68218b3f0ba517438` (2026-12-30)
- **Scope:** Docs/plans (Desktop UI) — 1 file(s)
- **Layer specs:**
  - `source/spec/implementation-plan.spec.md`
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
- **Findings:**
  - _pending review_

### CR-106 — `042ab7e0` Seat hover pill in a reserved adjacent column (Wave 5.1)

- **Status:** pending
- **Commit:** `042ab7e0de1dab7c5e8b8265593cb7c1ef5fbde5` (2026-12-30)
- **Scope:** Desktop UI — 2 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-107 — `6ed312c8` test: satisfy canonical relay-port range and mailbox identity-key fake

- **Status:** pending
- **Commit:** `6ed312c85bd895a52ca64259ad86764e50f80a55` (2026-12-30)
- **Scope:** File transfer, Infrastructure (shared), Infrastructure.Windows — 5 file(s)
- **Layer specs:**
  - `source/Percolator.Apps.FileTransfer/Design.md`
  - `source/Percolator.Apps.FileTransfer.Domain/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Infrastructure.Windows/Design.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-108 — `5ca2f6fe` chore(plan): remove completed transfer-channel-relay plan file

- **Status:** pending
- **Commit:** `5ca2f6fe36d1c3f9af9353bc9580851974d25a5a` (2026-12-30)
- **Scope:** Docs/plans (Desktop UI) — 1 file(s)
- **Layer specs:**
  - `source/spec/implementation-plan.spec.md`
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
- **Findings:**
  - _pending review_

### CR-109 — `c93ea041` fix(relay): close 13 internet-exposure findings (C1-C3, H1-H5, M1-M5)

- **Status:** pending
- **Commit:** `c93ea041760f4722fafc3fb9bc42182c0505d614` (2026-12-30)
- **Scope:** Application, Domain, Infrastructure.Postgres, Infrastructure.Sqlite, Infrastructure (shared), Infrastructure.Windows, Relay host, Simulator — 41 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Domain/Design.md`
  - `source/Percolator.Domain.Kernel/Design.md`
  - `source/Percolator.Infrastructure.Postgres/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure.Sqlite/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure.Windows/Design.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/Percolator.Simulator/Design.md`
  - `source/Percolator.Simulator/ui-design.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-110 — `ec9a1caf` Merge branch 'fix/transfer-channel-relay'

- **Status:** pending
- **Commit:** `ec9a1cafb2c2f9d0896ea98bdb0b1f6bef7b67f2` (2026-12-30)
- **Merge commit** — review only the seam (conflict resolution, drift), not the merged content.
- **Scope:** Application, File transfer, Desktop UI, Domain, Infrastructure.Sqlite, Infrastructure (shared), Infrastructure.Windows — 32 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Apps.FileTransfer/Design.md`
  - `source/Percolator.Apps.FileTransfer.Domain/Design.md`
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/Percolator.Domain/Design.md`
  - `source/Percolator.Domain.Kernel/Design.md`
  - `source/Percolator.Infrastructure.Sqlite/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure.Windows/Design.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-111 — `e304a34e` TemplateBinding the row Background so the pill gap hit-tests

- **Status:** pending
- **Commit:** `e304a34e1498d86aeb9e44269d9f02b594165753` (2026-12-30)
- **Scope:** Desktop UI — 2 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-112 — `dca6bda5` Merge branch 'main' into polish/desktop-ux

- **Status:** pending
- **Commit:** `dca6bda58eb3ce021dbff8452892d94c87b39aa1` (2026-12-30)
- **Merge commit** — review only the seam (conflict resolution, drift), not the merged content.
- **Scope:** QMS registers, Application, Chat app, File transfer, Desktop UI, Domain, Infrastructure.Postgres, Infrastructure.Sqlite, Infrastructure (shared), Infrastructure.Windows, Relay host, Simulator — 149 file(s)
- **Layer specs:**
  - `source/spec/qms-spec.md`
  - `source/spec/design-spec.md`
  - `source/spec/risk-register-spec.md`
  - `source/spec/system-requirements-spec.md`
  - `source/spec/decision-register-spec.md`
  - `source/spec/user-needs-spec.md`
  - `source/spec/intended-use-spec.md`
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Apps.Chat/Design.md`
  - `source/Percolator.Apps.FileTransfer/Design.md`
  - `source/Percolator.Apps.FileTransfer.Domain/Design.md`
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/Percolator.Domain/Design.md`
  - `source/Percolator.Domain.Kernel/Design.md`
  - `source/Percolator.Infrastructure.Postgres/Design.md`
  - `source/Percolator.Infrastructure/Requirements.md`
  - `source/Percolator.Infrastructure.Sqlite/Design.md`
  - `source/Percolator.Infrastructure/spec/repository.spec.md`
  - `source/Percolator.Infrastructure/Design.md`
  - `source/Percolator.Infrastructure.Windows/Design.md`
  - `source/Percolator.Relay/Design.md`
  - `source/Percolator.Relay/README.md`
  - `source/Percolator.Simulator/Design.md`
  - `source/Percolator.Simulator/ui-design.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-113 — `ff5a6791` Remove ux-polish-plan — Wave 5 work landed

- **Status:** pending
- **Commit:** `ff5a67917bae372f8faaf79577be363897123cf5` (2026-12-30)
- **Scope:** Docs/plans (Desktop UI) — 1 file(s)
- **Layer specs:**
  - `source/spec/implementation-plan.spec.md`
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
- **Findings:**
  - _pending review_

### CR-114 — `f7f60570` fix merge issues

- **Status:** pending
- **Commit:** `f7f6057008a641ba7b748a9692d48aa7e875e680` (2026-12-30)
- **Scope:** Chat app — 2 file(s)
- **Layer specs:**
  - `source/Percolator.Apps.Chat/Design.md`
  - `source/SystemRequirements.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-115 — `2cb88a62` fix(groups): genesis avatar upload bypasses channel-existence gate

- **Status:** pending
- **Commit:** `2cb88a6272574dc8250c413b4e07946fca25aa43` (2026-12-30)
- **Scope:** Application, Chat app, File transfer, Desktop UI, PluginSdk — 15 file(s)
- **Layer specs:**
  - `source/Percolator.Application/Design.md`
  - `source/SystemRequirements.md`
  - `source/RiskRegister.md`
  - `source/DecisionRegister.md`
  - `source/Percolator.Apps.Chat/Design.md`
  - `source/Percolator.Apps.FileTransfer/Design.md`
  - `source/Percolator.Apps.FileTransfer.Domain/Design.md`
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/Percolator.PluginSdk/Design.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_

### CR-116 — `238349f5` fix(groups): dedup enriched peer rows in group creation dialog

- **Status:** pending
- **Commit:** `238349f56451f4089d63b51982607365e5d41c18` (2026-12-30)
- **Scope:** Desktop UI — 2 file(s)
- **Layer specs:**
  - `source/Percolator.Desktop/spec/ViewModel.spec.md`
  - `source/Percolator.Desktop/spec/View.spec.md`
  - `source/Percolator.Desktop/spec/R3.spec.md`
  - `source/Percolator.Desktop/spec/UiStateService.spec.md`
  - `source/Percolator.Desktop/spec/Style.spec.md`
  - `source/Percolator.Desktop/spec/CodeBehind.spec.md`
  - `source/Percolator.Desktop/spec/Design.md`
  - `source/SystemRequirements.md`
  - `source/DecisionRegister.md`
  - `source/unit-testing.md`
- **Findings:**
  - _pending review_
