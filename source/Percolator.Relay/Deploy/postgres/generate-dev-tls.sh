#!/usr/bin/env bash
# =============================================================================
# generate-dev-tls.sh — DEV-ONLY self-signed Postgres TLS assets.
#
# Produces:
#   <this dir>/tls/server.crt   self-signed server certificate (public)
#   <this dir>/tls/server.key   server private key (mode 0600)
#
# The dev stack mounts both into postgres:17 via compose `secrets:` so the
# relay exercises its SslMode.Require path end-to-end (INV-PG-ENCRYPTED-DB-LINK
# — SslMode.Disable is never used). Production Postgres is external/managed
# and should use SslMode.VerifyFull (see Deploy/README.md).
#
# Usage:  bash generate-dev-tls.sh [--force]
# =============================================================================
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
outdir="$here/tls"

if [[ "${1:-}" != "--force" && -f "$outdir/server.crt" && -f "$outdir/server.key" ]]; then
    echo "TLS assets already exist in $outdir (use --force to regenerate)." >&2
    exit 0
fi

mkdir -p "$outdir"
umask 077

openssl req -x509 -newkey rsa:2048 -nodes -days 365 \
    -keyout "$outdir/server.key" \
    -out    "$outdir/server.crt" \
    -subj "/CN=postgres" \
    -addext "subjectAltName=DNS:postgres,DNS:localhost,IP:127.0.0.1,IP:::1" \
    -addext "basicConstraints=critical,CA:FALSE" \
    -addext "keyUsage=critical,digitalSignature,keyEncipherment" \
    -addext "extendedKeyUsage=serverAuth"

chmod 600 "$outdir/server.key"
chmod 644 "$outdir/server.crt"

cat >&2 <<'EOF'
Wrote DEV-ONLY self-signed Postgres TLS assets to Deploy/postgres/tls/.
These files are placeholders for the local dev stack only — never reuse
them in production, and never commit real CA-issued key material here.
EOF
