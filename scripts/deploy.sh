#!/usr/bin/env bash
# Deploys the compose stack and rolls the API back to the previous image if the health check fails.
# Images are tagged paylink-api:<IMAGE_TAG> (see docker-compose.yml), so the previous release's image is still on the
# machine after a new build. Migrations are additive, so the previous image still works against the newer schema.
set -euo pipefail

: "${POSTGRES_PASSWORD:?POSTGRES_PASSWORD must be set}"
: "${IMAGE_TAG:?IMAGE_TAG must be set, for example the commit SHA}"
: "${PAYLINK_JWT_SECRET:?PAYLINK_JWT_SECRET must be set (openssl rand -base64 48)}"
export POSTGRES_PASSWORD IMAGE_TAG PAYLINK_JWT_SECRET
HEALTH_URL="${HEALTH_URL:-http://localhost:5100/health}"

for name in RABBITMQ_PASSWORD ELECTROCO_SIGNING_SECRET TOPUPNET_CALLBACK_TOKEN; do
  [[ -n "${!name:-}" ]] || echo "WARNING: $name is empty, the local-development default from docker-compose.yml is used" >&2
done

# The image the running API container uses, for example paylink-api:3f2a9c1 (empty on a first deployment).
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
previous_tag="${previous##*:}"
if [[ "$previous" != paylink-api:* ]] || ! docker image inspect "paylink-api:${previous_tag}" >/dev/null 2>&1; then
  echo "Previous image '${previous}' is not a tagged paylink-api image that is still available; roll back by hand" >&2
  exit 1
fi
if [[ "$previous_tag" == "$IMAGE_TAG" ]]; then
  echo "The previous image has the same tag as this release; nothing older to roll back to" >&2
  exit 1
fi

echo "Rolling back to ${previous}" >&2
IMAGE_TAG="$previous_tag" docker compose up -d --no-build --no-deps api
if healthy; then
  echo "Rollback succeeded; the deployment still failed" >&2
else
  echo "Rollback is unhealthy, fix by hand" >&2
fi
exit 1
