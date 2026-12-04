#!/usr/bin/env bash
# Smoke test of the local edge: nginx (TLS, CDN cache, rate limit by IP, load balancing) in front of N API instances.
# It checks what only shows with the edge running, through https://localhost:8443, and prints PASS/FAIL per check.
#
#   docker compose up -d && dotnet ef database update
#   docker compose --profile edge up -d --build
#   infra/local/smoke-test.sh
#
# It creates its own data (an organizer promoted through psql, a venue, a published event with tickets, a customer),
# stops one API replica and scales to 4 and back to 3. The rate limit check runs last: every request comes from the
# same IP. Needs curl and jq. See Docs/borda.md.

set -uo pipefail

EDGE="${EDGE_URL:-https://localhost:8443}"
EDGE_HTTP="${EDGE_HTTP_URL:-http://localhost:8080}"
PROJECT="${COMPOSE_PROJECT_NAME:-ticketing-platform}"
REPLICAS="${API_REPLICAS:-3}"
PG_CONTAINER="ticketing-postgres"
NGINX_CONTAINER="ticketing-nginx"

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
TMP="$(mktemp -d)"
FAILURES=0
STOPPED_REPLICA=""
SSE_PIDS=()

compose() { docker compose -p "$PROJECT" --project-directory "$ROOT" --profile edge "$@"; }

cleanup() {
    for pid in "${SSE_PIDS[@]}"; do kill "$pid" 2>/dev/null; done
    # Leave the edge as it was, even when a check failed halfway.
    [[ -n "$STOPPED_REPLICA" ]] && docker start "$STOPPED_REPLICA" >/dev/null 2>&1
    rm -rf "$TMP"
}
trap cleanup EXIT

