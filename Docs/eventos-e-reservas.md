# Eventos, ingressos e reservas (proposta)

> Fase de CRUD. **Venue** (locais, setores e assentos), **Event**, **Tickets** (lotes e disponibilidade) e **Booking** (reserve, checkout com Stripe, cancel e minhas compras) estão implementados. O pagamento (tabela **`payments`**, checkout e webhook do Stripe) está em [`pagamentos.md`](pagamentos.md). As decisões em aberto estão em **Pendências**.

## Resumo

- Um **evento** acontece em um **local** (`venue`) e pertence a um **organizer**.
- **Não há entidade de artista.** O nome do artista vai no `name` e na `description` do evento. O foco do MVP é escalar a venda (cache, CDN, fila), não cobrir todo o catálogo do Ticketmaster.
- O local é dividido em **setores**. Um setor pode ter **assentos marcados** ou ser **pista** (sem assento, só capacidade).
- Ingresso **não tem CRUD unitário**. O organizer gera os ingressos do evento **em lotes** (1º lote, 2º lote...), a partir dos setores e assentos do local, com preço por lote. Em cada setor, só o lote atual está à venda.
- A compra tem duas etapas: **reserve** (segura os ingressos por 10 min, `Bookings:HoldMinutes`) e **checkout** (cria o pagamento no Stripe). Quem fecha a compra é o **webhook** do Stripe, quando o pagamento é aprovado.
- A reserva fica no banco (fonte da verdade). Na frente dele, o **lock no Redis** do README (`{ticketId: userId}`, TTL de 10 min) barra a disputa pelo mesmo assento antes de chegar ao PostgreSQL. Ver **Lock no Redis**.

## Tabelas e relacionamentos

`users` e `roles` já existem e aparecem só para mostrar as ligações. Todas as tabelas usam snake_case e ids `uuid` (v7), como `users`.

```mermaid
erDiagram
    users ||--o{ venues : "cadastra"
    users ||--o{ events : "organiza"
    users ||--o{ bookings : "faz"

    venues ||--o{ venue_sections : "tem"
    venue_sections ||--o{ seats : "tem (se for setor com assento)"
    venues ||--o{ events : "recebe"

    events ||--o{ ticket_batches : "tem"
    venue_sections ||--o{ ticket_batches : "lote do setor"
    ticket_batches ||--o{ tickets : "gera"
    events ||--o{ tickets : "tem"
    venue_sections ||--o{ tickets : "setor do ingresso"
    seats |o--o{ tickets : "assento (null na pista)"

    bookings ||--|{ booking_items : "tem"
    tickets ||--o{ booking_items : "aparece em"
    bookings |o--o{ tickets : "segura agora"
    bookings ||--o{ payments : "pagamentos (no máximo 1 ativo)"

    users {
        uuid id PK
        varchar name
        varchar email UK
    }

    venues {
        uuid id PK
        varchar name
        varchar address
        varchar city
        varchar state
        varchar country
        uuid created_by_id FK "users.id (dono)"
        timestamptz created_at
        timestamptz updated_at
        bool is_deleted
        timestamptz deleted_at
    }

    venue_sections {
        uuid id PK
        uuid venue_id FK
        varchar name "ex.: Pista, Cadeira Superior A"
        varchar type "seated | general_admission"
        int capacity "pista: vem do request; com assento: nº de assentos"
    }

    seats {
        uuid id PK
        uuid section_id FK
        varchar row_label "ex.: F"
        int row_position "ordem da fileira no setor"
        int number "1..N dentro da fileira"
    }

    events {
        uuid id PK
        uuid organizer_id FK "users.id"
        uuid venue_id FK
        varchar name
        text description
        varchar category "show | sport | theater | ..."
        timestamptz starts_at
        timestamptz ends_at "opcional"
        varchar status "draft | published | cancelled"
        timestamptz created_at
        timestamptz updated_at
        bool is_deleted
        timestamptz deleted_at
    }

    ticket_batches {
        uuid id PK
        uuid event_id FK
        uuid section_id FK
        int number "1, 2, 3... por setor do evento"
        numeric price
        int quantity
        timestamptz created_at
    }

    tickets {
        uuid id PK
        uuid event_id FK
        uuid section_id FK
        uuid seat_id FK "null na pista"
        uuid batch_id FK
        numeric price "copiado do lote"
        varchar status "available | reserved | sold"
        uuid booking_id FK "booking que segura agora, null se livre"
        timestamptz reserved_until "null se não reservado"
        xid xmin "concurrency token do Postgres"
    }

    bookings {
        uuid id PK
        uuid user_id FK
        uuid event_id FK
        varchar status "pending | confirmed | cancelled | expired"
        numeric total_amount
        timestamptz expires_at "criação + 10 min"
        timestamptz confirmed_at
        timestamptz created_at
        xid xmin "concurrency token do Postgres"
    }

    booking_items {
        uuid booking_id PK, FK
        uuid ticket_id PK, FK
        numeric price "preço no momento da reserva"
    }

    payments {
        uuid id PK "também a idempotency key no Stripe"
        uuid booking_id FK
        varchar provider_payment_id UK "pi_... do Stripe, null até o Stripe responder"
        numeric amount "total da booking no checkout"
        varchar currency "brl"
        varchar status "pending | succeeded | cancelled | refunded"
        varchar last_error "motivo da última recusa"
        timestamptz created_at
        timestamptz updated_at
        xid xmin "concurrency token do Postgres"
    }
```

