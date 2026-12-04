# Assentos em tempo real

Quem está com o mapa de assentos aberto vê os assentos sendo pegos e soltos na hora, sem recarregar a página. Na abertura de vendas isso evita que o user escolha um assento que já foi pego e receba `409`.

## Resumo

- Depois do **commit** de uma reserva ou de um release (cancel ou expiração), a API publica a mudança de assento.
- Com a flag **`Features:RabbitMq`** ligada, a mudança vai para a exchange *fanout* **`seat-changes`** do RabbitMQ. **Cada instância da API tem a própria fila**, ligada a essa exchange, e repassa a mudança aos clients dela por **SSE**.
- Com a flag desligada (o deploy `demo`, sem RabbitMQ), a mudança vai direto aos clients SSE da mesma instância, em memória. Com uma instância só, dá no mesmo.
- O client abre o stream, carrega o mapa quando recebe `ready` e aplica as mudanças por cima. Quando recebe `resync` ou reconecta, carrega o mapa de novo.
- É **best effort**: o RabbitMQ fora do ar nunca falha a reserva. A mudança perdida é corrigida pelo `resync`, e o PostgreSQL continua decidindo quem leva o assento.

```mermaid
flowchart LR
    R["POST /api/bookings<br/>(instância A)"] -->|"após o commit"| P["ISeatChangePublisher"]
    P -->|"buffer em memória"| F["SeatChangeForwarder<br/>(worker)"]
    F -->|"publish"| X{{"exchange fanout<br/>seat-changes"}}
    X --> QA["fila da instância A"]
    X --> QB["fila da instância B"]
    QA --> CA["SeatChangeConsumer A"] --> HA["SeatChangeHub A"] --> SA["clients SSE de A"]
    QB --> CB["SeatChangeConsumer B"] --> HB["SeatChangeHub B"] --> SB["clients SSE de B"]
```

## O stream

`GET /api/events/{eventId}/tickets/stream`, público como o mapa de assentos, `Content-Type: text/event-stream`.

- `404 EventNotFound`: o evento não existe ou é um draft que o caller não vê.
- `409 InvalidEventStatus`: o evento não está `published` (nada muda num draft nem num evento cancelado).

Eventos do stream:

| `event:` | `data:` | O que o client faz |
|---|---|---|
| `ready` | `{ "eventId": "..." }` | Carrega o mapa de cada setor (`GET .../tickets/sections/{sectionId}`). Chega logo depois da inscrição, então nada que for commitado depois do carregamento se perde. |
| `seats` | a mudança (abaixo) | Aplica sobre o mapa. |
| `resync` | `{ "reason": "slow_client" \| "broker_reconnected" }` | Carrega o mapa de novo: mudanças podem ter se perdido. |
| `heartbeat` | `{}` | Nada. Mantém a conexão viva (o router do Heroku fecha conexões sem bytes por 55 s). Sai depois de 15 s sem outro evento. |

Exemplo de `seats`:

```
event: seats
data: {"eventId":"...","occurredAt":"2026-12-03T20:31:33.15Z","seats":[{"sectionId":"...","seatId":"...","ticketId":"...","status":"taken"}]}
```

- **`status`** é o estado do **ticket**: `taken` (reservado ou vendido) ou `available` (livre de novo). Não é o `status` do mapa, que também tem `not_on_sale`.
- **O client recalcula o lote à venda.** No mapa, `available` e `not_on_sale` com `ticketId` são tickets livres; `taken`, presos. O lote à venda de um setor é o de menor `batchNumber` com algum ticket livre. Soltar um ticket de um lote anterior reabre esse lote, e os assentos do lote seguinte voltam a `not_on_sale`; o client vê isso recalculando, sem evento extra.
- Uma reserva com assentos de vários setores vem num evento só.
- **A pista não entra.** Ela não é listada ticket a ticket no mapa; a disponibilidade por setor (`GET .../tickets`) continua sendo a fonte.

Teste rápido: o request 87 da pasta 8 do Postman (ou `curl -N http://localhost:5158/api/events/{eventId}/tickets/stream`), e reserve ou cancele um assento desse evento (subpasta 8B).

## Quando a API publica

