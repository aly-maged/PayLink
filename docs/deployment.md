# Deployment, Health Checks, Rollback, and Environment Comparison

This document covers the actual PayLink deployment pipeline defined in `.github/workflows/dotnet.yml`, `docker-compose.yml`, and `scripts/deploy.sh`.

## 1. CI/CD Pipeline Overview

Workflow file: `.github/workflows/dotnet.yml` (triggers on push and pull request to `main`).

| Job | Runner | Dependencies | Key Steps |
|---|---|---|---|
| `build-and-test` | `ubuntu-latest` | — | Starts `postgres:17` and `rabbitmq:4.1-management` service containers; runs `dotnet restore`, `dotnet format --verify-no-changes`, `dotnet build -c Release`, `sh migrations/run.sh`, `dotnet test` (with `PAYLINK_REQUIRE_INTEGRATION=true`, TRX + Cobertura), `scripts/assert-no-skipped-tests.py`, `reportgenerator`, `scripts/check-coverage.py --threshold 70`, uploads `coverage-report` artifact, validates `docker compose config --quiet`, and builds `paylink-api:<sha>` and `paylink-mock-billers:<sha>` images. |
| `smoke-test` | `ubuntu-latest` | `build-and-test` | Runs `docker compose up -d --build`, polls `GET http://localhost:5100/health` (up to 60 × 2 s), runs `bash scripts/smoke.sh` (register, login, 401 checks, top-up, inquiry, D-16 mismatch, pay, idempotency, insufficient funds, AquaCo `000` refusal/refund, logout), dumps logs on failure, tears down with `docker compose down -v`. |
| `deploy` | `self-hosted` | `build-and-test`, `smoke-test` | Runs **only** on `push` to `main` (`concurrency: paylink-deploy`). Checks out repo and runs `./scripts/deploy.sh` with `IMAGE_TAG=<github.sha>` and GitHub Actions secrets. |

## 2. One-Time Setup (Self-Hosted Runner)

1. Install Docker (with Compose v2), Git, and `curl` on the host machine. On Windows, GitHub Actions executes `deploy` with `shell: bash` (Git Bash is required).
2. In GitHub: **Settings → Actions → Runners → New self-hosted runner** and follow the registration instructions.
3. Keep the repository **private**: a self-hosted runner executes repository code directly on the host machine.
4. In GitHub: **Settings → Secrets and variables → Actions**, configure all workflow secrets listed below.

### Required and Optional Secrets

| Secret | Required? | Purpose |
|---|---|---|
| `POSTGRES_PASSWORD` | **Required** | Must match the password used when the `postgres_data` volume was first initialized. `deploy.sh` aborts if unset. |
| `PAYLINK_JWT_SECRET` | **Required** | HS256 signing secret (minimum 32 bytes, e.g. `openssl rand -base64 48`). API refuses to start outside Development without it. |
| `RABBITMQ_PASSWORD` | Strongly recommended | Password for RabbitMQ `paylink` user. If empty, `deploy.sh` logs a warning and Compose falls back to `change-me-local-only`. |
| `ELECTROCO_SIGNING_SECRET` | Strongly recommended | Shared HMAC-SHA256 secret for ElectroCo v2 API and mock. If empty, Compose falls back to `change-me-local-only`. |
| `TOPUPNET_CALLBACK_TOKEN` | Strongly recommended | Shared secret for `X-Callback-Token` on `POST /api/callbacks/topupnet`. If empty, Compose falls back to `local-callback-token`. |
| `PAYLINK_ADMIN_EMAIL` | Optional (first boot) | Initial bootstrap admin email; used only while no active admin exists. |
| `PAYLINK_ADMIN_PASSWORD` | Optional (first boot) | Initial bootstrap admin password (10+ chars, letters & digits); must be changed at first login. |

> **Warning:** Leaving `RABBITMQ_PASSWORD`, `ELECTROCO_SIGNING_SECRET`, or `TOPUPNET_CALLBACK_TOKEN` blank in GitHub Secrets silently falls back to the local-development defaults in `docker-compose.yml` (though `deploy.sh` prints a warning to stderr).

## 3. Health Checks

| Component | Check | Healthy Condition | Interval / Retries |
|---|---|---|---|
| `paylink-api` | `GET http://localhost:5100/health` | HTTP `200` `{"status":"healthy"}` after executing `SELECT 1` against PostgreSQL (returns `503` `{"status":"unhealthy"}` on DB failure) | `deploy.sh`: 30 attempts × 2 s (max ~60 s); CI `smoke-test`: 60 × 2 s |
| `paylink-api` (liveness) | `GET http://localhost:5100/` | HTTP `200` `{"message":"PayLink API is running"}` | Used by `PayLink.Gui` `/gui-health` |
| `paylink-db` | `pg_isready -U paylink_user -d paylink` | Exit code `0` | 5 s interval, 5 s timeout, 5 retries |
| `paylink-migrate` | `sh /migrations/run.sh` | `service_completed_successfully` | One-shot before `api` starts |
| `paylink-rabbitmq` | `rabbitmq-diagnostics -q check_port_connectivity` | Exit code `0` | 10 s interval, 10 s timeout, 10 retries, 20 s start period |
| `paylink-mock-billers` | Container started (`service_started`) | Process running on port 5200 | **No Docker healthcheck defined** |

