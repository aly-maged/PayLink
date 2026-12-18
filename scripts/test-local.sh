#!/usr/bin/env bash
# Runs the same checks as CI against real PostgreSQL and RabbitMQ started from docker-compose.yml.
# Needs: .NET 9 SDK, Docker with compose, python3. Usage: ./scripts/test-local.sh
set -euo pipefail
cd "$(dirname "$0")/.."
PYTHON="$(command -v python3 || command -v python)"
export PAYLINK_JWT_SECRET="${PAYLINK_JWT_SECRET:-local-test-secret-local-test-secret-0123456789}"
docker compose up -d --wait postgres rabbitmq
docker compose run --rm migrate                 # applies migrations/*.sql, then exits
export PAYLINK_TEST_DB="Host=localhost;Port=5432;Database=paylink;Username=paylink_user;Password=${POSTGRES_PASSWORD:-change-me-local-only}"
export PAYLINK_TEST_RABBITMQ=localhost PAYLINK_TEST_RABBITMQ_USER=paylink
export PAYLINK_TEST_RABBITMQ_PASSWORD="${RABBITMQ_PASSWORD:-change-me-local-only}"
export PAYLINK_REQUIRE_INTEGRATION=true        # fail, never skip, when a service is missing
rm -rf coverage
dotnet restore PayLink.slnx
dotnet format PayLink.slnx --verify-no-changes --no-restore
dotnet build PayLink.slnx -c Release --no-restore
dotnet test PayLink.slnx -c Release --no-build --logger "trx;LogFileName=results.trx" \
  --collect:"XPlat Code Coverage" --results-directory ./coverage
"$PYTHON" scripts/assert-no-skipped-tests.py "coverage/**/*.trx"
"$PYTHON" scripts/check-coverage.py --threshold 70 "coverage/**/coverage.cobertura.xml"
docker build -f src/PayLink.Api/Dockerfile -t paylink-api:local .
docker build -f mocks/PayLink.MockBillers/Dockerfile -t paylink-mock-billers:local .
echo "All checks passed."
