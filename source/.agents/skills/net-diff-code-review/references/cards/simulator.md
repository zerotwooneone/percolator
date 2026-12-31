# Card Sim — Simulator (`Percolator.Simulator*`)

- Anti-shortcut rules 2, 4, 5, 6, 7, 13, 14, 15 dominate:
  - Observer isolation via local DB only (r2).
  - Owned-contact fanouts only (r4).
  - Autopilot toggle ↔ `ISimulatedPersonaHost` parity (r5).
  - Failures logged + signaled on `ISimulatorStateBus`, zero bare `catch` (r6).
  - Default-GUID vs custom nickname discrimination (r7).
  - Real gRPC to relay, never `relay.Services` mutation (r13).
  - No coordinator state backdoors (r14).
  - Deterministic signal awaiting, no magic sleeps (r15).
- Every facade→VM event path must marshal to the UI thread.
