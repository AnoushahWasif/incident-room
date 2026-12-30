#!/usr/bin/env bash
# Runs once, when the database volume is first made. The migrator owns the tables. The app gets only what the
# migrations grant it.
set -euo pipefail

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" \
  -v migrator="${MIGRATOR_PASSWORD:?}" -v app="${APP_PASSWORD:?}" <<'SQL'
CREATE ROLE incident_room_migrator LOGIN PASSWORD :'migrator';
CREATE ROLE incident_room_app LOGIN PASSWORD :'app';
CREATE DATABASE incident_room OWNER incident_room_migrator;
REVOKE ALL ON DATABASE incident_room FROM PUBLIC;
GRANT CONNECT ON DATABASE incident_room TO incident_room_app;
SQL