| Mudança | Onde | `status` |
|---|---|---|
| Reserva de assento | `BookingService.ReserveAsync`, depois do `CommitAsync` | `taken` |
| Cancel | `BookingHolds.ReleaseAsync`, depois do commit | `available` |
| Expiração lazy (leitura, checkout ou cancel de uma booking vencida) | `BookingHolds.ReleaseAsync` | `available` |
| Expiração pelo consumer de `hold-expiry` (o hold acabou, com `Features:RabbitMq`) | `BookingHolds.ReleaseAsync`, via `HoldExpiryHandler` | `available` |
| Venda (webhook do Stripe) | não publica | `reserved` vira `sold`, e no mapa os dois são `taken` |

- **Só depois do commit**, para ninguém ver um assento pego por uma reserva que voltou atrás.
- O release usa `UPDATE ... RETURNING` (`IBookingRepository.ReleaseTicketsAsync`) e anuncia **só os tickets que ele soltou**. Um ticket que outra booking já tinha pego depois do hold vencido não é anunciado como livre.
- A reserva reaproveita os tickets que ela já leu para validar o lote (`ReserveCandidate`), sem query extra.

## RabbitMQ

- **Exchange `seat-changes`**, `fanout`, durável. Toda fila ligada a ela recebe uma cópia de cada mensagem.
- **Uma fila por instância**, `seat-changes.{máquina}.{id}` (o nome legível ajuda a achar na UI de management):
  - `exclusive` e `auto-delete`: some junto com a instância. Uma instância que cai não deixa fila acumulando mensagens.
  - `x-message-ttl` de 30 s (`RabbitMq:SeatChangeTtl`): uma mudança mais velha que isso não serve mais.
  - `x-max-length` de 10.000 (`RabbitMq:SeatChangeQueueLimit`) com `x-overflow: drop-head`: se a fila encher, as mais antigas saem primeiro.
- **Mensagens** em JSON (`content_type: application/json`, `type: seat-change`), **não persistentes**: perder uma mudança custa um `resync`, e gravar em disco custaria latência em toda reserva.
- **Consumer** com ack manual e `prefetch` 100. Mensagem ilegível é descartada com ack (falharia igual em toda reentrega) e conta em `ticketing.seat_changes.dropped{reason=invalid_message}`.
- **Duas conexões por instância**, uma para publicar e outra para consumir, como o RabbitMQ recomenda (o controle de fluxo do broker freia quem publica sem travar quem consome).
- **A própria instância não entrega na hora**: a mudança que ela publica volta pela fila dela, como em todas as outras. Assim não há entrega dupla.
- **Ordem:** as mudanças de uma mesma instância chegam na ordem. Entre instâncias, não há garantia; duas mudanças do mesmo assento em instâncias diferentes, com milissegundos de diferença, podem chegar invertidas. O próximo `resync` ou recarregamento corrige.

### Fail-open

- O `Publish` não espera a rede: só escreve num buffer em memória de 1.024 mudanças, e o `SeatChangeForwarder` (um `BackgroundService`) publica. Com o RabbitMQ fora do ar, a mudança é descartada e contada (`buffer_full` ou `broker_unavailable`), e a reserva segue normal. Medido localmente com o RabbitMQ parado: a reserva levou ~30 ms.
- A API **sobe sem RabbitMQ**: os workers tentam conectar em segundo plano, com espera crescente (de 1 s até 30 s).
- Depois de conectado, o client (`RabbitMQ.Client` 7) **se recupera sozinho** e declara de novo a exchange, a fila exclusiva (que o broker apaga quando a conexão cai), o binding e o consumer.
- Quando a conexão volta, o consumer manda **`resync`** a todos os clients da instância, porque o que foi publicado no meio não chegou.

### Clients lentos

Cada client SSE tem um buffer de 256 eventos. Um client que não lê (rede ruim, aba congelada) não atrasa os outros: quando o buffer dele enche, ele é esvaziado e recebe um `resync`.

## Sem RabbitMQ (`Features:RabbitMq` desligada)

O `InMemorySeatChangePublisher` entrega a mudança direto ao `SeatChangeHub` da instância. É o que roda no deploy `demo` (1 dyno). Com duas instâncias e a flag desligada, os clients de uma não veem as mudanças feitas na outra.

## Configuração

```json
"RabbitMq": {
  "Host": "localhost",
  "Port": 5672,
  "Username": "ticketing",
  "Password": "change-me",
  "VirtualHost": "/",
  "UseTls": false,
  "SeatChangeTtl": "00:00:30",
  "SeatChangeQueueLimit": 10000
},
"Features": { "RabbitMq": true }
```