pass() { printf '  \033[32mPASS\033[0m  %s\n' "$1"; }
fail() { printf '  \033[31mFAIL\033[0m  %s\n' "$1"; [[ $# -gt 1 ]] && printf '        %s\n' "$2"; FAILURES=$((FAILURES + 1)); }
check() { if [[ "$2" == "true" ]]; then pass "$1"; else fail "$1" "${3:-}"; fi; }
section() { printf '\n\033[1m%s\033[0m\n' "$1"; }

# curl through the edge; the certificate is self-signed.
edge() { curl -sk --max-time 10 "$@"; }

# Response header (lowercase name) of a GET, or empty.
header_of() { edge -o /dev/null -D - "${@:2}" | tr -d '\r' | awk -v h="$1:" 'tolower($1) == h { $1 = ""; sub(/^ /, ""); print }'; }

# Distinct instances (X-Upstream) that answered N requests to a path.
upstreams() {
    local n="$1" path="$2"
    for _ in $(seq "$n"); do header_of x-upstream "$EDGE$path"; done | grep -v '^$' | sort -u
}

psql_value() { docker exec "$PG_CONTAINER" psql -U ticketing -d ticketing_platform -tAc "$1"; }

# ---------------------------------------------------------------------------------------------------------------------

section "0. Prerequisites"
for container in "$NGINX_CONTAINER" "$PG_CONTAINER"; do
    if [[ "$(docker inspect -f '{{.State.Running}}' "$container" 2>/dev/null)" != "true" ]]; then
        echo "  $container isn't running. Start the edge: docker compose --profile edge up -d --build"
        exit 2
    fi
done
for i in $(seq 30); do
    [[ "$(edge -o /dev/null -w '%{http_code}' "$EDGE/api/health")" == "200" ]] && break
    sleep 1
done
pass "the edge answers at $EDGE"

section "1. nginx config"
check "nginx -t" "$(docker exec "$NGINX_CONTAINER" nginx -t >/dev/null 2>&1 && echo true)"

section "2. TLS and redirect"
redirect="$(curl -s -o /dev/null -w '%{http_code} %{redirect_url}' "$EDGE_HTTP/api/health")"
check "http redirects to https (301)" "$([[ "$redirect" == "301 https://localhost:8443/api/health" ]] && echo true)" "got: $redirect"
tls="$(edge -o /dev/null -w '%{http_code} %{scheme}' "$EDGE/api/health")"
check "GET /api/health over TLS is 200" "$([[ "${tls,,}" == "200 https" ]] && echo true)" "got: $tls"

section "3. Load balancing"
mapfile -t seen < <(upstreams 30 /api/health)
check "30 requests reach the $REPLICAS instances" "$([[ ${#seen[@]} -eq $REPLICAS ]] && echo true)" "instances: ${seen[*]}"

# ---- Data: organizer, venue with a seated section, published event with tickets, customer -------------------------

section "Setup"
stamp="$(date +%s%N)"
password="s3nha-forte"
register_and_login() { # email, cookie jar
    edge -o /dev/null -H 'Content-Type: application/json' \
        -d "{\"name\":\"Edge Smoke\",\"email\":\"$1\",\"password\":\"$password\"}" "$EDGE/api/auth/register"
    [[ -n "${3:-}" ]] && $3 "$1"
    edge -o /dev/null -c "$2" -H 'Content-Type: application/json' \
        -d "{\"email\":\"$1\",\"password\":\"$password\"}" "$EDGE/api/auth/login"
}
promote_to_organizer() {
    psql_value "INSERT INTO user_roles (user_id, role_id) SELECT id, 2 FROM users WHERE email = '$1' ON CONFLICT DO NOTHING" >/dev/null
}

organizer="edge.organizer.$stamp@example.com"
customer="edge.customer.$stamp@example.com"
register_and_login "$organizer" "$TMP/organizer.jar" promote_to_organizer
register_and_login "$customer" "$TMP/customer.jar"

venue="$(edge -b "$TMP/organizer.jar" -H 'Content-Type: application/json' -d '{
    "name": "Edge Arena '"$stamp"'", "address": "Rua da Borda, 1", "city": "Edge City", "state": "SP", "country": "BR",
    "sections": [{ "name": "Setor A", "type": "seated", "rows": [{ "label": "A", "seatCount": 10 }] }]
}' "$EDGE/api/venues")"
venue_id="$(jq -r '.id // empty' <<<"$venue")"
section_id="$(jq -r '.sections[0].id // empty' <<<"$venue")"

starts="$(date -u -d '+30 days' +%Y-%m-%dT%H:00:00Z)"
ends="$(date -u -d '+30 days 3 hours' +%Y-%m-%dT%H:00:00Z)"
event_id="$(edge -b "$TMP/organizer.jar" -H 'Content-Type: application/json' -d '{
    "name": "Edge Show '"$stamp"'", "description": "Smoke test of the edge.", "category": "show",
    "venueId": "'"$venue_id"'", "startsAt": "'"$starts"'", "endsAt": "'"$ends"'"
}' "$EDGE/api/events" | jq -r '.id // empty')"
edge -o /dev/null -b "$TMP/organizer.jar" -H 'Content-Type: application/json' \
    -d "{\"sections\":[{\"sectionId\":\"$section_id\",\"price\":100.0}]}" "$EDGE/api/events/$event_id/tickets"
published="$(edge -o /dev/null -w '%{http_code}' -b "$TMP/organizer.jar" -X POST "$EDGE/api/events/$event_id/publish")"
ticket_id="$(edge "$EDGE/api/events/$event_id/tickets/sections/$section_id" |
    jq -r '[.seats[] | select(.status == "available")][0].ticketId // empty')"

if [[ -z "$venue_id" || -z "$event_id" || "$published" != "200" || -z "$ticket_id" ]]; then
    fail "setup" "venue=$venue_id event=$event_id publish=$published ticket=$ticket_id"
    exit 1
fi
pass "published event $event_id with a free seat"

# ---------------------------------------------------------------------------------------------------------------------

section "4. Session across instances"
codes="$(for _ in $(seq 9); do edge -o /dev/null -w '%{http_code}\n' -b "$TMP/customer.jar" "$EDGE/api/auth/me"; done | sort -u | tr '\n' ' ')"
mapfile -t seen < <(for _ in $(seq 9); do header_of x-upstream -b "$TMP/customer.jar" "$EDGE/api/auth/me"; done | sort -u)
check "GET /api/auth/me is 200 on every instance (session and cookie keys in PostgreSQL)" \
    "$([[ "$codes" == "200 " && ${#seen[@]} -ge 2 ]] && echo true)" "codes: $codes instances: ${seen[*]}"

