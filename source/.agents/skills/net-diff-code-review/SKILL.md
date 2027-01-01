---
name: net-diff-code-review
description: >-
  Use this skill when performing a retrospective code review of a branch, release range,
  or multi-commit diff to produce a high-signal "Closer Look" shortlist of human-review
  hotspots without wasting tokens on superseded commits or full-spec loading.
---

# Net-Diff Code Review

Review the **net diff at HEAD** sliced by subsystem rather than commit-by-commit.
Superseded edits are ignored, merge seams are resolved in the final state, and
cross-commit interactions remain visible.

## Deliverable: one "Closer Look" shortlist

Produce a single shortlist of places a human must inspect. Format per entry:

```markdown
- [blocker|high|spec-gap|test-gap] `path/to/file.cs:LINE` — why it matters (<SPEC-ID> or correctness|concurrency|security). (Append `[pre-existing]` if adjacent to, not introduced by, the diff.)
  Check: <the specific question a human must answer>
  Trigger: <caller + input that reaches it — required for blocker/high, proves reachability>
```

No per-slice summaries, no bookkeeping, no `medium`/`low` tier. Reserve `blocker`/`high`
strictly for live production code; never promote doc nits or test flakes to `high`.

## Workflow

### Step 0 — Mechanical pre-audit (0 AI tokens)
Run the pre-audit helper before reading code:

```powershell
powershell -ExecutionPolicy Bypass -File source/.agents/skills/net-diff-code-review/scripts/preaudit.ps1 -Base <base-sha>
```

Use its output to seed the plan's **Mechanical pre-audit** and **High-churn files**
sections. Do not re-grep patterns the script already checked.

### Step 1 — Slice the net diff
1. Exclude non-code noise: deleted plan/doc files, `*.Designer.cs` migrations, `.sln`/`.csproj`
   wiring-only changes, `.gitignore`, and debug/diag logs.
2. Group remaining files into cohesive subsystem slices using explicit `git diff` pathspecs
   (avoid prose exclusions like "excluding X files").
3. **Keep production slices to ~15–25 files.** If a subsystem exceeds ~25 files, split it
   into sub-slices and separate `*.Tests` into their own pass.

### Step 2 — Stage 1: high-bar scan (parallelizable per slice)
For each slice:
1. Read **only** [universal.md](./references/cards/universal.md) plus the slice's layer
   card(s) below. Do **not** load full spec files yet.
2. Inspect `git diff <base>..<head> -- <paths>` (do **not** pass `-w` on YAML/config files).
3. Flag **only**:
   - concrete correctness, concurrency, security, or privacy risks;
   - clear violations of a hard invariant on the loaded card(s);
   - suspicious workarounds or high complexity where intent is unclear.
4. **Forbidden:** style nits, naming, doc tweaks, low-severity items, already-dispositioned
   pre-audit items, or any flag raised from the diff alone without reading ~50 lines of
   surrounding `HEAD` context.
5. Only consult `git log -p --follow -- <file>` when a net-diff hunk is suspicious and
   historical intent matters.

### Step 3 — Stage 1.5: seam pass (once)
After slice scans, check cross-layer parity and deliberate dual implementations using
[seam-contracts.md](./references/seam-contracts.md).

### Step 4 — Stage 2: adversarial verification (fresh verifier pass)
Run Stage 2 in a **fresh subagent or fresh context** (never the same session that raised
the Stage-1 candidates) to avoid confirmation bias. Provide only the Stage-1 candidates
and relevant invariant cards.

For each candidate, attempt disproof in order:
- **(a) `HEAD` context:** Read ~50 lines around the site at `HEAD`. Is it already guarded
  by the caller, the same method, or a later line?
- **(b) Spec exemption:** Open the full spec / `DecisionRegister.md` only for suspected
  violations. Does an explicit decision or rule text allow it? (Unregistered precedent
  in older code is **not** an exemption.)
- **(c) Test coverage:** Is the suspected failure mode already asserted by a passing
  semantic test at `HEAD`?

A candidate survives only if all disproofs fail **and** the verifier writes a concrete
`Trigger:` ("caller X with input Y reaches this"). Record rejected candidates under the
slice's **Disproven** list with a one-line reason.

### Step 5 — Emit the shortlist
Apply hard drop criteria to survivors:
- No named spec/invariant ID **and** not a concrete `correctness`/`concurrency`/`security` bug → drop.
- No articulable production `Trigger:` (for `blocker`/`high`) → drop.
- Superseded/fixed at `HEAD` → drop.
- Pre-existing code adjacent to the diff: keep if security/blocker or newly duplicated and
  tag `[pre-existing]`; otherwise drop.
- Duplicate root cause → merge into one entry citing exemplar locations.

**Severity rubric:**
- `blocker`: live production code — reachable secret leak, privacy exposure, data loss,
  security-boundary breach, or hard invariant violation on a live path.
- `high`: live production code — hard invariant violation or concrete
  correctness/concurrency bug with a real production trigger.
- `spec-gap`: QMS/register contradiction, dangling trace, under-spec, or over-spec
  (never label `high`).
- `test-gap`: harness drift, fake skipping real guards, or missing contract-parity
  coverage that masks regressions (never label `high`).

End the shortlist with a compact **Fix-Order Summary**:
- **Tier 1 (Fix immediately):** Security, privacy, quota, and `blocker` items.
- **Tier 2 (Fix before release):** Data integrity, concurrency, correctness, and ops items.
- **Tier 3 (Follow-up / Hygiene):** `spec-gap`, `test-gap`, and low-blast-radius items.
- **Human decisions needed:** Call out any item requiring a schema/migration choice or
  architectural trade-off before an agent starts remediation.

## Layer Invariant Cards

Load only the card(s) matching the slice's scope:

- Universal (every slice): [universal.md](./references/cards/universal.md)
- Desktop UI (`Percolator.Desktop*`): [desktop.md](./references/cards/desktop.md)
- Application & Hosting (`Percolator.Application*`): [application.md](./references/cards/application.md)
- Relay host (`Percolator.Relay*`): [relay.md](./references/cards/relay.md)
- Chat & Domain (`Percolator.Apps.Chat*`, `Percolator.Domain*`, `PluginSdk`): [chat.md](./references/cards/chat.md)
- Media & Sanitizers (`Apps.Chat/Features/Media`, avatar sanitizers): [media.md](./references/cards/media.md)
- Infrastructure & Persistence (`Percolator.Infrastructure*`): [infra.md](./references/cards/infra.md)
- File Transfer (`Percolator.Apps.FileTransfer*`): [file-transfer.md](./references/cards/file-transfer.md)
- Simulator (`Percolator.Simulator*`): [simulator.md](./references/cards/simulator.md)
- Tests & Harness (`*.Tests`, `ApplicationIntegrationTests`): [tests.md](./references/cards/tests.md)
- Spec Registers (`SystemRequirements.md`, `RiskRegister.md`, `DecisionRegister.md`): [qms.md](./references/cards/qms.md)
