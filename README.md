# ticketing-platform

Plataforma de venda de ingressos para eventos, no estilo do Ticketmaster: busca de eventos, visualização de detalhes e reserva e compra de ingressos.

## Arquitetura

```mermaid
flowchart LR
    Client["Client"] <--> CDN(("CDN"))
    CDN <--> Gateway["API Gateway<br/>- authentication<br/>- rate limiting<br/>- routing"]

    Gateway <-->|"search(term, location, type, date)"| Search["Search Service"]
    Gateway <-->|"view(eventId)"| Event["Event Service"]
    Gateway <-->|"reserve(ticketId, userId)<br/>confirm(ticketId, userId, paymentDetails)"| Booking["Booking Service"]
    Gateway --> Queue["Virtual Waiting Queue"]
    Queue --> Booking

    Search <--> Elastic(("Elasticsearch"))
    Search <--> DB[("Database<br/>(PostgreSQL)")]

    Event <-->|"Event cache"| EventCache(("Redis"))
    Event <--> DB

    Booking --> DB
    Booking <-->|"#123;ticketId: userId#125; TTL 10 min"| TicketLock(("Ticket Lock<br/>(Redis)"))
    Booking <--> Stripe["Stripe"]

    DB -->|"CDC"| Elastic
```

Na reserva, o **Ticket Lock no Redis** barra a disputa pelo mesmo assento antes do banco: quem perde recebe `409` sem tocar no PostgreSQL. O **PostgreSQL continua a fonte da verdade** da reserva (update condicional com `SKIP LOCKED`), então o Redis fora do ar não vende ingresso duas vezes. A pista (por quantidade) não usa o lock. Detalhes em [`Docs/eventos-e-reservas.md`](Docs/eventos-e-reservas.md).

## Stack inicial

- .NET 10 (ASP.NET Core)
- PostgreSQL
- Entity Framework Core
- OpenTelemetry + Grafana (traces, métricas e logs)
- Redis
- RabbitMQ

A arquitetura vai crescer aos poucos à medida que o projeto evolui.

## Observabilidade

A API envia traces, métricas e logs com o **OpenTelemetry SDK**, por OTLP, para um **OTel Collector**. O Collector repassa tudo para Tempo, Loki e Prometheus, e o **Grafana** (http://localhost:3001) consulta os três. Em desenvolvimento, tudo roda no container `otel-lgtm` do `docker-compose.yml`. Arquitetura, portas e consultas de exemplo em [`Docs/observabilidade.md`](Docs/observabilidade.md).
