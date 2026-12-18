# Local deployment

A push to `main` runs build and tests, builds the image, then deploys on a self-hosted runner.

## One-time setup (on the team laptop)
1. Install Docker (with compose), Git and curl. On Windows the job uses Git Bash.
2. GitHub: Settings → Actions → Runners → New self-hosted runner. Follow the commands shown there.
3. GitHub: Settings → Secrets and variables → Actions → add `POSTGRES_PASSWORD`.
   It must match the password the database volume was first created with.

Keep the repository private: a self-hosted runner executes repository code on your machine.

## Health check and rollback
`scripts/deploy.sh` waits for `GET /health`. If it fails, the script restarts the previous API image and
the job fails. Manual rollback to an earlier commit:

    IMAGE_TAG=<old-sha> docker compose up -d --no-build --no-deps api

## Rollback details (18 Dec 2026)
Compose now tags images `paylink-api:<IMAGE_TAG>`, so the previous release's image stays on the machine and `deploy.sh` can
restart it. The very first deploy after this change has no tagged previous image, so a failure then needs a manual fix.
Set all repository secrets listed in the workflow: an empty one silently falls back to the local-development default.
