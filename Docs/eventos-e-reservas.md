# Eventos, ingressos e reservas (proposta)

> Proposta para a fase de CRUD. Nada aqui está implementado ainda. As decisões em aberto estão em **Pendências**.

## Resumo

- Um **evento** acontece em um **local** (`venue`) e pertence a um **organizer**.
- **Não há entidade de artista.** O nome do artista vai no `name` e na `description` do evento. O foco do MVP é escalar a venda (cache, CDN, fila), não cobrir todo o catálogo do Ticketmaster.
- O local é dividido em **setores**. Um setor pode ter **assentos marcados** ou ser **pista** (sem assento, só capacidade).
- Ingresso **não tem CRUD unitário**. O organizer gera os ingressos do evento **em lote**, a partir dos setores e assentos do local, com preço por setor.
- A compra tem duas etapas: **reserve** (segura os ingressos por 10 min) e **confirm** (paga e fecha a compra).
- Na fase de CRUD, a reserva fica no banco. O lock no Redis do README entra depois.

## Tabelas e relacionamentos

`users` e `roles` já existem e aparecem só para mostrar as ligações. Todas as tabelas usam snake_case e ids `uuid` (v7), como `users`.

```mermaid
erDiagram
    users ||--o{ events : "organiza"
    users ||--o{ bookings : "faz"

    venues ||--o{ venue_sections : "tem"
    venue_sections ||--o{ seats : "tem (se for setor com assento)"
    venues ||--o{ events : "recebe"

    events ||--o{ tickets : "tem"
    venue_sections ||--o{ tickets : "setor do ingresso"
    seats |o--o{ tickets : "assento (null na pista)"

    bookings ||--|{ booking_items : "tem"
    tickets ||--o{ booking_items : "aparece em"
    bookings |o--o{ tickets : "segura agora"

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
        int capacity "na pista, quantos ingressos cabem"
    }

    seats {
        uuid id PK
        uuid section_id FK
        varchar row "ex.: F"
        varchar number "ex.: 12"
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

    tickets {
        uuid id PK
        uuid event_id FK
        uuid section_id FK
        uuid seat_id FK "null na pista"
        numeric price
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
        varchar payment_reference "id do pagamento (fake agora, Stripe depois)"
        timestamptz created_at
    }

    booking_items {
        uuid booking_id PK, FK
        uuid ticket_id PK, FK
        numeric price "preço no momento da reserva"
    }
```

## Cada tabela

### `venues`, `venue_sections` e `seats`

Isso é o "seatMap" do diagrama original, quebrado em tabelas.

- **`venues`**: o local. O endereço fica separado (`city`, `state`, `country`) para a busca filtrar por cidade.
- **`venue_sections`**: os setores do local. O `type` diz se o setor tem assento marcado (`seated`) ou é pista (`general_admission`).
- **`seats`**: só existem em setor `seated`. Cada linha é um assento (fila + número). Em setor `seated`, a capacidade é a contagem de assentos. Em pista, vale o `capacity`.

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

Validação de cada setor:

| `type` | `capacity` | `seats` |
|---|---|---|
| `general_admission` | obrigatório | não pode vir |
| `seated` | não vem (é a contagem de assentos) | obrigatório, pelo menos um |

### `events`

- **`organizer_id`**: quem criou. O organizer só edita os próprios eventos. O admin edita todos.
- **`status`**:
  - `draft`: o organizer está montando. Não aparece na listagem pública e não vende.
  - `published`: aparece e vende.
  - `cancelled`: não vende mais. É o que se faz com evento que já vendeu, em vez de apagar.

### `tickets`

Um ingresso à venda de um evento. É gerado em lote:

- Setor `seated`: **um ticket por assento**, com `seat_id` preenchido.
- Setor `general_admission`: **`capacity` tickets** sem `seat_id`. Um ingresso de pista é igual a outro, então a reserva pega qualquer um livre do setor.

O `price` é por setor na geração (o organizer manda "Pista = 200, Cadeira A = 350"), mas fica gravado em cada ticket.

**Status do ticket:**

| Status | Quando |
|---|---|
| `available` | livre para reservar |
| `reserved` | preso a uma booking `pending` até `reserved_until` |
| `sold` | booking confirmada |

**Expiração sem job.** Um ticket `reserved` com `reserved_until` no passado conta como livre. A reserva seguinte simplesmente o pega de volta. Não precisa de job nem de Redis por enquanto.

**Concorrência.** Dois users reservando o mesmo ticket ao mesmo tempo não podem os dois conseguir. A reserva é um update condicional:

```sql
UPDATE tickets
SET status = 'reserved', booking_id = @bookingId, reserved_until = @expiresAt
WHERE id = ANY(@ticketIds)
  AND (status = 'available' OR (status = 'reserved' AND reserved_until < now()));
```

Se o número de linhas alteradas for menor que o número de tickets pedidos, a reserva falha inteira (tudo ou nada) e a transação volta. O `xmin` como concurrency token cobre os outros updates feitos pelo EF.

