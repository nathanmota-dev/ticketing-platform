# Ticketing Platform

Plataforma de venda de ingressos para eventos, no estilo do Ticketmaster: busca de eventos, visualização de detalhes e reserva e compra de ingressos. O foco é aguentar o pico da abertura de vendas: muita leitura ao mesmo tempo e muita disputa pelos mesmos assentos.

## Stack

- .NET 10 (ASP.NET Core)
- PostgreSQL com Entity 
- Framework Core
- Redis
- Stripe
- Cloudflare R2 (uploads, API do S3)
- OpenTelemetry + Grafana
- xUnit com Testcontainers
- RabbitMQ
- nginx (borda local) e Terraform (Cloudflare)
- k6 (teste de carga)

## Arquitetura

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

### Teste de carga

Com a borda local no ar, o k6 roda num container e mede a leitura, a abertura de vendas e os compradores ao mesmo tempo (~12 min):

```bash
infra/load/run.sh                # ou só alguns cenários: infra/load/run.sh reads rush buyers
```

Os números estão em [Resultados do teste de carga](#resultados-do-teste-de-carga).

## Funcionalidades

### Prontas

- **Auth:** cadastro de users com roles (admin, organizer, customer), login por cookie com sessões no PostgreSQL (dá para revogar) e autorização por role.
- **Locais:** CRUD de venues com setores e assentos. O organizer só altera os locais que criou.
- **Eventos:** CRUD com status `draft | published | cancelled` e listagem pública paginada, com filtro por cidade, categoria e data.
- **Ingressos:** geração em lotes por setor, resumo de disponibilidade e mapa de assentos. Só o lote mais barato com ingressos livres fica à venda.
- **Reservas:** reserva de assento marcado ou de pista por quantidade, com hold de 10 minutos e update condicional (`SKIP LOCKED`), então dois users nunca levam o mesmo ingresso. Cancelamento e "minhas compras".
- **Ticket lock no Redis:** quem perde a disputa por um assento recebe `409` antes de chegar ao PostgreSQL. Se o Redis cair, o banco continua decidindo.
- **Pagamento com Stripe:** checkout com PaymentIntent (cartão e Pix), webhook assinado que confirma a booking, recusa, cancelamento e estorno do pagamento que chega atrasado.
- **Upload de imagens (flyer do evento):** a API entrega uma URL pré-assinada, e o client manda a imagem direto para o Cloudflare R2, sem passar pela API. O evento guarda só a key e devolve uma URL pública que não expira, então ela cabe no cache e no CDN. Só imagem (JPEG, PNG ou WebP, até 10 MB). O módulo é global: um recurso novo injeta `IFileAttacher` e `IFileUrls` sem mudar nada no upload. Sem a seção `Storage`, só o upload responde `503` (ver [`Docs/uploads.md`](Docs/uploads.md)).
- **Cache de eventos no Redis:** detalhes e listagem pública, ligado pela flag `Features:Cache`.
- **Rate limit por user** na reserva e na entrada da fila, contado no Redis.
- **Virtual waiting queue:** no máximo N compradores reservam ao mesmo tempo, para proteger as conexões do PostgreSQL. Enquanto há vaga, a pessoa é admitida na hora. Com a fila cheia, ela recebe a posição e é admitida quando alguém termina a compra, desiste ou deixa o passe vencer. A admissão roda num script Lua no Redis, ligada pela flag `Features:WaitingQueue` (ver [`Docs/fila-virtual.md`](Docs/fila-virtual.md)).
- **Assentos em tempo real:** quem está com o mapa aberto vê os assentos sendo pegos e soltos por SSE. Entre instâncias, a mudança passa por uma exchange *fanout* do RabbitMQ (uma fila por instância), ligada pela flag `Features:RabbitMq`; sem ela, vai em memória (ver [`Docs/assentos-em-tempo-real.md`](Docs/assentos-em-tempo-real.md)).
- **Expiração do hold pelo RabbitMQ:** a reserva agenda uma mensagem numa fila com TTL. Quando o hold vence, a mensagem cai na *dead-letter exchange*, e um consumer, numa fila compartilhada pelas instâncias, expira a booking e avisa por SSE que os assentos voltaram. Também vem com a flag `Features:RabbitMq`; sem ela, a booking expira quando alguém a lê (ver [`Docs/expiracao-do-hold.md`](Docs/expiracao-do-hold.md)).
- **Row-level security** no PostgreSQL: cada user só vê as próprias bookings e pagamentos.
- **Observabilidade:** traces, métricas e logs com OpenTelemetry, no Grafana (Tempo, Loki e Prometheus).
- **Infra de borda:** CDN e load balancer simulados por um nginx na frente de N réplicas da API (TLS, cache das leituras públicas com o TTL que a API define, rate limit por IP e `least_conn` por causa do SSE), com smoke test. O IaC do Cloudflare (plano free) fica em Terraform, validado com `terraform test` (ver [`Docs/borda.md`](Docs/borda.md)).
- **Teste de carga com k6:** leitura com e sem cache, abertura de vendas e compradores ao mesmo tempo, pela borda local (ver [`Docs/teste-de-carga.md`](Docs/teste-de-carga.md)).
- **CI:** build, `dotnet format` e testes no GitHub Actions, e o mesmo no hook de pre-commit. O Terraform da borda passa por `fmt`, `validate` e `test` num job próprio. Na `main`, com tudo verde, o CI aplica as migrations e faz o deploy no Heroku (ver [`Docs/deploy.md`](Docs/deploy.md#deploy-automático)).

## Resultados do teste de carga

Medido com k6 na borda local: nginx na frente de 3 réplicas da API, com PostgreSQL, Redis e RabbitMQ, tudo numa máquina só (Ryzen 5 7500F, Docker Desktop com 12 vCPUs e 7,4 GiB, dividindo a CPU com o próprio k6). Valem as proporções entre as configurações, e não o número exato. O método e a CPU de cada container estão em [`Docs/teste-de-carga.md`](Docs/teste-de-carga.md).

**Leitura** (200 usuários anônimos sem pausa, listagem e página do evento, 60 s):

| Configuração | Req/s | p95 (página do evento / listagem) | Falhas |
|---|---:|---|---:|
| Com o cache da borda (CDN) | **40.630** | 12,5 / 12,6 ms | 0% |
| Sem a borda, com o cache no Redis | 4.658 | 139 / 161 ms | 0% |
| Sem cache (PostgreSQL) | 693 | 544 / 959 ms | 0% |

**Abertura de vendas** (1.000 usuários logados atrás de 500 assentos, 2 por pessoa, no mesmo instante):

| Medida | Valor |
|---|---|
| Evento esgotado | 500 assentos em 250 bookings, 9,6 s entre a primeira e a última reserva |
| Assentos vendidos duas vezes | **0** (conferido no PostgreSQL) |
| Erros | 0 (e 3.827 respostas `409` de quem perdeu a disputa) |
| Reserva: mediana / p95 | 403 ms / 2,2 s |
| Mapa de assentos: mediana / p95 | 1,5 s / 2,8 s. É o gargalo, e não tem cache, de propósito |

**Compradores ao mesmo tempo** (reserva, leitura e cancelamento em loop, sem pausa, 30 s por nível):

| Compradores | Compras/s | Reserva: p95 | Falhas |
|---:|---:|---:|---:|
| 25 | 124 | 178 ms | 0% |
| 50 | **158** | 281 ms | 0% |
| 100 | 154 | 527 ms | 0% |
| 200 | 139 | 816 ms | 0% |
| 400 | 108 | 1.544 ms | 0% |

O que os números mostram:

- **O CDN é o que segura o pico de leitura:** 59 vezes a vazão sem cache, com a API parada. O cache no Redis tira o PostgreSQL do caminho, e aí o limite passa a ser a CPU da API.
- **A corrida pelos assentos não vendeu nada duas vezes.** O gargalo dela é o mapa de assentos, e não o banco.
- **O PostgreSQL chega ao teto com uns 50 compradores sem pausa** (~158 compras/s). Acima disso, a latência sobe, mas ninguém recebe erro. O `MaxActiveBuyers` padrão da fila virtual (100) conta pessoas de verdade, que levam segundos entre um clique e outro, então fica seguro.
- **O teste achou dois bugs, já corrigidos:**
  - O pool de conexões das 3 réplicas (3 × 100) estourava o `max_connections` do PostgreSQL (100) e gerava `500` sob carga. Agora o pool é configurável (`Database:MaxPoolSize`), com 30 por réplica na borda local.
  - Um timeout do Redis virava `500` no cache de eventos e no ticket lock, em vez de cair no banco.
