# Card Q — Spec Registers (`SystemRequirements.md`, `RiskRegister.md`, `DecisionRegister.md`, `Requirements.md`)

- Meta-specs: `source/spec/qms-spec.md`, `risk-register-spec.md`, `system-requirements-spec.md`, `decision-register-spec.md`, `deployable-requirements-spec.md`.
- **3-tier symbol rule:** zero code symbols in `SYS-*`; inward port interfaces only in `DEP-*`; concrete design details only in `Design.md`.
- **Tags:** `SYS-*`/`DEP-*` additions must carry `[Verify:]`/`[Control:]`. **`HAZ-*` entries do NOT carry `[Verify:]`** (hazards carry risk ratings + dispositions).
- **Under-spec check:** every new public port member, env key, or CLI verb must trace to a `DEP-*`/`INV-*`/Design.md entry.
- **Over-spec check:** flag `SYS-*` text asserting *mechanism* instead of *outcome*, duplicated/conflicting constraints across registers, or unverifiable requirements.
- **Reality check:** register claims must match `HEAD` behavior (seam contract 5).
