# Ticketing Platform

Plataforma de venda de ingressos para eventos, no estilo do Ticketmaster: busca de eventos, visualização de detalhes e reserva e compra de ingressos. O foco é aguentar o pico da abertura de vendas: muita leitura ao mesmo tempo e muita disputa pelos mesmos assentos.

## Stack

- .NET 10 (ASP.NET Core)
- PostgreSQL com Entity 
- Framework Core
- Redis
- Stripe
- OpenTelemetry + Grafana
- xUnit com Testcontainers
- RabbitMQ
- nginx (borda local) e Terraform (Cloudflare)

## Arquitetura

```mermaid
%%{init: {"flowchart": {"curve": "linear"}}}%%
flowchart LR
    Obs["OTel Collector<br/>Grafana (LGTM)"]
    Client["Client"]
    CDN["CDN<br/>static assets<br/>seat layouts"]
    LB["Load balancer<br/>reverse proxy<br/>rate limiting by IP"]
    Queue["Virtual waiting queue (in the API)<br/>max N active buyers"]
    App["API .NET<br/>N instances<br/><br/>auth and rate limiting<br/>events and search<br/>bookings"]
    DB[("PostgreSQL primary<br/>source of truth")]
    Lock[("Redis<br/>ticket lock<br/>waiting queue")]
    Cache[("Redis<br/>event cache")]
    MQ{{"RabbitMQ"}}
    Stripe["Stripe"]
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
    App -->|"publish"| MQ
    MQ -->|"seat-changes"| SSE
    MQ -->|"hold-expiry"| Workers
    LB -->|"stream"| SSE
    Obs ~~~ CDN
    Obs -.-|"OTLP"| App
```

As decisões por trás desse desenho e o papel de cada componente estão em [`Docs/arquitetura.md`](Docs/arquitetura.md).

## Como rodar

Pré-requisitos: .NET 10 SDK e Docker.

```bash
cp appsettings.json.template appsettings.json   # config local, já aponta para o Docker Compose
docker compose up -d                            # PostgreSQL, Redis, RabbitMQ e Grafana (LGTM)
dotnet tool restore                             # dotnet-ef
dotnet ef database update                       # aplica as migrations
dotnet watch -- run                             # API + Swagger em http://localhost:5158/swagger
```

Pronto: a API sobe com o Swagger aberto, e o Grafana fica em http://localhost:3001. A UI do RabbitMQ fica em http://localhost:15672 (`ticketing` / `ticketing`); a API só usa o RabbitMQ com a flag `Features:RabbitMq` ligada.

Para testar o pagamento, troque as chaves `Stripe:*` do `appsettings.json` pelas chaves de teste da sua conta e encaminhe os webhooks com o Stripe CLI (ele imprime o `whsec_` para o `Stripe:WebhookSecret`):

```bash
stripe listen --events payment_intent.succeeded,payment_intent.payment_failed,payment_intent.canceled \
  --forward-to localhost:5158/api/payments/stripe/webhook
```

### Borda local (CDN e load balancer)

Um nginx na frente de 3 réplicas da API, no papel do CDN (TLS, cache e rate limit por IP) e do load balancer:

```bash
docker compose --profile edge up -d --build   # depois do `dotnet ef database update`
infra/local/smoke-test.sh                     # TLS, balanceamento, cache, SSE, failover, escala e rate limit
```

A API pela borda fica em https://localhost:8443 (certificado autoassinado). O Terraform do Cloudflare fica em `infra/terraform/edge` e é validado sem conta com `infra/terraform/edge/check.sh`. Detalhes em [`Docs/borda.md`](Docs/borda.md).

## Funcionalidades

### Prontas

- **Auth:** cadastro de users com roles (admin, organizer, customer), login por cookie com sessões no PostgreSQL (dá para revogar) e autorização por role.
- **Locais:** CRUD de venues com setores e assentos. O organizer só altera os locais que criou.
- **Eventos:** CRUD com status `draft | published | cancelled` e listagem pública paginada, com filtro por cidade, categoria e data.
- **Ingressos:** geração em lotes por setor, resumo de disponibilidade e mapa de assentos. Só o lote mais barato com ingressos livres fica à venda.
- **Reservas:** reserva de assento marcado ou de pista por quantidade, com hold de 10 minutos e update condicional (`SKIP LOCKED`), então dois users nunca levam o mesmo ingresso. Cancelamento e "minhas compras".
- **Ticket lock no Redis:** quem perde a disputa por um assento recebe `409` antes de chegar ao PostgreSQL. Se o Redis cair, o banco continua decidindo.
- **Pagamento com Stripe:** checkout com PaymentIntent (cartão e Pix), webhook assinado que confirma a booking, recusa, cancelamento e estorno do pagamento que chega atrasado.
- **Cache de eventos no Redis:** detalhes e listagem pública, ligado pela flag `Features:Cache`.
- **Rate limit por user** na reserva e na entrada da fila, contado no Redis.
- **Virtual waiting queue:** no máximo N compradores reservam ao mesmo tempo, para proteger as conexões do PostgreSQL. Enquanto há vaga, a pessoa é admitida na hora. Com a fila cheia, ela recebe a posição e é admitida quando alguém termina a compra, desiste ou deixa o passe vencer. A admissão roda num script Lua no Redis, ligada pela flag `Features:WaitingQueue` (ver [`Docs/fila-virtual.md`](Docs/fila-virtual.md)).
- **Assentos em tempo real:** quem está com o mapa aberto vê os assentos sendo pegos e soltos por SSE. Entre instâncias, a mudança passa por uma exchange *fanout* do RabbitMQ (uma fila por instância), ligada pela flag `Features:RabbitMq`; sem ela, vai em memória (ver [`Docs/assentos-em-tempo-real.md`](Docs/assentos-em-tempo-real.md)).
- **Expiração do hold pelo RabbitMQ:** a reserva agenda uma mensagem numa fila com TTL. Quando o hold vence, a mensagem cai na *dead-letter exchange*, e um consumer, numa fila compartilhada pelas instâncias, expira a booking e avisa por SSE que os assentos voltaram. Também vem com a flag `Features:RabbitMq`; sem ela, a booking expira quando alguém a lê (ver [`Docs/expiracao-do-hold.md`](Docs/expiracao-do-hold.md)).
- **Row-level security** no PostgreSQL: cada user só vê as próprias bookings e pagamentos.
- **Observabilidade:** traces, métricas e logs com OpenTelemetry, no Grafana (Tempo, Loki e Prometheus).
- **Infra de borda:** CDN e load balancer simulados por um nginx na frente de N réplicas da API (TLS, cache das leituras públicas com o TTL que a API define, rate limit por IP e `least_conn` por causa do SSE), com smoke test. O IaC do Cloudflare (plano free) fica em Terraform, validado com `terraform test` (ver [`Docs/borda.md`](Docs/borda.md)).
- **CI:** build, `dotnet format` e testes no GitHub Actions, e o mesmo no hook de pre-commit. O Terraform da borda passa por `fmt`, `validate` e `test` num job próprio.

### Próximas

- Teste de carga com k6, com os números registrados aqui.
- Deploy de demo no Heroku (ver [`Docs/deploy.md`](Docs/deploy.md)).