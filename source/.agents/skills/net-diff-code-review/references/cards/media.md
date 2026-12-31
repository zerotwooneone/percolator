# Card M — Media & Group Profile Sanitizers

- `SYS-MEDIA-METADATA-SANITIZATION` / `HAZ-PAYLOAD-METADATA-EXPOSURE` — strip EXIF/IPTC/XMP/GPS/device IDs **before** chunking+encryption; no outbound code path may bypass the sanitizer.
- `DEC-MEDIA-EXIF-SCRUBBING` — sanitization pipeline placement in Infrastructure/Media.
- `DEP-INFRA-LOCAL-BLOB-STORE` — content-addressed, atomic staging, 100 MB blob / 5 GB cache ceilings as `DomainResult` failures.
- `SYS-STREAM-AEAD-CHUNKED-TRANSFER` — 64 KB chunked AEAD, O(1) memory; no full-blob `MemoryStream` staging on the hot path.
- `INV-PLAINTEXT-ZEROIZATION` — avatar/description plaintext buffers zeroized.
- `DEC-GENESIS-BLOB-TENANCY` — genesis uploads via delegated tenancy only.
