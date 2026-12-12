#!/usr/bin/env bash
set -euo pipefail

base="${BASE_URL:-http://192.168.56.10:18080}"
prometheus="${PROMETHEUS_URL:-http://192.168.56.10:9090}"
grafana="${GRAFANA_URL:-http://192.168.56.10:3000}"

curl -fsS "$base/api/health" | python3 -c 'import json,sys; assert json.load(sys.stdin)["status"] == "Healthy"'
curl -fsS "$base/version" | python3 -c 'import json,sys; assert len(json.load(sys.stdin)["version"]) == 40'
curl -fsS "$base/metrics" | grep -q '^musicstore_db_up 1$'
curl -fsS "$base/metrics" | grep -q '^musicstore_discs_total '
curl -fsS "$prometheus/-/healthy" >/dev/null
curl -fsS "$grafana/api/health" | python3 -c 'import json,sys; assert json.load(sys.stdin)["database"] == "ok"'

for query in 'up{job="musicstore"}' 'up{job="node"}' 'musicstore_db_up'; do
    curl -fsSG --data-urlencode "query=$query" "$prometheus/api/v1/query" |
        python3 -c 'import json,sys; data=json.load(sys.stdin); assert data["status"] == "success" and data["data"]["result"] and all(float(x["value"][1]) == 1 for x in data["data"]["result"])'
done

echo 'MusicStore, Prometheus, Node Exporter and Grafana checks passed'