- A seção só é lida com a flag ligada. Sem ela, vale o RabbitMQ do docker-compose (`localhost`, user `ticketing`), na porta padrão do protocolo (5672, ou 5671 com `UseTls`).
- `UseTls` é para um broker hospedado (CloudAMQP, no perfil `scale`).
- A API não sobe com host vazio, porta inválida ou TTL e limite não positivos.

## Ver funcionando

1. `docker compose up -d` (sobe o RabbitMQ junto) e ligue `Features:RabbitMq` com a senha `ticketing` no `appsettings.json`.
2. Suba duas instâncias: `dotnet run --launch-profile http` e `dotnet run --launch-profile http --urls http://localhost:5159`.
3. No Postman, pasta `8. Assentos em tempo real (RabbitMQ + SSE)` da collection (`Docs/postman/`): abra os streams 87 (5158) e 88 (5159) em abas próprias. Sem o Postman, `curl -N http://localhost:5158/api/events/{id}/tickets/stream` e o mesmo na 5159.
4. Rode a subpasta 8B: ela loga, reserva um assento na 5158 e cancela na 5159. Os dois streams recebem os dois `seats` (`taken` e depois `available`).
5. UI de management em http://localhost:15672 (`ticketing` / `ticketing`): em *Exchanges*, a `seat-changes` com as duas filas ligadas; em *Queues*, as filas `seat-changes.*`, com os argumentos e a taxa de mensagens; em *Connections*, as conexões `ticketing-api publisher` e `ticketing-api consumer`.
6. `docker stop ticketing-rabbitmq`: a reserva continua funcionando. `docker start ticketing-rabbitmq`: os streams recebem `resync`.
7. No Grafana (Tempo), o trace do `POST /api/bookings` continua no publish e no recebimento de cada instância.

## Testes

| Teste | O que cobre |
|---|---|
| `SeatChangeHubTests` | Entrega só aos clients do evento, ordem, heartbeat, client lento recebe `resync`, `ResyncAll`, publisher em memória. |
| `SeatChangesServiceCollectionExtensionsTests` | A flag escolhe o publisher em memória (sem workers) ou o do RabbitMQ (com os 2 workers); validação das settings. |
| `RabbitMqSeatChangePublisherTests` | Buffer cheio descarta e conta; os workers sobem e param sem broker. |
| `BookingServiceTests` (seção *Seat changes*) | Reserva publica `taken` depois do commit, só os assentos; falha não publica; cancel e expiração publicam `available` com o que o release devolveu. |
| `SeatStreamControllerTests` | `404`/`409`, e o corpo do SSE com `ready` e `seats`. |
| `BookingConcurrencyTests.ReserveAndCancel_AnnounceOnlyTheSeat_TakenThenAvailable` | O `UPDATE ... RETURNING` no PostgreSQL de verdade. |
| `RabbitMqSeatChangesTests` (Testcontainers, `rabbitmq:4-management`) | Fanout entre duas instâncias, ordem, fila por instância com os argumentos e o binding (pela API de management) e sumindo com a instância, conexão derrubada pelo broker voltando com `resync`, mensagem ilegível descartada, trace da requisição chegando ao publish e ao recebimento. |

Sem Docker, os testes de integração são pulados.

## Limites aceitos

- **Sem RabbitMQ, o hold vencido não é anunciado na hora.** O mapa já mostra como livre um ticket com `reserved_until` no passado, mas quem estava com o stream aberto só vê o assento livre quando alguém expira a booking (leitura, checkout, cancel) ou recarrega o mapa. Com `Features:RabbitMq` ligada, o consumer de `hold-expiry` expira a booking logo depois do hold e publica `available` (ver [`expiracao-do-hold.md`](expiracao-do-hold.md)).
- **A expiração em lote do `GET /api/bookings/me`** não publica. Com o consumer, ela só pega uma booking nos poucos segundos entre o fim do hold e a chegada da mensagem.
- **Lote novo durante a venda** (`POST .../tickets`) não é anunciado: os assentos novos aparecem quando o client recarrega o mapa.
- **Conexões SSE contam para o limite da instância.** Cada client segura uma conexão aberta. Não há limite por IP na API; ele fica no load balancer, como o rate limit por IP.
