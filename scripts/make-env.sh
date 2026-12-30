#!/usr/bin/env bash
# Writes .env with random passwords for the local stack, and says how to sign in.
set -euo pipefail
cd "$(dirname "$0")/.."

if [ -e .env ]; then
  # New passwords wouldn't match the ones the database was made with.
  echo ".env is already there, so nothing was changed." >&2
  exit 1
fi
umask 077
{
  for name in POSTGRES_PASSWORD MIGRATOR_PASSWORD APP_PASSWORD; do echo "$name=$(openssl rand -hex 24)"; done
  echo "DEMO_PASSWORD=$(openssl rand -hex 8)"
} > .env
echo "Wrote .env. Sign in as ada@example.test or ben@example.test with the DEMO_PASSWORD in it."