### `bookings` e `booking_items`

- **`bookings`**: uma compra (ou tentativa de compra) de um user, sempre de **um evento só**.
- **`booking_items`**: quais tickets entraram na booking e por quanto. É o **histórico**: continua lá mesmo depois que a booking expira ou é cancelada.
- **`tickets.booking_id`**: é só "quem segura este ticket agora". Quando a booking expira ou é cancelada, ele volta a `null`, mas o `booking_items` guarda o que aconteceu.

**Status da booking:**

| Status | Quando |
|---|---|
| `pending` | reservada, esperando o confirm até `expires_at` |
| `confirmed` | pagamento aprovado. Os tickets viram `sold` |
| `cancelled` | o user cancelou. Os tickets voltam a `available` |
| `expired` | passou do `expires_at` sem confirm |

Como não há job, uma booking `pending` vencida é marcada `expired` quando alguém a lê ou tenta confirmar.

## Fluxo de compra

```mermaid
sequenceDiagram
    participant C as Client
    participant A as API
    participant DB as PostgreSQL
    participant P as IPaymentService (fake)

    C->>A: POST /api/bookings { ticketIds }
    A->>DB: cria booking pending (expires_at = agora + 10 min)
    A->>DB: UPDATE tickets condicional (tudo ou nada)
    A-->>C: 201 booking pending

    C->>A: POST /api/bookings/{id}/confirm { paymentDetails }
    A->>DB: booking é do user, está pending e não venceu?
    A->>P: cobra total_amount
    P-->>A: aprovado (payment_reference)
    A->>DB: booking confirmed, tickets sold
    A-->>C: 200 booking confirmed
```

- O `userId` **nunca vai no body**. Ele vem da sessão (cookie). Assim um user não reserva nem confirma em nome de outro.
- O `paymentDetails` vai direto para o `IPaymentService` e **nunca é salvo**. Hoje o service é fake e sempre aprova. Depois vira Stripe.

## Endpoints

| Rota | Quem |
|---|---|
| `GET /api/venues`, `GET /api/venues/{id}` (com setores e assentos) | qualquer um |
| `POST/PUT/DELETE /api/venues`, setores e assentos | admin |
| `GET /api/events` (só `published`, paginado, filtros `city`, `date`, `category`), `GET /api/events/{id}` | qualquer um |
| `POST /api/events` | organizer, admin |
| `PUT/DELETE /api/events/{id}`, `POST /api/events/{id}/publish`, `POST /api/events/{id}/cancel` | organizer dono, admin |
| `POST /api/events/{id}/tickets` (gera em lote, preço por setor) | organizer dono, admin |
| `GET /api/events/{id}/tickets` (disponibilidade por setor e assento) | qualquer um |
| `POST /api/bookings` (reserve) | user logado |
| `POST /api/bookings/{id}/confirm`, `POST /api/bookings/{id}/cancel`, `GET /api/bookings/{id}` | dono da booking, admin |
| `GET /api/bookings/me` | user logado |

- As rotas de leitura pública precisam de `[AllowAnonymous]`, por causa da fallback policy (ver `Docs/roles-e-autorizacao.md`). O `AuthorizationAttributesTests` precisa ser atualizado junto.
- "Organizer dono" não cabe em atributo. É uma checagem no service, comparando `events.organizer_id` com o user logado.

## Regras

- **Evento com ingresso vendido não é apagado**, só cancelado.
- **Local com evento futuro não é apagado.**
- Depois de gerar os ingressos, o evento **não troca de local**, e setores e assentos usados não podem ser removidos.
- Gerar ingressos de novo para o mesmo evento é bloqueado (ou só gera os setores que faltam; ver Pendências).
- Não dá para reservar ingresso de evento que não está `published` ou que já começou.
- Uma booking tem tickets de um evento só.

## Ordem de implementação

1. **Venue** (com setores e assentos): não depende de nada.
2. **Event**: status, organizer dono, listagem pública paginada.
3. **Tickets**: geração em lote e disponibilidade.
4. **Booking**: reserve, confirm com pagamento fake, cancel, minhas compras e teste de concorrência.

## Decisões

- **Sem entidade de artista.** Seria mais um CRUD para manter sem agregar à proposta do MVP (venda escalável). Se um dia precisar de página de artista, entram `performers` e uma tabela N:N `event_performers`, sem mudar `events`.
- **Assento é opcional.** Setor de pista não tem linhas em `seats`.

## Pendências

- [ ] **Quem cadastra local:** só admin, ou organizer também. Com organizer, aparecem locais duplicados.
- [ ] **Pista:** confirmar se entra já na primeira versão ou se todo setor tem assento.
- [ ] **`booking_items`:** manter o histórico ou ficar só com `tickets.booking_id` (mais simples, mas perde as bookings expiradas e canceladas).
- [ ] **Gerar ingressos de novo:** bloquear ou permitir para setores novos.
- [ ] **Limite de ingressos** por user por evento.
- [ ] **Reembolso** quando um evento `published` com vendas é cancelado (entra com o Stripe).
