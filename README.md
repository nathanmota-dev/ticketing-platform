# Ticketing Platform

Backend API for an event ticketing app in the style of Ticketmaster: search events, view their details, and reserve and buy tickets. It is built for the peak when sales open: many people reading at once and competing for the same seats. The web interface lives in [ticketing-platform-ui](https://github.com/nathanmota-dev/ticketing-platform-ui).

## What it does

- **Authentication**: users with roles (`admin`, `organizer`, `customer`), cookie login with revocable sessions in PostgreSQL, and role-based authorization.
- **Venues**: manage venues with sections and seats. Organizers can only change the venues they created.
- **Events**: manage events with a `draft | published | cancelled` status, and a public paginated list filtered by city, category, and date.
- **Tickets**: generate tickets in batches per section, with an availability summary and a seat map. Only the lowest batch with free tickets is on sale.
- **Bookings**: reserve numbered seats, or general admission by quantity, with a 10-minute hold. Conditional updates (`SKIP LOCKED`) ensure two users never get the same ticket. Users can cancel and list their own purchases.
- **Ticket lock**: whoever loses the race for a seat gets a `409` from Redis before reaching PostgreSQL. If Redis is down, the database still decides.
- **Payments**: Stripe checkout with PaymentIntents (card and Pix) and a signed webhook that confirms the booking. Covers declined payments, cancellations, and refunds for payments that arrive too late.
- **Event flyer uploads**: clients send images (JPEG, PNG, or WebP, up to 10 MB) straight to Cloudflare R2 through a presigned URL, and events return a permanent public URL that can be cached. Without the `Storage` section, only uploads respond `503`. See [`Docs/uploads.md`](Docs/uploads.md).
- **Event cache**: event details and the public list cached in Redis, behind the `Features:Cache` flag.
- **Rate limiting**: limits per user on reserving and on joining the queue, counted in Redis.
- **Virtual waiting queue**: at most N buyers reserve at the same time, which protects the PostgreSQL connections. Everyone else gets a position and is admitted when a buyer finishes, gives up, or lets their pass expire. Admission runs in a Lua script in Redis, behind the `Features:WaitingQueue` flag. See [`Docs/fila-virtual.md`](Docs/fila-virtual.md).
- **Real-time seats**: anyone with the seat map open sees seats being taken and released over Server-Sent Events (SSE). Changes reach every instance through a RabbitMQ fanout exchange with the `Features:RabbitMq` flag on, and stay in memory with it off. See [`Docs/assentos-em-tempo-real.md`](Docs/assentos-em-tempo-real.md).
- **Hold expiry**: with `Features:RabbitMq` on, a message with a TTL goes through a dead-letter exchange to a consumer that expires the booking and announces the freed seats. With it off, a booking expires when someone reads it. See [`Docs/expiracao-do-hold.md`](Docs/expiracao-do-hold.md).
- **Row-level security**: PostgreSQL only shows customers their own bookings and payments. See [`Docs/rate-limit-e-rls.md`](Docs/rate-limit-e-rls.md).
- **Observability**: traces, metrics, and logs with OpenTelemetry, viewed in Grafana (Tempo, Loki, and Prometheus). See [`Docs/observabilidade.md`](Docs/observabilidade.md).

## Tech stack

- **Framework**: .NET 10 (ASP.NET Core) with Swagger
- **Database**: PostgreSQL with Entity Framework Core
- **Cache, locks & queue**: Redis
- **Messaging**: RabbitMQ
- **Real-time**: Server-Sent Events (SSE)
- **Payments**: Stripe (card and Pix)
- **Storage**: Cloudflare R2 (S3 API)
- **Observability**: OpenTelemetry and Grafana
- **Testing**: xUnit, Moq, Testcontainers, and k6 (load testing)
- **Infrastructure**: Docker Compose, nginx (local edge), Terraform (Cloudflare), GitHub Actions, and Heroku
- **Frontend**: [Angular web interface](https://github.com/nathanmota-dev/ticketing-platform-ui)

## Installation

Prerequisites: **.NET 10 SDK** and **Docker**.

1. Clone the repository and create the local configuration, which already points to the Docker Compose services:

   ```bash
   git clone https://github.com/nathanmota-dev/ticketing-platform.git
   cd ticketing-platform
   cp appsettings.json.template appsettings.json
   ```

2. Start PostgreSQL, Redis, RabbitMQ, and Grafana, then apply the migrations:

   ```bash
   docker compose up -d
   dotnet tool restore
   dotnet ef database update
   ```

3. Start the API:

   ```bash
   dotnet watch -- run
   ```

   Open `http://localhost:5158/swagger` in your browser.

Grafana runs at `http://localhost:3001` and the RabbitMQ UI at `http://localhost:15672` (`ticketing` / `ticketing`). The API only uses RabbitMQ with the `Features:RabbitMq` flag on.

To test payments, set the `Stripe:*` keys in `appsettings.json` to your account's test keys and forward the webhooks with the Stripe CLI. It prints the `whsec_` value for `Stripe:WebhookSecret`:

```bash
stripe listen --events payment_intent.succeeded,payment_intent.payment_failed,payment_intent.canceled \
  --forward-to localhost:5158/api/payments/stripe/webhook
```

Other useful commands:

```bash
dotnet test                              # run the tests (those using Testcontainers need Docker)
dotnet format                            # fix formatting
git config core.hooksPath .github/hooks  # enable the pre-commit hook (once per clone)
```

## Architecture

```mermaid
%%{init: {"flowchart": {"curve": "linear"}}}%%
flowchart LR
    Obs["OTel Collector<br/>Grafana (LGTM)"]
    Client["Client"]
    CDN["CDN<br/>static assets<br/>seat layouts"]
    LB["Load balancer<br/>reverse proxy<br/>rate limiting by IP"]
    Queue["Virtual waiting queue (in the API)<br/>max N active buyers"]
    App["API .NET<br/>N instances<br/><br/>auth and rate limiting<br/>events and search<br/>bookings<br/>uploads"]
    DB[("PostgreSQL primary<br/>source of truth")]
    Lock[("Redis<br/>ticket lock<br/>waiting queue")]
    Cache[("Redis<br/>event cache")]
    MQ{{"RabbitMQ"}}
    Stripe["Stripe"]
    R2[("Cloudflare R2<br/>event flyers")]
    SSE["SSE (in the API)<br/>seat changes"]
    Workers["Consumers (in the API)<br/>hold expiry"]

    Client --> CDN
    CDN --> LB
    LB --> Queue
    Queue --> App
    App -->|"writes"| DB
    App --> Lock
    App -->|"read cache"| Cache
    App <-->|"PaymentIntent<br/>webhook"| Stripe
    App -->|"presigned URL<br/>check, delete"| R2
    Client -->|"PUT flyer<br/>GET public URL"| R2
    App -->|"publish"| MQ
    MQ -->|"seat-changes"| SSE
    MQ -->|"hold-expiry"| Workers
    LB -->|"stream"| SSE
    Obs ~~~ CDN
    Obs -.-|"OTLP"| App
```

The decisions behind this design and the role of each component are in [`Docs/arquitetura.md`](Docs/arquitetura.md). The design notes in `Docs/` are written in Portuguese.

## Local edge (CDN and load balancer)

An nginx in front of 3 API replicas plays the role of the CDN (TLS, caching of public reads with the TTL set by the API, and rate limiting by IP) and of the load balancer (`least_conn`, because of SSE):

```bash
docker compose --profile edge up -d --build   # after `dotnet ef database update`
infra/local/smoke-test.sh                     # TLS, balancing, cache, SSE, failover, scaling, and rate limit
```

The API is served through the edge at `https://localhost:8443` (self-signed certificate). The Terraform for Cloudflare's free plan is in `infra/terraform/edge`, and `infra/terraform/edge/check.sh` validates it without an account. See [`Docs/borda.md`](Docs/borda.md).

## CI and deployment

GitHub Actions checks formatting, builds, and runs the tests, and the pre-commit hook does the same locally. A separate job runs `fmt`, `validate`, and `test` on the edge Terraform. On `main`, once everything passes, the workflow applies the migrations and deploys to Heroku. See [`Docs/deploy.md`](Docs/deploy.md#deploy-automático).

## Load testing

With the local edge running, k6 runs in a container and measures reads, the opening of sales, and concurrent buyers (~12 min):

```bash
infra/load/run.sh                # or pick scenarios: infra/load/run.sh reads rush buyers
```

### Results

Measured with k6 on the local edge: nginx in front of 3 API replicas, with PostgreSQL, Redis, and RabbitMQ, all on one machine (Ryzen 5 7500F, Docker Desktop with 12 vCPUs and 7.4 GiB, sharing the CPU with k6 itself). The ratios between configurations matter more than the exact numbers. The method and the CPU usage of each container are in [`Docs/teste-de-carga.md`](Docs/teste-de-carga.md).

**Reads** (200 anonymous users with no pause, event list and event page, 60 s):

| Configuration | Req/s | p95 (event page / list) | Failures |
|---|---:|---|---:|
| With the edge cache (CDN) | **40,630** | 12.5 / 12.6 ms | 0% |
| Without the edge, with the Redis cache | 4,658 | 139 / 161 ms | 0% |
| Without cache (PostgreSQL) | 693 | 544 / 959 ms | 0% |

**Opening of sales** (1,000 logged-in users after 500 seats, 2 per person, at the same instant):

| Measure | Value |
|---|---|
| Event sold out | 500 seats in 250 bookings, 9.6 s between the first and the last reservation |
| Seats sold twice | **0** (checked in PostgreSQL) |
| Errors | 0 (plus 3,827 `409` responses to users who lost the race) |
| Reservation: median / p95 | 403 ms / 2.2 s |
| Seat map: median / p95 | 1.5 s / 2.8 s. This is the bottleneck, and it is deliberately not cached |

**Concurrent buyers** (reserve, read, and cancel in a loop, with no pause, 30 s per level):

| Buyers | Purchases/s | Reservation: p95 | Failures |
|---:|---:|---:|---:|
| 25 | 124 | 178 ms | 0% |
| 50 | **158** | 281 ms | 0% |
| 100 | 154 | 527 ms | 0% |
| 200 | 139 | 816 ms | 0% |
| 400 | 108 | 1,544 ms | 0% |

What the numbers show:

- **The CDN absorbs the read peak**: 59 times the throughput without cache, with the API idle. The Redis cache takes PostgreSQL out of the path, and the limit becomes the API's CPU.
- **The race for seats sold nothing twice**: its bottleneck is the seat map, not the database.
- **PostgreSQL peaks at about 50 buyers with no pause** (~158 purchases/s): above that, latency rises but nobody gets an error. The waiting queue's default `MaxActiveBuyers` (100) counts real people, who take seconds between clicks, so it is safe.
- **The test found two bugs, both fixed**:
  - The connection pools of the 3 replicas (3 × 100) exceeded PostgreSQL's `max_connections` (100) and caused `500` responses under load. The pool size is now configurable (`Database:MaxPoolSize`), with 30 per replica on the local edge.
  - A Redis timeout became a `500` in the event cache and the ticket lock instead of falling back to the database.

## License

[MIT](LICENSE)
