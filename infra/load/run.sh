#!/usr/bin/env bash
# Load test of the local edge with k6: nginx (CDN + load balancer) in front of the API replicas, with PostgreSQL,
# Redis and RabbitMQ, all on this machine. k6 runs in a container of the Compose network (profile "load") and reaches
# the edge at https://nginx.
#
#   docker compose up -d && dotnet ef database update
#   docker compose --profile edge up -d --build
#   infra/load/run.sh                # every scenario (about 10 minutes)
#   infra/load/run.sh reads rush     # only some: reads, rush, buyers
#
# Scenarios (Docs/teste-de-carga.md):
#   reads   the event list and page by anonymous users, three times: through the edge cache, with the edge cache
#           bypassed (Redis event cache only), and with no cache at all (Features:Cache off on the replicas).
#   rush    the opening of sales: 1,000 users at once for 500 seats; then PostgreSQL is checked for double sales.
#   buyers  reserve, read and cancel in a loop at 25 to 400 buyers at once: how many PostgreSQL sustains.
#
# The edge's rate limit by IP is raised while it runs (every virtual user comes from the k6 container's IP), and each
# scenario recreates the replicas with what it needs (FEATURES_CACHE, RESERVE_PERMIT_LIMIT). At the end, the edge goes
# back to the defaults of docker-compose.yml. Raw k6 summaries go to infra/load/.data/results, and a table of the
# numbers to infra/load/.data/results/summary.md. Needs curl and jq.

set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
PROJECT="${COMPOSE_PROJECT_NAME:-ticketing-platform}"
EDGE="${EDGE_URL:-https://localhost:8443}"
REPLICAS="${API_REPLICAS:-3}"
DATA="$ROOT/infra/load/.data"
RESULTS="$DATA/results"
SEED="$DATA/seed.json"
PG_CONTAINER="ticketing-postgres"

READ_VUS="${READ_VUS:-200}"
READ_DURATION="${READ_DURATION:-60s}"
RUSH_USERS="${RUSH_USERS:-1000}"
BUYER_LEVELS="${BUYER_LEVELS:-25 50 100 200 400}"
BUYER_DURATION="${BUYER_DURATION:-30s}"