section "5. Client IP"
session_ip="$(psql_value "SELECT s.ip_address FROM user_sessions s JOIN users u ON u.id = s.user_id WHERE u.email = '$customer' ORDER BY s.created_at DESC LIMIT 1")"
login_ip="$(docker logs "$NGINX_CONTAINER" 2>&1 | grep '"POST /api/auth/login' | tail -1 | awk '{ print $1 }')"
nginx_ip="$(docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' "$NGINX_CONTAINER")"
check "the session keeps the client's IP ($login_ip), not nginx's ($nginx_ip)" \
    "$([[ -n "$session_ip" && "$session_ip" == "$login_ip" && "$session_ip" != "$nginx_ip" ]] && echo true)" "session ip: $session_ip"

section "6. CDN cache"
first="$(header_of x-cache-status "$EDGE/api/events/$event_id")"
second="$(header_of x-cache-status "$EDGE/api/events/$event_id")"
check "event details: MISS, then HIT" "$([[ "$first" == "MISS" && "$second" == "HIT" ]] && echo true)" "got: $first, $second"

cache_control="$(header_of cache-control "$EDGE/api/events/$event_id")"
check "event details: public for shared caches only (s-maxage)" \
    "$([[ "$cache_control" == "public, max-age=0, s-maxage=10" ]] && echo true)" "got: $cache_control"

logged_status="$(header_of x-cache-status -b "$TMP/organizer.jar" "$EDGE/api/events/$event_id")"
logged_control="$(header_of cache-control -b "$TMP/organizer.jar" "$EDGE/api/events/$event_id")"
check "logged in: BYPASS, private, no-store" \
    "$([[ "$logged_status" == "BYPASS" && "$logged_control" == "private, no-store" ]] && echo true)" "got: $logged_status, $logged_control"

seat_map="$(for _ in 1 2; do header_of x-cache-status "$EDGE/api/events/$event_id/tickets/sections/$section_id"; done | tr -d '\n')"
check "seat map: never cached" "$([[ -z "$seat_map" ]] && echo true)" "X-Cache-Status: $seat_map"

venue_first="$(header_of x-cache-status "$EDGE/api/venues/$venue_id")"
venue_second="$(header_of x-cache-status "$EDGE/api/venues/$venue_id")"
check "venue (seat layout): MISS, then HIT" "$([[ "$venue_first" == "MISS" && "$venue_second" == "HIT" ]] && echo true)" "got: $venue_first, $venue_second"

list_a="$(header_of x-cache-status "$EDGE/api/events?city=a$stamp")"
list_b="$(header_of x-cache-status "$EDGE/api/events?city=b$stamp")"
check "list: each query string is its own cache key" "$([[ "$list_a" == "MISS" && "$list_b" == "MISS" ]] && echo true)" "got: $list_a, $list_b"

section "7. SSE through the edge"
for i in 1 2 3; do
    curl -sk -N --max-time 30 -D "$TMP/sse$i.headers" -o "$TMP/sse$i.body" "$EDGE/api/events/$event_id/tickets/stream" &
    SSE_PIDS+=($!)
    sleep 0.3
done
sleep 1.5
ready=0
for i in 1 2 3; do grep -q '^event: ready' "$TMP/sse$i.body" 2>/dev/null && ready=$((ready + 1)); done
check "the 3 streams get 'ready' within 2 s (no buffering)" "$([[ $ready -eq 3 ]] && echo true)" "ready: $ready/3"

mapfile -t seen < <(for i in 1 2 3; do tr -d '\r' <"$TMP/sse$i.headers" | awk 'tolower($1) == "x-upstream:" { print $2 }'; done | sort -u)
check "least_conn spreads the 3 streams over 3 instances" "$([[ ${#seen[@]} -eq 3 ]] && echo true)" "instances: ${seen[*]}"

reserve="$(edge -o /dev/null -w '%{http_code}' -b "$TMP/customer.jar" -H 'Content-Type: application/json' \
    -d "{\"eventId\":\"$event_id\",\"ticketIds\":[\"$ticket_id\"]}" "$EDGE/api/bookings")"
got=0
for _ in $(seq 20); do
    got=0
    for i in 1 2 3; do grep -q "$ticket_id" "$TMP/sse$i.body" 2>/dev/null && got=$((got + 1)); done
    [[ $got -eq 3 ]] && break
    sleep 0.25
done
check "a reservation (HTTP $reserve) reaches the 3 streams (RabbitMQ fanout across instances)" \
    "$([[ "$reserve" == "201" && $got -eq 3 ]] && echo true)" "streams with the seat change: $got/3"
for pid in "${SSE_PIDS[@]}"; do kill "$pid" 2>/dev/null; done
SSE_PIDS=()

