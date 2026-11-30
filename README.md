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

## Stack inicial

- .NET 10 (ASP.NET Core)
- PostgreSQL
- Entity Framework Core
- Redis
- RabbitMQ

A arquitetura vai crescer aos poucos à medida que o projeto evolui.
