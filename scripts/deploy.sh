#!/usr/bin/env bash
# Deploys the compose stack and rolls the API back to the previous image if the health check fails.
# Migrations are additive, so the previous image still works against the newer schema.
set -euo pipefail

: "${POSTGRES_PASSWORD:?POSTGRES_PASSWORD must be set}"
: "${IMAGE_TAG:?IMAGE_TAG must be set, for example the commit SHA}"
: "${PAYLINK_JWT_SECRET:?PAYLINK_JWT_SECRET must be set (openssl rand -base64 48)}"
export POSTGRES_PASSWORD IMAGE_TAG PAYLINK_JWT_SECRET
HEALTH_URL="${HEALTH_URL:-http://localhost:5100/health}"

previous="$(docker inspect --format '{{.Config.Image}}' paylink-api 2>/dev/null || true)"

healthy() {
  for _ in $(seq 1 "${HEALTH_ATTEMPTS:-30}"); do
    curl --fail --silent --max-time 3 "$HEALTH_URL" >/dev/null && return 0
    sleep "${HEALTH_DELAY:-2}"
  done
  return 1
}

if docker compose up -d --build && healthy; then
  echo "Deployed paylink-api:${IMAGE_TAG}"
  exit 0
fi

echo "Deployment of paylink-api:${IMAGE_TAG} failed" >&2
docker compose logs --tail 50 migrate api >&2 || true

if [[ -z "$previous" ]]; then
  echo "No previous image to roll back to" >&2
  exit 1
fi

echo "Rolling back to ${previous}" >&2
IMAGE_TAG="${previous##*:}" docker compose up -d --no-build --no-deps api
healthy && echo "Rollback succeeded" >&2 || echo "Rollback is unhealthy, fix by hand" >&2
exit 1