## 4. Rollback Mechanism and Limitations

Images are tagged `paylink-api:${IMAGE_TAG:-local}` and `paylink-mock-billers:${IMAGE_TAG:-local}` in `docker-compose.yml`, keeping previous releases on the host instead of overwriting a single `:latest` tag.

Before running `docker compose up -d --build`, `scripts/deploy.sh` inspects the running `paylink-api` container image (`previous`). If deployment or the `/health` loop fails, it runs:

```bash
IMAGE_TAG="$previous_tag" docker compose up -d --no-build --no-deps api
```

and re-checks `/health`. The job still exits `1` to flag the failed release. Manual rollback:

```bash
IMAGE_TAG=<old-sha> docker compose up -d --no-build --no-deps api
```

### Known Rollback Limitations

1. **First deploy has no rollback target:** On a clean machine (or immediately after adopting commit-SHA image tagging), there is no previous `paylink-api:<sha>` image; failure requires manual recovery.
2. **Same-tag re-deploy cannot roll back:** Re-running a workflow for the exact same commit SHA results in `previous_tag == IMAGE_TAG`; `deploy.sh` refuses to roll back.
3. **Image cleanup risk:** If someone runs `docker image prune -a` on the runner, the previous tagged image is gone and automatic rollback fails.
4. **API-only rollback:** `deploy.sh` restarts only the `api` container (`--no-deps`). It does **not** roll back `mock-billers`, RabbitMQ configuration, or environment variables.
5. **No database schema rollback:** Migrations (`migrations/001`–`008`) are **forward-only and additive**. There are no `down` scripts. Breaking schema changes cannot be reverted automatically; rollbacks rely on backward-compatible additive migrations.
6. **Shallow health check:** `/health` verifies PostgreSQL (`SELECT 1`), not RabbitMQ connectivity, mock biller reachability, or background worker liveness. An API with a misconfigured broker or `ELECTROCO_SIGNING_SECRET` still passes `/health`.
7. **No automated GUI deployment:** `PayLink.Gui` is not containerized in `docker-compose.yml` and is started manually (`dotnet run --project gui/PayLink.Gui`).
8. **No container image registry:** Images are built locally on the runner host rather than pulled from GHCR/Docker Hub, so builds happen per host and cannot be promoted identically across multiple nodes.
9. **Single host / no zero-downtime:** `docker compose up -d` replaces the single `paylink-api` container in place, causing brief downtime during restart.
10. **No automated alerting or log aggregation:** Failures surface only in GitHub Actions logs and `docker compose logs`.

## 5. Local (Self-Hosted) vs. Cloud Deployment Comparison

| Dimension | Local Self-Hosted Docker Compose (Current) | Cloud Deployment (e.g. Managed PaaS / Kubernetes) |
|---|---|---|
| **Cost** | \$0 hosting cost (runs on team laptop/VM) | Monthly cost for compute, managed PostgreSQL, managed RabbitMQ, TLS/ingress |
| **Uptime & Availability** | Depends on host laptop staying powered on and online; single point of failure | High availability, multi-AZ databases/brokers, automatic node replacement |
| **Scaling** | Vertical on one machine only; single API and single RabbitMQ node | Horizontal autoscaling for stateless API replicas; clustered broker & read replicas |
| **Security & Secrets** | GitHub Secrets → runner bash env; private repo required because runner executes code locally; plain HTTP on localhost | Dedicated secret manager (Key Vault / Secrets Manager), OIDC auth, managed TLS, WAF, private VPC |
| **Deployment Speed & Registry** | Builds directly on host; fast for small teams, no external push needed | Pushes immutable versioned images to a registry (GHCR/ECR/ACR), enabling multi-env promotion |
| **Rollback Strategy** | Manual or script-based `paylink-api:<sha>` container restart (`--no-deps`), brief downtime | Blue/green or canary rollouts with instant traffic shift, revision history, and DB point-in-time recovery |
| **Health Checks & Observability** | `GET /health` + `docker compose logs` | Liveness/readiness probes, centralized logs, metrics (Prometheus/Grafana), distributed tracing, alerting |
| **Networking & HTTPS** | Localhost ports (`5100`, `5200`, `5300`, `5432`, `5672`, `15672`); no TLS | Public domain with automatic TLS certificates and restricted DB/broker network access |
| **Best Fit** | University project evaluation, reproducible local demo, zero-budget CI/CD proof | Production fintech workload handling real customer funds and regulatory audits |

## 6. Local CI/CD Verification Status

- `.github/workflows/dotnet.yml` and `docker-compose.yml` are valid YAML and `scripts/deploy.sh` passes `bash -n`.
- **No live GitHub Actions run screenshot or green pipeline URL is included in this repository archive.** Check the repository's **Actions** tab on GitHub and confirm a real push to `main` completes `build-and-test`, `smoke-test`, and `deploy` before citing CI/CD as live-verified.