## Cada tabela

### `venues`, `venue_sections` e `seats`

Isso é o "seatMap" do diagrama original, quebrado em tabelas.

- **`venues`**: o local. O endereço fica separado (`city`, `state`, `country`) para a busca filtrar por cidade. O `created_by_id` é o dono: quem cadastrou.
- **`venue_sections`**: os setores do local. O `type` diz se o setor tem assento marcado (`seated`) ou é pista (`general_admission`).
- **`seats`**: só existem em setor `seated`. Cada linha é um assento (fileira + número). O `row_position` guarda a ordem das fileiras, para "Z" vir antes de "AA".
- **`capacity`** fica gravada nos dois tipos. Na pista vem do request. No setor com assento, a API grava a contagem de assentos.

Exemplo de um estádio:

| Setor | Tipo | Assentos | Capacidade |
|---|---|---|---|
| Pista | `general_admission` | nenhum | 20.000 |
| Cadeira Inferior A | `seated` | A-1 … Z-40 | 1.040 |

Os setores e assentos são do **local**, não do evento. Eles são cadastrados uma vez e reaproveitados em todo evento ali.

**Assento é opcional, setor não.** Todo local tem pelo menos um setor, porque o ticket aponta para o setor e o preço é por setor. Um show em lugar aberto é só um local com um setor de pista:

```json
POST /api/venues
{
  "name": "Parque Ibirapuera",
  "address": "...",
  "city": "São Paulo",
  "state": "SP",
  "country": "BR",
  "sections": [
    { "name": "Pista", "type": "general_admission", "capacity": 15000 }
  ]
}
```

O setor com assento é descrito por **fileiras + quantidade**, e a API gera os assentos numerados de 1 a N em cada fileira:

```json
{
  "name": "Cadeira A",
  "type": "seated",
  "rows": [
    { "label": "A", "seatCount": 40 },
    { "label": "B", "seatCount": 42 }
  ]
}
```

Isso vira os assentos A-1 a A-40 e B-1 a B-42, e a capacidade do setor fica 82.

Validação de cada setor (erro `400 InvalidParameters`, com o campo em `errors`):

| `type` | `capacity` | `rows` |
|---|---|---|
| `general_admission` | obrigatório (1 a 1.000.000) | não pode vir |
| `seated` | não vem (é a contagem de assentos) | obrigatório: 1 a 500 fileiras, labels diferentes, 1 a 1000 assentos cada |

Outros limites:
- Um local tem de 1 a 100 setores, com nomes diferentes (sem diferenciar maiúsculas).
- Um request gera no máximo 200.000 assentos, para uma chamada só não inserir milhões de linhas.

**Quem mexe no local:**
- A leitura (`GET`) é pública.
- Admin e organizer cadastram locais. O organizer não depende do admin para isso.
- Quem cadastrou é o **dono**. O organizer só edita e apaga os locais que ele mesmo cadastrou. O admin edita todos. Os outros recebem `403 Forbidden`.
- Qualquer organizer pode **usar** qualquer local nos próprios eventos.

**Setores têm rotas próprias**, então o id do setor não muda quando o local é editado. Editar um setor recria os assentos dele.
- Apagar o único setor do local devolve `409 LastVenueSection`.
- Nome de setor repetido no mesmo local devolve `409 SectionNameInUse`.

### `events`

