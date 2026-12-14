#!/bin/sh
# Applies every NNN_*.sql in this folder, in order, once each. Used by docker compose (the "migrate" service)
# and by CI. Needs the standard libpq variables: PGHOST, PGPORT, PGDATABASE, PGUSER, PGPASSWORD.
set -eu

DIR="$(cd "$(dirname "$0")" && pwd)"

psql -v ON_ERROR_STOP=1 -q -c "CREATE TABLE IF NOT EXISTS schema_migrations (
    filename text PRIMARY KEY,
    applied_at timestamptz NOT NULL DEFAULT now()
);"

for file in "$DIR"/[0-9][0-9][0-9]_*.sql; do
    name="$(basename "$file")"
    done_already="$(psql -tAq -c "SELECT 1 FROM schema_migrations WHERE filename = '$name'")"
    if [ -n "$done_already" ]; then
        echo "skip   $name (already applied)"
        continue
    fi
    echo "apply  $name"
    psql -v ON_ERROR_STOP=1 -q -f "$file"
    psql -v ON_ERROR_STOP=1 -q -c "INSERT INTO schema_migrations (filename) VALUES ('$name')"
done
echo "migrations up to date"
