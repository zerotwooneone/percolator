# Card C — Chat, Domain & PluginSdk (`Percolator.Apps.Chat*`, `Percolator.Domain*`, `PluginSdk`)

- `INV-CHAT-CQRS-AUTHORITY` — channel aggregate is write authority; timelines via fast-path queries.
- `INV-CHAT-SENDER-AUTH` — cross-channel/sender authorization guard on every ingress.
- `INV-DUAL-EXPIRATION-GUARD` — disappearing messages enforced in two places.
- `INV-CHAT-INTRO-CONSENT-FLOW` — ask-before-introducing consent before card forwarding.
- `DEC-PAIRWISE-GROUP-INVITES` — group invites delivered over pairwise channels.
- `DEC-BUCKET-PADDING` — stepped padding before encryption (`HAZ-CIPHERTEXT-SIZE-CORRELATION`).
- `DEC-ID-ONLY-REPLIES` — reply refs carry IDs, zero plaintext.
- `DEC-SENDER-LINK-PREVIEWS` — sender-generated previews only (no recipient fetch — `SYS-UNTRUSTED-ENDPOINT-*`).
- Group fanout: MRM fanout seals only to distributed sender-key recipients; outbox defer bounded to viable pairwise deliveries.
- Domain: `INV-AGGREGATE-ENCAPSULATION`, `INV-INTERNAL-REHYDRATION` (internal-only `Rehydrate`), `INV-PURE-DOMAIN-PORTS`, kernel `INV-TIME-INVERSION` / `INV-SECRET-ZEROIZATION` (`ISensitiveSecret` + `IsZeroed`), `DEC-STRUCT-DOMAIN-RESULT`.
- PluginSdk: `INV-APPID-ISOLATION`, `INV-DESCRIPTOR-REDACTION`, `DEC-OOB-BLOB-REFERENCE`.