- **`organizer_id`**: quem criou. O organizer só edita os próprios eventos. O admin edita todos.
- **`category`**: texto livre (até 50 caracteres). O front mostra um select com as categorias comuns (show, sport, theater...), mas o cliente pode digitar outra. A API grava com `trim` e o filtro não diferencia maiúsculas, então "Show" e "show" caem juntos.
- **`starts_at`** tem que estar no futuro no POST e no PUT. O **`ends_at`** é opcional e, se vier, fica depois do `starts_at`. As datas vão com fuso (`Z` ou `-03:00`) e voltam em UTC.
- **`status`**:
  - `draft`: o organizer está montando. Não aparece na listagem pública e não vende. O `GET /api/events/{id}` de um draft dá `404` para quem não é o dono nem admin, para não mostrar que ele existe.
  - `published`: aparece e vende.
  - `cancelled`: não vende mais. É o que se faz com evento que já vendeu, em vez de apagar. Continua público no `GET /{id}`, para quem comprou ver que foi cancelado.

**O que cada status permite** (fora disso, `409 InvalidEventStatus`):

| Ação | `draft` | `published` | `cancelled` |
|---|---|---|---|
| `PUT` (inclusive trocar o local) | sim | sim | não |
| `DELETE` (soft delete) | sim | não, cancela | não |
| `publish` | sim (se ainda não começou, senão `409 EventAlreadyStarted`) | não | não |
| `cancel` | sim | sim | não |

O evento publicado sai de cena pelo `cancel`, nunca pelo `DELETE`. Assim, quando os ingressos entrarem, a regra "evento com ingresso vendido não é apagado" já vale sem checagem extra.

**Listagem pública** (`GET /api/events`): só `published`, ordenada por `starts_at`. Os filtros são `search` (nome, parcial), `city` (cidade do local, exata), `category` (exata) e o intervalo `from`/`to` em `starts_at`. Sem `from`, a lista começa em agora, então só aparecem eventos que ainda não começaram. O intervalo evita ter que decidir em que fuso um "dia" começa.

**Meus eventos** (`GET /api/events/mine`): os eventos do caller em qualquer status, com o filtro opcional `status`. É onde o organizer acha os rascunhos.

**Local apagado:** o local com evento futuro não cancelado não pode ser apagado (`409 VenueHasUpcomingEvents`). Os eventos passados de um local apagado somem junto, como os setores.

### `ticket_batches` e `tickets`

Um ticket é um ingresso à venda de um evento. Os tickets são gerados em **lotes** (`ticket_batches`), como os lotes de venda de show: o 1º lote mais barato e, quando ele acaba, o 2º lote mais caro.

```json
POST /api/events/{eventId}/tickets
{
  "sections": [
    { "sectionId": "...", "price": 200.00, "quantity": 5000 },
    { "sectionId": "...", "price": 350.00, "rows": ["A", "B"] }
  ]
}
```

Cada item do body cria **um lote novo** no setor, numerado em sequência (1, 2, 3...) dentro do setor do evento:

- Setor `general_admission`: `quantity` tickets sem `seat_id`. Sem `quantity`, pega tudo o que falta. A soma dos lotes não passa da `capacity` do setor.
- Setor `seated`: **um ticket por assento** que ainda não tem ticket no evento, com `seat_id` preenchido. O `rows` opcional limita às fileiras dadas (sem diferenciar maiúsculas). Sem `rows`, pega todas.
- O `price` é por lote, do mínimo configurável (`Tickets:MinPrice`, padrão R$ 1,00) a 1.000.000, com até 2 casas, mas fica gravado em cada ticket. Abaixo do mínimo, `400 InvalidParameters` no campo `price`.
- Pode gerar com o evento `draft` ou `published` (lote novo durante a venda), nunca `cancelled` nem depois do início.

**Só o lote atual vende.** Em cada setor, o lote à venda é o de menor número que ainda tem ticket `available`. O próximo abre quando ele esgota. Para vender fileiras com preços diferentes ao mesmo tempo, cadastre-as como setores diferentes no local. A disponibilidade já calcula o lote atual; o reserve (PR de Booking) aplica a regra.

Erros da geração:

| Caso | Erro |
|---|---|
| Setor fora do local do evento | `400 InvalidSection` |
| `quantity` em setor `seated`, `rows` em `general_admission`, ou fileira que o setor não tem | `400 InvalidTicketBatch` |
| `quantity` maior que o que falta, ou setor sem lugar sobrando | `409 SectionCapacityExceeded` |
| Evento `cancelled` / já começou | `409 InvalidEventStatus` / `409 EventAlreadyStarted` |
| Duas gerações do mesmo setor ao mesmo tempo | `409 Conflict` (índice único do número do lote) |

