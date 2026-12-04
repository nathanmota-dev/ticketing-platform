# Observabilidade: OpenTelemetry, Collector e Grafana

## Resumo

- A API usa o **OpenTelemetry SDK** para gerar os três sinais: **traces**, **métricas** e **logs**.
- Os três vão por **OTLP** (OpenTelemetry Protocol) para um único endereço: o **OTel Collector**.
- O Collector repassa cada sinal para um banco próprio: **Tempo** (traces), **Loki** (logs) e **Prometheus** (métricas).
- O **Grafana não guarda nada**. Ele só consulta esses três bancos e mostra os dados.
- Em desenvolvimento, tudo isso (Collector, Tempo, Loki, Prometheus e Grafana) roda num container só, o `grafana/otel-lgtm`, no `docker-compose.yml`.

## Arquitetura

```mermaid
flowchart LR
    API["API .NET<br/>(dotnet run)<br/>OpenTelemetry SDK"]

    subgraph LGTM["container otel-lgtm (docker compose)"]
        direction LR
        Collector["OTel Collector<br/>receiver OTLP → batch → exporters"]
        Tempo[("Tempo<br/>traces")]
        Loki[("Loki<br/>logs")]
        Prometheus[("Prometheus<br/>métricas")]
        Grafana["Grafana<br/>visualização"]

        Collector -->|traces| Tempo
        Collector -->|logs| Loki
        Collector -->|métricas| Prometheus
        Grafana -.->|consulta| Tempo
        Grafana -.->|consulta| Loki
        Grafana -.->|consulta| Prometheus
    end

    API -->|"OTLP gRPC<br/>localhost:4317"| Collector
    Dev(["Você no navegador"]) -->|"localhost:3001"| Grafana
```

Setas cheias são **push**: a API envia para o Collector, e o Collector envia para os bancos. Setas tracejadas são **pull**: o Grafana só consulta os bancos quando você abre um painel.

### O papel de cada peça

| Peça | O que faz |
|---|---|
| **SDK** (na API) | Gera os dados e envia por OTLP para um endereço só, o do Collector. A API não sabe que Tempo, Loki ou Grafana existem. |
| **Collector** | Roteador. Recebe tudo, agrupa em lotes (`batch`) e manda cada sinal para o seu banco. Para trocar um banco (por exemplo, o Tempo pelo Jaeger), muda só a config do Collector; a API fica igual. |
| **Tempo** | Guarda os traces: cada requisição, com o span do ASP.NET Core e um span por query no Postgres. |
| **Loki** | Guarda os logs do `ILogger`. Cada log leva o `trace_id` da requisição. |
| **Prometheus** | Guarda as métricas como séries temporais: latência por rota, requisições, GC e as métricas de negócio. |
| **Grafana** | Já vem com os três bancos configurados como *data sources*. Liga um sinal ao outro: do trace para os logs dele, e do log para o trace. |

## Uma requisição de ponta a ponta

```mermaid
sequenceDiagram
    participant C as Client
    participant A as API (SDK)
    participant DB as Postgres
    participant OC as OTel Collector
    participant T as Tempo
    participant L as Loki
    participant P as Prometheus

    C->>A: POST /api/bookings
    Note over A: span "POST api/bookings" (trace_id = abc)
    A->>DB: SELECT evento, INSERT booking, UPDATE tickets...
    Note over A: um span filho "postgresql" por query
    A->>A: logger "Booking {BookingId} reserved..." (trace_id = abc)
    A->>A: TicketingMetrics: reserved +1, tickets_reserved +N
    A-->>C: 201 Created

    A--)OC: OTLP: spans e logs (em lote, em segundo plano)
    A--)OC: OTLP: métricas (a cada 60 s)
    OC--)T: traces
    OC--)L: logs
    OC--)P: métricas
```

O envio é em segundo plano e não atrasa a resposta. Se o Collector estiver fora do ar, a API funciona igual: o exporter descarta os dados.

## Como usar

```bash
docker compose up -d                 # sobe o postgres e o otel-lgtm
dotnet run --launch-profile http     # a API já envia para localhost:4317
```

Abra **http://localhost:3001**. O login é anônimo, com papel de admin (só local: a porta escuta em `127.0.0.1`). O "Sign in" no canto da tela não é necessário.

Para ver os dados:

1. Menu **Explore**.
2. No seletor de data source, no topo, troque `-- Grafana --` por **Prometheus**, **Loki** ou **Tempo**. O `-- Grafana --` é um data source de teste que só gera dados aleatórios ("Random Walk").
3. Mude o editor para o modo de texto: em Prometheus e Loki, troque **Builder** por **Code**; no Tempo, abra a aba **TraceQL**. Uma consulta colada no modo Builder não roda.
4. Confira o intervalo de tempo (por exemplo, "Last 1 hour") e clique em **Run query**.

