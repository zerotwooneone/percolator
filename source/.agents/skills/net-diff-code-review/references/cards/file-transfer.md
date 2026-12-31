# Card F — File Transfer (`Percolator.Apps.FileTransfer*`)

- `INV-VERIFY-BEFORE-WRITE` — Merkle-verify piece before disk write.
- `INV-POOLED-STREAM-BUFFERS` — use pooled buffers for transfer streams.
- `INV-EPHEMERAL-SESSION-LISTENER` — on-demand sockets, atomic teardown on stop/removal/lock (`HAZ-DIRECT-TRANSFER-LISTENER-EXPOSURE`).
- `INV-STANDARD-CRYPTO-ONLY` — standard crypto primitives only.
- `INV-CHANNEL-AUTHORITATIVE-RELAY` — all coordination endpoints resolved from local channel state; never peer-supplied without consent (`SYS-UNTRUSTED-ENDPOINT-CONSENT`, `SYS-UNTRUSTED-ENDPOINT-SSRF-DENIAL`).
- `INV-SILENT-OFFER-STAGING` — silent offer staging rules honored.
- `DEC-DUAL-PLANE-TRANSFER`, `DEC-PRIVACY-GATED-PEX` (RAM-only swarm presence, E2E-only candidate signaling), `DEC-TWO-TIER-MANIFEST`.
- Domain: `INV-PORTABLE-PATH-SANITIZATION` (`HAZ-PATH-TRAVERSAL-OVERWRITE`), `DEC-CONTIGUOUS-VIRTUAL-STREAM`, `DEC-DOMAIN-SEPARATED-MERKLE`.
- `DEC-CANONICAL-PORT-RANGE` — 5100–5199 enforced end-to-end.
