#!/bin/bash
# Pulls the latest main and rebuilds the server, stamping the release version and commit into it (GET /v1/version).
# Run from anywhere: deploy/update.sh
set -euo pipefail
cd "$(dirname "$0")/.."

git pull --ff-only
git fetch --tags --quiet

export OFFBEAT_VERSION="$(git describe --tags --abbrev=0 --match 'v*' 2>/dev/null | sed 's/^v//' || echo 0.0.0)"
export OFFBEAT_COMMIT="$(git rev-parse --short HEAD)"

docker compose -f deploy/compose.yaml --env-file deploy/.env up -d --build
echo "Deployed ${OFFBEAT_VERSION} (${OFFBEAT_COMMIT})."