Consultas de exemplo:

```promql
# Prometheus: requisições por rota na última hora
sum by (http_route) (increase(http_server_request_duration_seconds_count{job="ticketing-api"}[1h]))

# Prometheus: latência p95 por rota
histogram_quantile(0.95, sum by (le, http_route) (rate(http_server_request_duration_seconds_bucket{job="ticketing-api"}[5m])))

# Prometheus: total de reservas e de conflitos
ticketing_bookings_reserved_total
ticketing_bookings_reserve_conflicts_total
```

```logql
# Loki: logs da API com "reserved"
{service_name="ticketing-api"} |= "reserved"

# Loki: todos os logs de uma requisição
{service_name="ticketing-api"} | trace_id="<id do trace>"
```

```traceql
# Tempo: traces do reserve
{resource.service.name="ticketing-api" && span.http.route="api/bookings"}
```

Em `rate()` e `increase()`, use uma janela de **pelo menos 2 minutos**, como `[5m]`. As métricas chegam a cada 60 s, e uma janela de `[1m]` costuma ter só um ponto, então volta vazia.

As métricas saem da API a cada **60 segundos**, o intervalo padrão do SDK. Então um contador pode levar até um minuto para mudar no Grafana. Traces e logs chegam em poucos segundos.

## Portas

No compose, cada porta é `HOST:CONTAINER`. O lado esquerdo é o que você usa na máquina e pode ser qualquer porta livre. O lado direito é onde o serviço escuta dentro da imagem e fica como está.

| Serviço | Host | Container | Para quê |
|---|---|---|---|
| Grafana | `127.0.0.1:3001` | `3000` | Interface web. Fica na 3001 porque a 3000 costuma ser usada por servidores de front-end. |
| OTLP gRPC | `127.0.0.1:4317` | `4317` | Para onde a API envia. |
| OTLP HTTP | `127.0.0.1:4318` | `4318` | Alternativa via HTTP (um front-end no navegador, por exemplo). |

Para trocar a porta do OTLP, mude o lado esquerdo no `docker-compose.yml` e a variável `OTEL_EXPORTER_OTLP_ENDPOINT` em `Properties/launchSettings.json` (as duas precisam combinar). O nome do serviço vem de `OTEL_SERVICE_NAME` (padrão `ticketing-api`).

Os dados ficam no volume `otel-lgtm-data` e sobrevivem a um `docker compose down`. Para apagar tudo: `docker compose down -v` (isso apaga o banco Postgres também).

## O que a API envia

Configuração em `Common/Telemetry/TelemetryExtensions.cs`, chamada no `Program.cs` com `builder.AddTelemetry()`.

### Traces

- **ASP.NET Core:** um span por requisição, com rota, método e status. O `/api/health` fica de fora, para não encher o Tempo com o healthcheck.
- **Npgsql:** um span por query, com o texto do SQL.
- **Redis (StackExchange.Redis):** um span por comando, como os scripts do lock de ticket (`EVALSHA`) no `POST /api/bookings` e os `GET`/`SET` do cache de eventos.
- **HttpClient:** chamadas HTTP de saída (hoje nenhuma; servirá para o Stripe e outros serviços).
- **RabbitMQ (`RabbitMQ.Client`):** um span no publish da mudança de assento e um no recebimento em cada instância (só com `Features:RabbitMq` ligada). O contexto do trace vai nos headers da mensagem, então o trace do `POST /api/bookings` chega ao consumer de todas as instâncias.

### Métricas

- **ASP.NET Core:** `http_server_request_duration_seconds` (latência e contagem por rota, método e status). O `/api/health` aparece aqui, já que o filtro vale só para traces.
- **Runtime .NET:** GC, heap, threads e thread pool.
- **Npgsql:** conexões do pool e duração dos comandos.
- **Negócio** (`Common/Telemetry/TicketingMetrics.cs`, meter `TicketingPlatform`):

