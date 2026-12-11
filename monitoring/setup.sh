#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
umask 077
mkdir -p secrets
chmod 700 secrets
if [[ ! -s secrets/grafana_admin_password ]]; then
    openssl rand -hex 24 > secrets/grafana_admin_password
fi
chmod 644 secrets/grafana_admin_password
printf 'Grafana password is in %s/secrets/grafana_admin_password\n' "$PWD"