Os tickets são inseridos com SQL em massa (`INSERT ... SELECT` com `uuidv7()` e `generate_series`), na mesma transação do lote. Um lote de 1.000.000 de tickets de pista leva uns 12 s.

**Disponibilidade** (pública; um draft dá `404` para quem não é o dono nem admin):

- `GET /api/events/{id}/tickets`: todos os setores do local, com `ticketCount`, o `currentBatch` (`null` se esgotou ou não foi gerado) e a lista de lotes com `quantity` e `available`. A pista nunca é listada ticket a ticket.
- `GET /api/events/{id}/tickets/sections/{sectionId}`: o setor e o mapa de assentos. Cada assento vem com o ticket, o lote, o preço e o status `available` (ticket livre do lote atual), `taken` (reservado ou vendido) ou `not_on_sale` (sem ticket, ou ticket de um lote que ainda não abriu). Na pista, `seats` vem vazio.
- `GET /api/events/{id}/tickets/stream`: as mudanças do mapa em tempo real, por SSE. O client carrega o mapa e aplica as mudanças por cima (ver [`assentos-em-tempo-real.md`](assentos-em-tempo-real.md)).

**Status do ticket:**

| Status | Quando |
|---|---|
| `available` | livre para reservar |
| `reserved` | preso a uma booking `pending` até `reserved_until` |
| `sold` | booking confirmada |

**Expiração sem job.** Um ticket `reserved` com `reserved_until` no passado conta como livre: a disponibilidade e o mapa de assentos já o mostram livre, e a reserva seguinte simplesmente o pega de volta. Não precisa de job: a chave do lock no Redis expira sozinha junto com o hold. Com `Features:RabbitMq` ligada, um consumer também expira a booking logo depois do hold, para anunciar os assentos por SSE (ver [`expiracao-do-hold.md`](expiracao-do-hold.md)), mas a correção não depende dele.

**Concorrência.** Dois users reservando o mesmo ticket ao mesmo tempo não podem os dois conseguir. A reserva é um update condicional:

```sql
UPDATE tickets
SET status = 'reserved', booking_id = @bookingId, reserved_until = @expiresAt
WHERE id IN (
    SELECT id FROM tickets
    WHERE id = ANY(@ticketIds)
      AND (status = 'available' OR (status = 'reserved' AND reserved_until < now()))
    FOR UPDATE SKIP LOCKED
);
```

Se o número de linhas alteradas for menor que o número de tickets pedidos, a reserva falha inteira (`409 TicketsUnavailable`, tudo ou nada) e a transação volta. Com `SKIP LOCKED`, uma linha que outra transação está alterando conta como ocupada: o segundo request desiste na hora em vez de esperar na fila do lock da linha segurando uma conexão do pool. O custo é raro e aceitável: se a outra transação fizer rollback, quem desistiu recebeu `409` por um ticket que ficou livre e tenta de novo.

Na pista o user não escolhe ticket. A API pega N tickets livres do lote atual (o de menor número com ticket livre) com `FOR UPDATE SKIP LOCKED`, para compradores simultâneos pegarem linhas diferentes em vez de fazer fila nas mesmas. Uma reserva não atravessa lotes: se o lote atual não tem a quantidade pedida, dá `409 TicketsUnavailable`.

O `xmin` como concurrency token cobre os updates feitos pelo EF: o webhook do pagamento e um cancel da mesma booking ao mesmo tempo não ganham os dois (`409 Conflict`).

O teste de concorrência (`tests/.../Integration/BookingConcurrencyTests.cs`) roda num PostgreSQL de verdade (Testcontainers): dois users reservando o mesmo assento 20 vezes seguidas (sempre 1 ganha), 10 users disputando 5 lugares de pista (nunca vende a mais) e a reserva vencida pega pelo próximo, todos com o Redis "fora do ar" para testar o banco sozinho. Um último teste põe um Redis de verdade na frente: 20 users no mesmo assento, 1 ganha e os 19 são barrados no Redis. `RedisTicketLockServiceTests` testa os scripts Lua. Sem Docker, esses testes são pulados.

### Lock no Redis

O banco já garante que ninguém pega o mesmo ticket, mas na abertura de vendas milhares de pessoas disputam os mesmos assentos e cada perdedor custaria ao PostgreSQL uma transação, um insert de booking que volta e uma conexão do pool. O lock no Redis (`Services/Locking/`) é um **porteiro** na frente do banco:

```mermaid
sequenceDiagram
    participant A as Ana
    participant B as Bruno
    participant API as Booking Service
    participant R as Redis
    participant DB as PostgreSQL
    A->>API: reserve(A12)
    API->>R: lock A12 (NX, TTL 10 min)
    R-->>API: ok
    API->>DB: update condicional (como antes)
    DB-->>API: 1 linha
    API-->>A: 201
    B->>API: reserve(A12)
    API->>R: lock A12 (NX, TTL 10 min)
    R-->>API: já existe
    API-->>B: 409 TicketsUnavailable (sem tocar no banco)
```

- **Chave e valor:** `ticket-lock:{ticketId}` → `{userId}:{bookingId}`, com TTL igual ao hold (`Bookings:HoldMinutes`, padrão 10 min). O bookingId é gerado antes do lock e vira o id da booking.
- **Tudo ou nada:** um script Lua checa todas as chaves da reserva e só grava se nenhuma existe. O Redis executa o script inteiro sem intercalar outro comando, então dois requests nunca travam o mesmo ticket.
- **Só o dono solta:** outro script Lua apaga a chave só se o valor for o da booking. Uma booking cujo lock expirou não apaga o lock de quem pegou o ticket depois.
- **Quando solta:** quando a reserva não chega ao commit (erro de validação, conflito no banco, exceção), no cancel, na expiração detectada pela API e no webhook do pagamento aprovado (o ticket vira `sold` e o banco já o recusa). Pagamento recusado mantém o lock: a booking continua `pending`. A expiração em lote do `GET /api/bookings/me` não mexe no Redis, porque a chave expira sozinha junto com o `reserved_until`.
- **O PostgreSQL continua decidindo.** O lock só filtra. Se o Redis cair, reiniciar ou perder uma chave, o update condicional ainda impede venda duplicada.
- **Fail-open:** com o Redis fora do ar, o lock responde `Unavailable`, a reserva segue só com o banco e a API loga um warning e conta `ticketing.ticket_lock.unavailable`. A conexão usa `AbortOnConnectFail = false` (a API sobe sem Redis), `BacklogPolicy.FailFast` (desconectado, o comando falha na hora em vez de esperar na fila até o timeout) e timeouts de 500 ms para um Redis que trava. Medido localmente: com o Redis parado a reserva levou ~30 ms; sem o `FailFast`, ~0,8 s. Quando o Redis volta, a conexão se refaz sozinha.
- **Pista fica fora.** Lá o user pede uma quantidade e o banco escolhe as linhas com `SKIP LOCKED`, então não existe ticketId para travar antes do banco.
- **Pior caso do lock:** uma chave que sobra (soltar falhou) bloqueia o assento com `409` até o TTL, no máximo 10 min, mesmo que o banco o mostre livre.
- **Redis Cluster:** os scripts usam várias chaves de uma vez, o que exige um nó só (o caso do docker-compose). Num cluster, as chaves de uma reserva precisariam de um hash tag para cair no mesmo slot.
- **Stripe:** o TTL expirar não dispara nada; quem libera o ticket é o `reserved_until`. O pagamento que chegar depois dos 10 min vende se o ticket ainda estiver com a booking, senão é estornado (ver [`pagamentos.md`](pagamentos.md#pagamento-atrasado-vende-se-o-ticket-ainda-está-com-a-booking)).

### Cache de eventos

Na abertura de vendas, milhares de pessoas abrem a mesma página do evento e a mesma listagem no mesmo minuto. É o mesmo dado para todo mundo, então ele fica em cache no Redis e as leituras repetidas não chegam ao PostgreSQL, que fica livre para as reservas. O cache só existe com a flag `Features:Cache` ligada (ver [`deploy.md`](deploy.md#feature-flags)). Desligada, a API lê direto do banco, como antes.

- **Decorator no service:** `CachedEventService` (`Services/Caching/`) implementa `IEventService` e envolve o `EventService`. O controller e o `EventService` não mudam. Fica no service, e não no repository, porque o cache guarda o DTO pronto, e o `GetByIdAsync` do repository também serve às escritas.
- **Detalhes:** `event:{id}` → o `EventResponse` em JSON, com TTL de 5 min (`EventCache:DetailsTtl`). Só evento `published` ou `cancelled`, que é público. Draft nunca vai para o cache (só o dono e os admins o veem), e id inexistente também não, senão qualquer um encheria o Redis com ids aleatórios.
- **Listagem:** `events:list:v{versão}:{hash}` → a página em JSON, com TTL de 30 s (`EventCache:ListTtl`). O hash é um SHA-256 dos filtros (busca, cidade e categoria sem espaços nas pontas e em minúsculas, como o banco compara; `from`, `to`, página e tamanho). Sem `from`, a listagem começa "agora", e a página guarda o agora de quando foi lida. Por isso o TTL é curto: um evento que começou sai da lista em até 30 s.
- **Invalidação:** depois de um update, publish, cancel ou delete que deu certo (já commitado), a API apaga `event:{id}` e faz `INCR events:list:version`. As páginas da versão antiga não são lidas de novo e somem pelo TTL. Assim não é preciso procurar chaves por padrão (`SCAN`), nem script: o cache usa só GET, SET com TTL, DEL e INCR.
- **Não passam pelo cache:** `GET /api/events/mine` (privado, com drafts), a criação (evento novo é draft), os ingressos, o mapa de assentos e as reservas. Reserva e pagamento nunca leem do cache: o PostgreSQL continua a fonte da verdade.
- **Fail-open:** com o Redis fora do ar, a leitura vai ao banco e a escrita segue sem invalidar. A API loga um warning e conta `ticketing.event_cache.unavailable`. Usa a mesma conexão do ticket lock (FailFast, timeouts de 500 ms).
- **Limites aceitos:** editar um local (nome, cidade) não apaga o cache dos eventos dele, e o dado velho fica até o TTL (5 min). O mesmo vale para a corrida clássica de cache: uma leitura em miss que busca o valor antigo no banco e o grava depois do DEL de uma escrita. O TTL limita os dois casos.

### `bookings` e `booking_items`

- **`bookings`**: uma compra (ou tentativa de compra) de um user, sempre de **um evento só**.
- **`booking_items`**: quais tickets entraram na booking e por quanto. É o **histórico**: continua lá mesmo depois que a booking expira ou é cancelada.
- **`tickets.booking_id`**: é só "quem segura este ticket agora". Quando a booking expira ou é cancelada, ele volta a `null`, mas o `booking_items` guarda o que aconteceu.

**Status da booking:**

| Status | Quando |
|---|---|
| `pending` | reservada, esperando o pagamento até `expires_at` |
| `confirmed` | pagamento aprovado. Os tickets viram `sold` |
| `cancelled` | o user cancelou. Os tickets voltam a `available` |
| `expired` | passou do `expires_at` sem pagamento |

Como não há job, uma booking `pending` vencida é marcada `expired` (e os tickets que ela ainda segura voltam a `available`) quando alguém a lê, faz o checkout, cancela ou lista as próprias compras.

**Reserve** (`POST /api/bookings`):

```json
{
  "eventId": "...",
  "ticketIds": ["..."],
  "generalAdmission": [{ "sectionId": "...", "quantity": 2 }]
}
```

- `ticketIds`: assentos, com o `ticketId` do mapa de assentos. Cada um no máximo uma vez.
- `generalAdmission`: pista, por setor e quantidade (a pista não é listada ticket a ticket). Cada setor no máximo uma vez.
- No máximo **10 ingressos por booking**, somando os dois.
- O preço de cada item é copiado do ticket na hora da reserva, e o `total_amount` é a soma.

**Quem vê a booking:** só o dono e o admin. Para os outros, a booking não existe (`404 BookingNotFound`, não `403`), porque ela é privada.

**Cancel:** só de booking `pending`. Booking `confirmed` não se cancela agora (o reembolso entra depois, ver [`pagamentos.md`](pagamentos.md#pendências)).

Erros:

| Caso | Erro |
|---|---|
| Evento não existe ou é draft | `404 EventNotFound` |
| Evento não `published` / já começou | `409 InvalidEventStatus` / `409 EventAlreadyStarted` |
| Ticket que não existe, de outro evento, de pista, ou de lote que ainda não abriu; setor de `generalAdmission` que não é pista do local | `400 InvalidTickets` |
| Algum ticket já está preso, ou a pista não tem a quantidade no lote atual | `409 TicketsUnavailable` |
| Booking de outro user ou inexistente | `404 BookingNotFound` |
| Checkout/cancel depois do `expires_at` | `409 BookingExpired` |
| Checkout/cancel de booking que não está `pending` | `409 InvalidBookingStatus` |
| Checkout com o evento cancelado no meio | `409 InvalidEventStatus` |
| Checkout de booking com total abaixo de R$ 0,50 | `409 BookingBelowMinimumCharge` |
| Checkout com menos de 1 min de hold | `409 HoldTooShort` |
| Stripe fora do ar no checkout | `502 PaymentProviderUnavailable` |
| Webhook com assinatura inválida | `400 InvalidWebhookSignature` |

### `payments`

Cada tentativa de pagamento de uma booking no Stripe (um PaymentIntent). Criada pelo checkout e fechada pelo webhook (ver [`pagamentos.md`](pagamentos.md)).

- Uma booking pode ter **vários** payments ao longo do tempo (histórico), mas **no máximo um ativo** (`pending` ou `succeeded`). Quem garante é o índice único parcial `ix_payments_booking_id_active` (`booking_id WHERE status IN ('Pending', 'Succeeded')`): dois checkouts da mesma booking ao mesmo tempo não criam dois.
- **`id`**: é a idempotency key do Stripe. O payment é gravado antes de chamar o Stripe, então um retry devolve o mesmo PaymentIntent em vez de criar outro.
- **`provider_payment_id`**: o `pi_...`, único. O webhook acha o payment por ele. Fica `null` entre o insert e a resposta do Stripe.
- **`amount`**: o `total_amount` da booking no checkout. O webhook confere o valor pago contra ele.
- Payment não é apagado e não tem soft delete.

**Status do payment:**

| Status | Quando |
|---|---|
| `pending` | PaymentIntent criado, esperando o pagamento. Cartão recusado continua `pending`: o user tenta de novo com o mesmo PI |
| `succeeded` | pago, e os tickets da booking viraram `sold` |
| `cancelled` | cancelado antes de pagar (a booking foi cancelada ou expirou) |
| `refunded` | pago, mas os tickets já não estavam com a booking, então o valor voltou |

## Fluxo de compra

O fluxo completo, com o diagrama, está em [`pagamentos.md`](pagamentos.md#fluxo-de-compra). Resumo:

1. `POST /api/bookings` reserva os tickets por 10 min (booking `pending`).
2. `POST /api/bookings/{id}/checkout` cria o payment e o PaymentIntent no Stripe e devolve o `clientSecret`.
3. O front paga direto no Stripe (cartão ou Pix). O cartão **nunca passa pela API**.
4. O webhook `payment_intent.succeeded` vende os tickets e confirma a booking, numa transação. Se a booking já perdeu os tickets (pagamento atrasado e assento tomado), o pagamento é estornado.
5. O front consulta `GET /api/bookings/{id}` até ver `confirmed`.

O cancel e a expiração de uma booking com pagamento pendente cancelam o PaymentIntent no Stripe antes de soltar os tickets (ver [`pagamentos.md`](pagamentos.md#cancel-e-expiração)).

- O `userId` **nunca vai no body**. Ele vem da sessão (cookie). Assim um user não reserva nem paga em nome de outro.

## Endpoints

| Rota | Quem |
|---|---|
| `GET /api/venues` (filtros `search` e `city`, paginado), `GET /api/venues/{id}` (com setores e fileiras) | qualquer um |
| `POST /api/venues` (local + setores) | organizer, admin |
| `PUT/DELETE /api/venues/{id}`, `POST /api/venues/{id}/sections`, `PUT/DELETE /api/venues/{id}/sections/{sectionId}` | organizer dono, admin |
| `GET /api/events` (só `published`, paginado, filtros `search`, `city`, `category`, `from`, `to`), `GET /api/events/{id}` (draft só para o dono e o admin) | qualquer um |
| `POST /api/events`, `GET /api/events/mine` (eventos do caller, todos os status) | organizer, admin |
| `PUT/DELETE /api/events/{id}`, `POST /api/events/{id}/publish`, `POST /api/events/{id}/cancel` | organizer dono, admin |
| `POST /api/events/{id}/tickets` (gera um lote por setor) | organizer dono, admin |
| `GET /api/events/{id}/tickets` (disponibilidade por setor e lote), `GET /api/events/{id}/tickets/sections/{sectionId}` (mapa de assentos), `GET /api/events/{id}/tickets/stream` (mudanças do mapa por SSE) | qualquer um |
| `POST /api/bookings` (reserve) | user logado |
| `POST /api/bookings/{id}/checkout`, `POST /api/bookings/{id}/cancel`, `GET /api/bookings/{id}` | dono da booking, admin |
| `GET /api/bookings/me` (minhas compras, paginado, filtro `status`) | user logado |
| `POST /api/payments/stripe/webhook` | anônimo, com a assinatura do Stripe |

- As rotas de leitura pública precisam de `[AllowAnonymous]`, por causa da fallback policy (ver `Docs/roles-e-autorizacao.md`). O `AuthorizationAttributesTests` precisa ser atualizado junto.
- "Organizer dono" não cabe em atributo. A policy `AdminOrOrganizer` barra os outros roles, e o service compara o dono (`venues.created_by_id`, `events.organizer_id`) com o user logado (`CurrentUser.CanManage`).

## Regras

- **Evento com ingresso vendido não é apagado**, só cancelado.
- **Local com evento futuro não é apagado** (`409 VenueHasUpcomingEvents`).
- Depois de gerar os ingressos, o evento **não troca de local** (`409 EventHasTickets`), e setores com ticket não podem ser editados nem removidos (`409 SectionHasTickets`).
- Evento **sem ingresso não é publicado** (`409 EventHasNoTickets`).
- Apagar um evento `draft` apaga os tickets e lotes dele de vez (draft nunca vendeu), para não travar os setores do local.
- Gerar ingressos de novo para o mesmo evento cria **lotes novos**, até a capacidade do setor.
- Não dá para reservar ingresso de evento que não está `published` ou que já começou.
- Uma booking tem tickets de um evento só, e no máximo 10.

## Ordem de implementação

1. ~~**Venue**~~ (com setores e assentos): feito.
2. ~~**Event**~~ (status, organizer dono, listagem pública paginada): feito.
3. ~~**Tickets**~~ (lotes e disponibilidade): feito.
4. ~~**Booking**~~ (reserve, cancel, minhas compras e teste de concorrência): feito.
5. **Pagamentos (Stripe)**, em 3 PRs (ver [`pagamentos.md`](pagamentos.md)):
   1. ~~Tabela `payments` e preço mínimo do ticket~~: feito.
   2. ~~Caminho feliz: checkout, webhook `succeeded` e idempotência~~: feito.
   3. ~~Caminho triste: recusa, cancel e expiração cancelando o PI, estorno do pagamento atrasado~~: feito.

## Decisões

- **Sem entidade de artista.** Seria mais um CRUD para manter sem agregar à proposta do MVP (venda escalável). Se um dia precisar de página de artista, entram `performers` e uma tabela N:N `event_performers`, sem mudar `events`.
- **Assento é opcional.** Setor de pista não tem linhas em `seats`.
- **Admin e organizer cadastram local.** O organizer só mexe nos locais que cadastrou. Locais duplicados entre organizers são aceitos por enquanto.
- **Assentos por fileira + quantidade**, numerados a partir de 1. Numeração como "12A" fica de fora.
- **Categoria do evento é texto livre.** O front sugere as comuns num select e aceita outra. Se precisar, um `GET /api/events/categories` com as categorias distintas dos eventos publicados alimenta esse select.
- **Filtro de data por intervalo `from`/`to`**, não por dia, e o padrão é só eventos futuros.
- **Só draft é apagado.** O evento publicado é cancelado.
- **Ingressos em lotes.** Gerar de novo cria um lote novo no setor, em vez de ser bloqueado. Só o lote de menor número com ingresso livre vende.
- **Evento publicado tem ingresso.** O publish exige pelo menos um ticket.
- **`booking_items` guarda o histórico.** O `tickets.booking_id` diz só quem segura o ticket agora; as bookings expiradas e canceladas continuam com os itens.
- **Pista é reservada por quantidade**, não por ticket id, e a API pega do lote atual.
- **Até 10 ingressos por booking.** O limite por user por evento fica para depois.
- **Cache por TTL + versão, sem script.** A listagem é invalidada por um contador de versão que faz parte da chave, e não apagando as páginas. Os dados velhos que escapam da invalidação (edição de local) ficam limitados pelo TTL.
- **Ingresso tem preço mínimo** (`Tickets:MinPrice` no appsettings, padrão R$ 1,00). O Stripe não cobra menos de R$ 0,50, então ingresso grátis não existe e toda booking passa do mínimo. A API não sobe com um mínimo abaixo de R$ 0,50.

## Pendências

- [ ] **Limite de ingressos** por user por evento (hoje só 10 por booking).
- [ ] **Reembolso** quando um evento `published` com vendas é cancelado (entra com o Stripe, ver [`pagamentos.md`](pagamentos.md#pendências)).
