#!/usr/bin/env bash
# Data of the load test, created through the edge (https://localhost:8443) and psql, and written to
# infra/load/.data/seed.json for the k6 scripts (run.sh passes it to them in SEED_JSON):
#
#   - an organizer (promoted through psql, like the smoke test);
#   - a catalog of published events (CATALOG_EVENTS, default 200) over 10 cities and 5 categories, for the reads;
#   - the "rush" event: one seated section of RUSH_ROWS x 50 seats (default 10 x 50 = 500), for the opening of sales;
#   - the "buyers" event: one general admission section with BUYERS_TICKETS tickets (default 50,000), for the buyers;
#   - CUSTOMERS customers (default 1,000), inserted with psql using the password hash of one registered through the
#     API (registering 1,000 users would cost 1,000 BCrypt hashes before the test even starts).
#
# Every run creates new data (a new stamp), so a run never sees the seats sold by the one before. Needs curl and jq.

set -euo pipefail

EDGE="${EDGE_URL:-https://localhost:8443}"
CATALOG_EVENTS="${CATALOG_EVENTS:-200}"
RUSH_ROWS="${RUSH_ROWS:-10}"
BUYERS_TICKETS="${BUYERS_TICKETS:-50000}"
CUSTOMERS="${CUSTOMERS:-1000}"
PG_CONTAINER="ticketing-postgres"

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
OUT="$ROOT/.data/seed.json"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
mkdir -p "$ROOT/.data"

edge() { curl -sk --fail-with-body --max-time 60 "$@"; }
post() { edge -b "$TMP/organizer.jar" -H 'Content-Type: application/json' -d "$2" "$EDGE$1"; }
psql_value() { docker exec -i "$PG_CONTAINER" psql -v ON_ERROR_STOP=1 -U ticketing -d ticketing_platform -tAq "$@"; }

stamp="$(date +%s)"
password="s3nha-forte-load"
cities=("São Paulo" "Rio de Janeiro" "Belo Horizonte" "Curitiba" "Porto Alegre" "Recife" "Salvador" "Fortaleza" "Brasília" "Manaus")
categories=(show theater sports festival comedy)

echo "seed $stamp: organizer"
organizer="load.organizer.$stamp@example.com"
edge -o /dev/null -H 'Content-Type: application/json' \
    -d "{\"name\":\"Load Organizer\",\"email\":\"$organizer\",\"password\":\"$password\"}" "$EDGE/api/auth/register"
psql_value -c "INSERT INTO user_roles (user_id, role_id) SELECT id, 2 FROM users WHERE email = '$organizer' ON CONFLICT DO NOTHING"
edge -o /dev/null -c "$TMP/organizer.jar" -H 'Content-Type: application/json' \
    -d "{\"email\":\"$organizer\",\"password\":\"$password\"}" "$EDGE/api/auth/login"

starts="$(date -u -d '+60 days' +%Y-%m-%dT20:00:00Z)"
ends="$(date -u -d '+60 days' +%Y-%m-%dT23:00:00Z)"

# A published event with a batch of tickets for every section of the venue. Prints the event id.
publish_event() { # name, category, venue id, sections json (for the tickets request)
    local id
    id="$(post /api/events "{\"name\":\"$1\",\"description\":\"Load test.\",\"category\":\"$2\",\"venueId\":\"$3\",\"startsAt\":\"$starts\",\"endsAt\":\"$ends\"}" | jq -r .id)"
    post "/api/events/$id/tickets" "{\"sections\":$4}" >/dev/null
    edge -o /dev/null -b "$TMP/organizer.jar" -X POST "$EDGE/api/events/$id/publish"
    echo "$id"
}

echo "seed $stamp: catalog of $CATALOG_EVENTS events in ${#cities[@]} cities"
venue_ids=() venue_sections=()
for i in "${!cities[@]}"; do
    venue="$(post /api/venues "{\"name\":\"Load Hall $i $stamp\",\"address\":\"Rua da Carga, $i\",\"city\":\"${cities[$i]}\",\"state\":\"BR\",\"country\":\"BR\",
        \"sections\":[{\"name\":\"Pista\",\"type\":\"general_admission\",\"capacity\":1000}]}")"
    venue_ids+=("$(jq -r .id <<<"$venue")")
    venue_sections+=("$(jq -r '.sections[0].id' <<<"$venue")")