| Métrica (nome no Prometheus) | Quando sobe |
|---|---|
| `ticketing_bookings_reserved_total` | Uma reserva segurou os ingressos. |
| `ticketing_bookings_tickets_reserved_total` | Soma os ingressos dessas reservas. |
| `ticketing_bookings_reserve_conflicts_total` | Reserva recusada com `TicketsUnavailable`, porque outro usuário pegou os ingressos antes. É o termômetro da disputa por ingressos. |
| `ticketing_bookings_confirmed_total` | Reserva paga e confirmada. |
| `ticketing_payments_created_total` | Pagamentos criados no Stripe pelo checkout. |
| `ticketing_payments_succeeded_total` | Pagamentos confirmados pelo webhook. |
| `ticketing_payments_failed_total` | Tentativas recusadas (ou Pix vencido); o pagamento continua pendente e pode ser pago de novo. |
| `ticketing_payments_cancelled_total` | Pagamentos cancelados antes de serem pagos (booking cancelada ou expirada). |
| `ticketing_payments_refunded_late_total` | Pagamentos que chegaram depois de a booking perder os tickets, e foram estornados. |
| `ticketing_bookings_cancelled_total` | Reserva cancelada pelo usuário. |
| `ticketing_bookings_expired_total` | Reserva cujo prazo (`Bookings:HoldMinutes`, padrão 10 min) acabou. Sem RabbitMQ, a expiração é preguiçosa (acontece quando alguém lê a reserva), então o contador sobe nessa hora. Com `Features:RabbitMq`, o consumer de `hold-expiry` a expira poucos segundos depois do prazo. |
| `ticketing_ticket_lock_conflicts_total` | Reserva barrada pelo lock no Redis, antes do banco. Também conta em `reserve_conflicts`; a razão entre os dois mostra quanto da disputa o Redis segura. |
| `ticketing_ticket_lock_unavailable_total` | Chamada ao lock que não alcançou o Redis. A reserva seguiu só com o banco (fail-open). Acima de zero, o Redis está fora do ar. |
| `ticketing_event_cache_hits_total` | Leitura pública de evento respondida pelo cache no Redis (só com `Features:Cache` ligada). A tag `kind` é `details` ou `list`. |
| `ticketing_event_cache_misses_total` | Leitura que não estava no cache e foi ao banco. `hits / (hits + misses)` é a taxa de acerto, por `kind`. |
| `ticketing_event_cache_unavailable_total` | Chamada ao cache que não alcançou o Redis (`kind`: `details`, `list` ou `invalidate`). A leitura foi ao banco (fail-open). |
| `ticketing_seat_changes_published_total` | Mudança de assento publicada depois de um reserve ou de um release (cancel ou expiração). |
| `ticketing_seat_changes_dropped_total` | Mudança perdida no caminho, por `reason`: `buffer_full` (o buffer do publisher encheu), `broker_unavailable` (o RabbitMQ estava fora do ar) ou `invalid_message` (mensagem ilegível na fila). Acima de zero, os clients recebem `resync` quando a conexão volta. |
| `ticketing_seat_changes_delivered_total` | Mudança entregue a um client SSE desta instância (uma por client). |
| `ticketing_seat_stream_resyncs_total` | Client SSE mandado recarregar o mapa, por `reason`: `slow_client` ou `broker_reconnected`. |
| `ticketing_seat_stream_clients` | Clients SSE conectados agora nesta instância (sobe e desce). |
| `ticketing_hold_expiry_scheduled_total` | Expiração de hold agendada no RabbitMQ depois de um reserve (só com `Features:RabbitMq`). |
| `ticketing_hold_expiry_dropped_total` | Agendamento perdido, por `reason`: `buffer_full`, `broker_unavailable`, `invalid_message` ou `failed` (o consumer falhou duas vezes). Essas reservas expiram pela via preguiçosa. |
| `ticketing_hold_expiry_processed_total` | Mensagem processada pelo consumer de `hold-expiry`, por `outcome`: `expired`, `settled`, `payment_in_progress`, `not_due` ou `not_found` (ver [`expiracao-do-hold.md`](expiracao-do-hold.md#o-consumer)). |
| `ticketing_hold_expiry_lag_seconds` | Histograma do atraso entre o fim do hold e a expiração pelo consumer. Perto da margem (`RabbitMq:HoldExpiryGrace`, 5 s) é o normal; acima disso, o consumer está atrasado. |

As métricas **não levam ids** (de usuário, reserva ou evento) como tag. Cada valor diferente vira uma série nova no Prometheus, e isso explode o armazenamento. Para investigar uma reserva específica, use os logs e os traces.

### Logs

Todo `ILogger` da API vai para o Loki, além do console. Cada log leva `trace_id` e `span_id` quando nasce dentro de uma requisição, e o template fica como atributo (`{BookingId}`, `{UserId}`).

## Dados sensíveis

- Os spans do ASP.NET Core **não gravam headers nem body**. O cookie `ticketing.session` e as senhas ficam de fora.
- O SQL dos spans do Npgsql vai com os parâmetros como placeholders (`@p0`, `$1`), **nunca com os valores**. O mesmo vale para os logs do EF Core (`Parameters=[@p0='?']`).
- Os logs da API levam só ids. A regra continua a da skill `api-patterns`: nunca logar senhas, hashes, cookies ou emails de login com falha.

## Próximos passos

- **Um container por peça** (Collector, Tempo, Loki, Prometheus e Grafana separados), quando for preciso mexer na config do Collector: amostragem de traces, filtros e remoção de atributos. A API não muda, só o compose.
- **Dashboards e alertas** no Grafana: taxa de conflitos de reserva e p95 do `POST /api/bookings` sob carga.