scenarios=("$@")
[[ ${#scenarios[@]} -eq 0 ]] && scenarios=(reads rush buyers)
wants() { [[ " ${scenarios[*]} " == *" $1 "* ]]; }

compose() { docker compose -p "$PROJECT" --project-directory "$ROOT" --profile edge --profile load "$@"; }
psql_value() { docker exec "$PG_CONTAINER" psql -U ticketing -d ticketing_platform -tAc "$1"; }
section() { printf '\n\033[1m%s\033[0m\n' "$1"; }

restore() {
    section "Restoring the edge to the docker-compose.yml defaults"
    compose up -d api nginx >/dev/null 2>&1 || true
}
trap restore EXIT

# Recreates the replicas (and nginx, the first time) with this scenario's settings, and waits until the edge is
# stable: 30 GETs in a row, all 200, spread over every replica, none retried. A retried GET (two addresses in
# X-Upstream) means nginx still has a replica that is gone, and a POST to it would get a 502.
setup_edge() { # features_cache reserve_permit_limit
    echo "replicas: Features:Cache=$1, RateLimiting:Reserve:PermitLimit=$2; edge rate limit by IP raised"
    FEATURES_CACHE="$1" RESERVE_PERMIT_LIMIT="$2" EDGE_RATE_LIMIT=1000000r/s EDGE_RATE_LIMIT_BURST=1000000 \
        compose up -d --scale "api=$REPLICAS" api nginx >/dev/null 2>&1
    for _ in $(seq 60); do
        local answers
        answers="$(for _ in $(seq 30); do
            curl -sk -o /dev/null -D - -w 'status %{http_code}\n' --max-time 2 "$EDGE/api/health" | tr -d '\r' |
                awk 'tolower($1) == "x-upstream:" { $1 = ""; print } $1 == "status" { print }'
        done)"
        if [[ "$(grep -c '^status 200$' <<<"$answers")" -eq 30 ]] && ! grep -q ',' <<<"$answers" &&
            [[ "$(grep -v '^status' <<<"$answers" | sort -u | wc -l)" -ge "$REPLICAS" ]]; then
            return 0
        fi
        sleep 2
    done
    echo "the $REPLICAS replicas didn't answer through the edge" >&2
    exit 1
}

# Runs one k6 script in the k6 service and copies its summary to .data/results/<name>.json.
k6_run() { # name script [-e KEY=VALUE ...]
    local name="$1" script="$2" container="ticketing-k6-$1"
    shift 2
    docker rm -f "$container" >/dev/null 2>&1 || true
    # CPU of each container while it runs (docker stats takes ~2 s a sample), to see which one is the bottleneck.
    (while true; do docker stats --no-stream --format '{{.Name}} {{.CPUPerc}}'; done >"$RESULTS/cpu-$name.txt" 2>/dev/null) &
    local sampler=$!
    compose run --name "$container" -e SEED_JSON="$(jq -c . "$SEED")" -e NAME="$name" "$@" \
        k6 run -q "/load/k6/$script" 2>&1 | grep -v -e ' Creating$' -e ' Created$' ||
        echo "  (k6 exited with an error: see above; a crossed threshold also makes it fail)"
    kill "$sampler" 2>/dev/null; wait "$sampler" 2>/dev/null || true
    docker cp "$container:/results/$name.json" "$RESULTS/$name.json" >/dev/null
    docker rm "$container" >/dev/null
}

rm -rf "$RESULTS" && mkdir -p "$RESULTS"
section "Building k6 and seeding (customers: $RUSH_USERS)"
compose build -q k6
setup_edge true 5
CUSTOMERS="$RUSH_USERS" "$ROOT/infra/load/seed.sh"

if wants reads; then
    section "Reads: $READ_VUS users for $READ_DURATION, three times"
    k6_run reads-edge reads.js -e VUS="$READ_VUS" -e DURATION="$READ_DURATION"
    k6_run reads-redis reads.js -e VUS="$READ_VUS" -e DURATION="$READ_DURATION" -e BYPASS_EDGE=1
    setup_edge false 5
    k6_run reads-db reads.js -e VUS="$READ_VUS" -e DURATION="$READ_DURATION" -e BYPASS_EDGE=1
fi

if wants rush; then
    section "Rush: $RUSH_USERS users for the seats of one event"
    setup_edge true 5
    k6_run rush rush.js -e USERS="$RUSH_USERS"

    event="$(jq -r .rush.eventId "$SEED")"
    psql_value "SELECT 'seats: ' || sum(n) || ' (' || string_agg(status || ' ' || n, ', ') || ')'
                FROM (SELECT status, count(*) n FROM tickets WHERE event_id = '$event' GROUP BY status) t" | tee "$RESULTS/rush-db.txt"
    psql_value "SELECT 'bookings: ' || count(*) || ', from the first to the last in ' ||
                coalesce(round(extract(epoch FROM max(created_at) - min(created_at))::numeric, 2), 0) || ' s'
                FROM bookings WHERE event_id = '$event'" | tee -a "$RESULTS/rush-db.txt"
    double="$(psql_value "SELECT count(*) FROM (SELECT bi.ticket_id FROM booking_items bi JOIN bookings b ON b.id = bi.booking_id
                WHERE b.event_id = '$event' AND b.status IN ('Pending', 'Confirmed') GROUP BY bi.ticket_id HAVING count(*) > 1) d")"
    mismatched="$(psql_value "SELECT count(*) FROM tickets t LEFT JOIN bookings b ON b.id = t.booking_id
                WHERE t.event_id = '$event' AND t.status = 'Reserved' AND (b.id IS NULL OR b.status <> 'Pending')")"
    echo "seats in two active bookings: $double; reserved seats without their pending booking: $mismatched" | tee -a "$RESULTS/rush-db.txt"
    if [[ "$double" != "0" || "$mismatched" != "0" ]]; then
        echo "FAIL: the rush sold a seat twice or left a seat inconsistent" >&2
        exit 1
    fi
fi

if wants buyers; then
    section "Buyers: reserve, read and cancel at $BUYER_LEVELS users at once, $BUYER_DURATION each"
    setup_edge true 1000000
    for vus in $BUYER_LEVELS; do
        k6_run "buyers-$vus" buyers.js -e VUS="$vus" -e DURATION="$BUYER_DURATION"
    done
fi

# ---- Table of the numbers ------------------------------------------------------------------------------------------

section "Summary ($RESULTS/summary.md)"
{
    echo "| Run | Requests/s | Iterations/s | Failed | Latency by request: median / p95 / p99 (ms) |"
    echo "|---|---:|---:|---:|---|"
    for run in reads-edge reads-redis reads-db rush $(for vus in $BUYER_LEVELS; do echo "buyers-$vus"; done); do
        file="$RESULTS/$run.json"
        [[ -f "$file" ]] || continue
        jq -r --arg run "$run" '
            def r: . * 10 | round / 10;
            .metrics as $m
            | [$m | to_entries[] | select(.key | test("^http_req_duration\\{name:"))
               | "\(.key | capture("name:(?<n>[^}]+)").n) \(.value.values.med | r) / \(.value.values["p(95)"] | r) / \(.value.values["p(99)"] | r)"]
              | join("; ") as $latency
            | "| \($run) | \($m.http_reqs.values.rate | round) | \($m.iterations.values.rate // 0 | round) | \(($m.http_req_failed.values.rate // 0) * 100 | r)% | \($latency) |"
        ' "$file"
    done
} | tee "$RESULTS/summary.md"

# Average CPU per container in each run, in cores (100% = one core). k6 itself is left out.
{
    echo
    echo "| Run | CPU (cores): api (sum of replicas) / postgres / redis / nginx / rabbitmq / otel-lgtm |"
    echo "|---|---|"
    for run in reads-edge reads-redis reads-db rush $(for vus in $BUYER_LEVELS; do echo "buyers-$vus"; done); do
        file="$RESULTS/cpu-$run.txt"
        [[ -f "$file" ]] || continue
        awk -v run="$run" '
            { gsub("%", "", $2) }
            $1 ~ /ticketing-k6/ { next }
            $1 ~ /-api-/ { sum["api"] += $2; next }
            { sub(/^ticketing-/, "", $1); sum[$1] += $2 }
            $1 == "postgres" { samples++ }
            END {
                if (!samples) exit
                printf "| %s | %.1f / %.1f / %.1f / %.1f / %.1f / %.1f |\n", run, sum["api"] / samples / 100,
                    sum["postgres"] / samples / 100, sum["redis"] / samples / 100, sum["nginx"] / samples / 100,
                    sum["rabbitmq"] / samples / 100, sum["otel-lgtm"] / samples / 100
            }' "$file"
    done
} | tee -a "$RESULTS/summary.md"
[[ -f "$RESULTS/rush-db.txt" ]] && { echo; cat "$RESULTS/rush-db.txt"; } | tee -a "$RESULTS/summary.md"