done
catalog=()
for i in $(seq 0 $((CATALOG_EVENTS - 1))); do
    v=$((i % ${#cities[@]}))
    catalog+=("$(publish_event "Load Show $i $stamp" "${categories[$((i % ${#categories[@]}))]}" "${venue_ids[$v]}" \
        "[{\"sectionId\":\"${venue_sections[$v]}\",\"price\":100.0,\"quantity\":100}]")")
done

echo "seed $stamp: rush event ($RUSH_ROWS x 50 seats)"
rows="$(for r in $(seq 1 "$RUSH_ROWS"); do printf '{"label":"R%02d","seatCount":50}\n' "$r"; done | jq -s -c .)"
rush_venue="$(post /api/venues "{\"name\":\"Load Arena $stamp\",\"address\":\"Rua da Carga, 100\",\"city\":\"São Paulo\",\"state\":\"SP\",\"country\":\"BR\",
    \"sections\":[{\"name\":\"Cadeiras\",\"type\":\"seated\",\"rows\":$rows}]}")"
rush_section="$(jq -r '.sections[0].id' <<<"$rush_venue")"
rush_event="$(publish_event "Load Rush $stamp" show "$(jq -r .id <<<"$rush_venue")" "[{\"sectionId\":\"$rush_section\",\"price\":100.0}]")"

echo "seed $stamp: buyers event ($BUYERS_TICKETS general admission tickets)"
buyers_venue="$(post /api/venues "{\"name\":\"Load Stadium $stamp\",\"address\":\"Rua da Carga, 200\",\"city\":\"São Paulo\",\"state\":\"SP\",\"country\":\"BR\",
    \"sections\":[{\"name\":\"Pista\",\"type\":\"general_admission\",\"capacity\":$BUYERS_TICKETS}]}")"
buyers_section="$(jq -r '.sections[0].id' <<<"$buyers_venue")"
buyers_event="$(publish_event "Load Buyers $stamp" festival "$(jq -r .id <<<"$buyers_venue")" \
    "[{\"sectionId\":\"$buyers_section\",\"price\":100.0,\"quantity\":$BUYERS_TICKETS}]")"

echo "seed $stamp: $CUSTOMERS customers"
template="load.customer.0.$stamp@example.com"
edge -o /dev/null -H 'Content-Type: application/json' \
    -d "{\"name\":\"Load Customer\",\"email\":\"$template\",\"password\":\"$password\"}" "$EDGE/api/auth/register"
psql_value <<SQL
WITH template AS (SELECT id, password_hash FROM users WHERE email = '$template'),
new_users AS (
    INSERT INTO users (id, name, email, password_hash, created_at, updated_at, is_deleted)
    SELECT gen_random_uuid(), 'Load Customer', 'load.customer.' || n || '.$stamp@example.com', t.password_hash, now(), now(), false
    FROM template t, generate_series(1, $((CUSTOMERS - 1))) n
    RETURNING id)
INSERT INTO user_roles (user_id, role_id)
SELECT u.id, r.role_id FROM new_users u, user_roles r WHERE r.user_id = (SELECT id FROM template);
SQL

jq -n --arg stamp "$stamp" --arg password "$password" --argjson customers "$CUSTOMERS" \
    --arg rushEvent "$rush_event" --arg rushSection "$rush_section" \
    --arg buyersEvent "$buyers_event" --arg buyersSection "$buyers_section" \
    --argjson catalog "$(printf '%s\n' "${catalog[@]}" | jq -R . | jq -s -c .)" \
    --argjson cities "$(printf '%s\n' "${cities[@]}" | jq -R . | jq -s -c .)" \
    --argjson categories "$(printf '%s\n' "${categories[@]}" | jq -R . | jq -s -c .)" \
    '{stamp: $stamp, password: $password, customerCount: $customers,
      catalog: {events: $catalog, cities: $cities, categories: $categories},
      rush: {eventId: $rushEvent, sectionId: $rushSection},
      buyers: {eventId: $buyersEvent, sectionId: $buyersSection}}' >"$OUT"
echo "seed $stamp: written to $OUT"
