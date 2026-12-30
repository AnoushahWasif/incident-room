#!/usr/bin/env bash
# For CI: a throwaway PostgreSQL with the two roles, and its connection strings for the steps after this one.
# The passwords are made for the run and the database is only reachable from the runner itself.
set -euo pipefail

owner="$(openssl rand -hex 24)"; migrator="$(openssl rand -hex 24)"; app="$(openssl rand -hex 24)"
docker run -d --name db -e POSTGRES_PASSWORD="$owner" -p 127.0.0.1:5432:5432 \
  postgres:18.7@sha256:64c8b0d31e4ab6ea665e8426ea406a94bf52de3c05b3a4a8bf713704eefa9328 -c max_connections=300 > /dev/null
for _ in $(seq 30); do docker exec db pg_isready -q -h 127.0.0.1 && break; sleep 1; done
docker exec -i db psql -q -v ON_ERROR_STOP=1 -U postgres -v migrator="$migrator" -v app="$app" <<'SQL'
CREATE ROLE incident_room_migrator LOGIN PASSWORD :'migrator';
CREATE ROLE incident_room_app LOGIN PASSWORD :'app';
CREATE DATABASE incident_room OWNER incident_room_migrator;
SQL
{
  echo "ConnectionStrings__Migrator=Host=127.0.0.1;Database=incident_room;Username=incident_room_migrator;Password=$migrator"
  echo "ConnectionStrings__App=Host=127.0.0.1;Database=incident_room;Username=incident_room_app;Password=$app"
} >> "$GITHUB_ENV"
