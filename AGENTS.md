# AGENTS.md

## Project

Ticketing platform for events, in the style of Ticketmaster: search events, view their details, and reserve and buy tickets. The target architecture (API gateway, search, event and booking services, virtual waiting queue) is in `README.md` and grows step by step. Today the API has users with roles, cookie-based login with sessions stored in the database (so they can be revoked), role-based authorization (every route needs login by default and `/api/users` is admin only), venues with sections and seats (public reads; admins and organizers write, and an organizer only changes the venues they created), and events with a `draft | published | cancelled` status (public paginated list of published events filtered by city, category and date range; organizers manage their own events and see their drafts in `/api/events/mine`; publishing needs tickets), and tickets generated in batches ("lotes") per section by the event's organizer, with a public availability summary and seat map (only the lowest batch with free tickets is on sale), and bookings: a logged-in user reserves seats by ticket id and general admission by quantity (held 10 minutes by default, `Bookings:HoldMinutes`, by a conditional update, so two users never get the same ticket), pays through Stripe or cancels, and lists their own purchases in `/api/bookings/me`. Payments: `POST /api/bookings/{id}/checkout` creates a PaymentIntent (card and Pix, BRL) and returns its client secret; Stripe's signed webhook (`POST /api/payments/stripe/webhook`, anonymous) sells the tickets and confirms the booking, idempotent by status; a declined attempt records its error, and a payment that arrives after the booking lost its tickets is refunded. Cancelling or expiring a booking cancels its pending PaymentIntent first (`409 PaymentInProgress` when it was already paid). Stripe sits behind `IPaymentProvider` (`StripePaymentProvider`), and `PaymentService` only sees the interface. In front of the database, a ticket lock in Redis (`{ticketId: userId:bookingId}`, TTL 10 min) refuses users who lose the race for a seat before they reach PostgreSQL; PostgreSQL stays the source of truth and the lock fails open when Redis is down. Reserving is rate limited per user (`[UserRateLimit]`, fixed window counted in Redis with `INCR`, no Lua; `429 TooManyRequests` with `Retry-After`, fails open; the limit per IP is the load balancer's). `bookings`, `booking_items` and `payments` have PostgreSQL row-level security: every connection switches to the role `ticketing_app` and sets the caller (`RowLevelSecurityInterceptor`), so a user only sees their own rows, admins see all, and the Stripe webhook acts as system only after its signature is checked. See `Docs/rate-limit-e-rls.md`. Behind the `Features:Cache` flag (off when missing; `Features:*` flags are read once at startup to choose the DI registrations, see `Docs/deploy.md`), `CachedEventService` decorates `IEventService` and caches the public event details (published or cancelled only) and list pages in Redis with plain GET/SET/DEL/INCR (no scripts): changes delete `event:{id}` and bump `events:list:version`, TTLs come from `EventCache:*`, and it fails open to the database. Real-time seats: after the commit of a reserve or a release (cancel, lazy expiry), `ISeatChangePublisher` publishes the seat change, and `GET /api/events/{eventId}/tickets/stream` (public, SSE) streams it to the clients of that event through `SeatChangeHub`. Behind the `Features:RabbitMq` flag (off when missing), it goes through RabbitMQ: a fanout exchange `seat-changes`, one exclusive auto-delete queue per instance, `SeatChangeForwarder` and `SeatChangeConsumer` as hosted services; off, `InMemorySeatChangePublisher` hands it to the same instance. Best effort and fail-open: publishing never blocks or fails the request, and clients get `resync` when changes may have been lost. See `Docs/assentos-em-tempo-real.md`. Edge (CDN + load balancer): `infra/terraform/edge` is the Cloudflare free plan in Terraform (proxied DNS, TLS, cache rules with `respect_origin`, one rate limit rule by IP), checked with `terraform test` and a mocked provider, never applied; the load balancer in production is Heroku's router. Locally, the compose profile `edge` runs N API replicas (`Dockerfile`, `Production`, config from env vars) behind nginx (`infra/local/nginx`, TLS on 8443, `proxy_cache`, `limit_req`, `least_conn` with `resolve`), and `infra/local/smoke-test.sh` checks it. The CDN TTL comes from the API: `[EdgeCache(seconds)]` sets `Cache-Control: public, max-age=0, s-maxage=N` on a 200 to an anonymous caller (`private, no-store` when logged in, `no-store` otherwise), on the public event and venue reads, never on the seat map; no flag, harmless without a CDN. See `Docs/borda.md`. Hold expiry: behind the same `Features:RabbitMq` flag, the reserve schedules (`IHoldExpiryScheduler`, after the commit) a persistent, confirmed message in a durable waiting queue `hold-expiry.wait.<N>s` with no consumer, whose `x-message-ttl` is the hold plus `RabbitMq:HoldExpiryGrace`; it dead-letters into the fanout exchange and shared durable queue `hold-expiry` (competing consumers: each message handled once), where `HoldExpiryConsumer` opens a scope per message and `HoldExpiryHandler` acts as system and expires the booking with `BookingHolds.ExpireIfDueAsync` (only a pending, due booking; idempotent), which announces the freed seats. Fails open: a lost message leaves the booking to the lazy expiration; off, `NoOpHoldExpiryScheduler`. See `Docs/expiracao-do-hold.md`. The plan for events, tickets and bookings is in `Docs/eventos-e-reservas.md`, and for payments in `Docs/pagamentos.md`.

## Stack

- .NET 10 (ASP.NET Core, controllers) with Swagger
- PostgreSQL via Entity Framework Core (Npgsql, snake_case naming)
- Cookie authentication with sessions in PostgreSQL; BCrypt for passwords
- xUnit + Moq for tests; Testcontainers (PostgreSQL) for the concurrency tests, skipped without Docker
- Docker Compose for local PostgreSQL and observability
- OpenTelemetry SDK (traces, metrics, logs) sending OTLP to the `grafana/otel-lgtm` container (Collector + Tempo + Loki + Prometheus + Grafana); see `Docs/observabilidade.md`
- Redis (StackExchange.Redis) for the ticket lock; Testcontainers (Redis) for its tests
- RabbitMQ (RabbitMQ.Client 7) for the real-time seat changes, behind `Features:RabbitMq`; Testcontainers (RabbitMQ) for its tests
- Stripe (Stripe.net) for payments, behind `IPaymentProvider`; the Stripe CLI forwards webhooks in development
- Edge: nginx locally (compose profile `edge`) and Terraform for Cloudflare (`infra/terraform/edge`, run through Docker by `check.sh`)
- k6 for the load test (`infra/load`, compose profile `load`, run through Docker by `run.sh`); see `Docs/teste-de-carga.md`. The local edge sizes the Npgsql pool per replica (`Database:MaxPoolSize`, 30) so the replicas fit in PostgreSQL's `max_connections`

## Commands

```bash
docker compose up -d                 # PostgreSQL + Redis + RabbitMQ (UI at http://localhost:15672) + otel-lgtm (Grafana at http://localhost:3001, OTLP at localhost:4317)
dotnet tool restore                  # dotnet-ef
dotnet ef database update            # apply migrations
dotnet run --launch-profile http     # API + Swagger at http://localhost:5158/swagger
stripe listen --events payment_intent.succeeded,payment_intent.payment_failed,payment_intent.canceled \
  --forward-to localhost:5158/api/payments/stripe/webhook   # Stripe webhooks in dev (prints the whsec_)
dotnet test                          # tests
docker compose --profile edge up -d --build  # edge: nginx at https://localhost:8443 in front of 3 API replicas
infra/local/smoke-test.sh            # edge smoke test (TLS, balancing, cache, SSE, failover, scale, rate limit)
infra/terraform/edge/check.sh        # Terraform fmt/validate/test in Docker (no Cloudflare account)
infra/load/run.sh                    # k6 load test through the edge (reads, rush, buyers; ~12 min), numbers in README
git config core.hooksPath .github/hooks  # enable pre-commit hook (once per clone)
```

The `.github/hooks/pre-commit` hook runs `dotnet format --verify-no-changes`, `dotnet build` and `dotnet test` when staged changes touch C# or project files. Fix formatting with `dotnet format`; skip the hook only in an emergency with `git commit --no-verify`.

`appsettings.json` is not committed; copy `appsettings.json.template`. Agents can't read `appsettings*.json`: `.claude/settings.json` denies it and the PreToolUse hook `.claude/hooks/block-appsettings.cs` (a .NET 10 file-based app, run with `dotnet run --file`) blocks Read/Grep/Glob/Bash calls that name it. Use the template to see the config shape.

## Skills

Read the matching skill before starting the task:

- **`.claude/skills/api-patterns/SKILL.md`**: before adding or changing an endpoint, controller, service, repository, DTO, model, error code, migration or test. It holds the project's layers, Swagger documentation rules, status codes, error format, DTO conventions and test style.
- **`.claude/skills/git-pr-conventions/SKILL.md`**: before naming a branch, writing a commit, or drafting a pull-request title or description.

Design notes and pending decisions are in `Docs/` (Portuguese).