section "8. Failover"
STOPPED_REPLICA="$PROJECT-api-1"
docker stop -t 5 "$STOPPED_REPLICA" >/dev/null
# Right after the stop, nginx still has the dead replica: the request that hits it is retried on another instance.
# At most one may get a 502, if nginx refreshes the DNS while that retry runs (see the resolver comment in nginx.conf.template).
codes="$(for _ in $(seq 20); do edge -o /dev/null -w '%{http_code}\n' "$EDGE/api/events/$event_id/tickets"; done)"
ok="$(grep -c '^200$' <<<"$codes")"
check "right after a replica goes down, GETs keep working ($ok/20 200, at most 1 lost in the DNS refresh)" \
    "$([[ $ok -ge 19 ]] && echo true)" "codes: $(sort <<<"$codes" | uniq -c | tr -s ' ' | tr '\n' ',')"
sleep 6
codes="$(for _ in $(seq 20); do edge -o /dev/null -w '%{http_code}\n' "$EDGE/api/events/$event_id/tickets"; done)"
ok="$(grep -c '^200$' <<<"$codes")"
mapfile -t seen < <(upstreams 12 /api/health)
check "after the DNS refresh, the dead replica is out of the pool: 20/20 200 on $((REPLICAS - 1)) instances" \
    "$([[ $ok -eq 20 && ${#seen[@]} -eq $((REPLICAS - 1)) ]] && echo true)" "200s: $ok, instances: ${seen[*]}"
docker start "$STOPPED_REPLICA" >/dev/null
STOPPED_REPLICA=""
back=0
for _ in $(seq 30); do
    mapfile -t seen < <(upstreams 12 /api/health)
    [[ ${#seen[@]} -eq $REPLICAS ]] && back=1 && break
    sleep 1
done
check "the replica is back in the pool" "$([[ $back -eq 1 ]] && echo true)" "instances: ${seen[*]}"

section "9. Scale without restarting nginx"
nginx_started="$(docker inspect -f '{{.State.StartedAt}}' "$NGINX_CONTAINER")"
compose up -d --no-recreate --scale api=$((REPLICAS + 1)) api >/dev/null 2>&1
scaled=0
for _ in $(seq 40); do
    mapfile -t seen < <(upstreams 16 /api/health)
    [[ ${#seen[@]} -eq $((REPLICAS + 1)) ]] && scaled=1 && break
    sleep 1
done
check "--scale api=$((REPLICAS + 1)): the new instance joins the pool" \
    "$([[ $scaled -eq 1 && "$(docker inspect -f '{{.State.StartedAt}}' "$NGINX_CONTAINER")" == "$nginx_started" ]] && echo true)" \
    "instances: ${seen[*]}"
compose up -d --no-recreate --scale api="$REPLICAS" api >/dev/null 2>&1

section "10. Rate limit by IP"
seq 400 | xargs -P 50 -I{} curl -sk -o /dev/null -w '%{http_code}\n' "$EDGE/api/health" >"$TMP/burst"
limited="$(grep -c '^429$' "$TMP/burst")"
check "a burst of 400 requests gets 429s ($limited)" "$([[ $limited -gt 0 ]] && echo true)"

edge -D "$TMP/429.headers" -o "$TMP/429.body" "$EDGE/api/health" >/dev/null
for _ in $(seq 100); do
    [[ "$(head -1 "$TMP/429.headers")" == *429* ]] && break
    edge -D "$TMP/429.headers" -o "$TMP/429.body" "$EDGE/api/health" >/dev/null &
    edge -o /dev/null "$EDGE/api/health" & edge -o /dev/null "$EDGE/api/health" & wait
done
check "429 has Retry-After and the API's error body" \
    "$(grep -qi '^retry-after: 1' "$TMP/429.headers" && [[ "$(jq -r .code "$TMP/429.body" 2>/dev/null)" == "TooManyRequests" ]] && echo true)"
sleep 2
check "after the window, requests go through again" "$([[ "$(edge -o /dev/null -w '%{http_code}' "$EDGE/api/health")" == "200" ]] && echo true)"

# ---------------------------------------------------------------------------------------------------------------------

echo
if [[ $FAILURES -eq 0 ]]; then
    printf '\033[32mAll edge checks passed.\033[0m\n'
else
    printf '\033[31m%d check(s) failed.\033[0m\n' "$FAILURES"
fi
exit $((FAILURES > 0))
