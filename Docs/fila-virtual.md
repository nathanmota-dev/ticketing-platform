# Fila virtual (virtual waiting queue)

Na abertura de vendas, o gargalo é a escrita no PostgreSQL. Cada comprador segura conexões do banco para reservar, pagar e confirmar, e o número de conexões tem um limite. O pool do Npgsql reaproveita as conexões abertas, mas não aumenta esse teto. A fila virtual deixa no máximo **N compradores ativos ao mesmo tempo**. Os demais esperam no Redis, sem tocar no banco, e recebem a posição: "você é o 12º, há 11 na sua frente".

## Resumo

- A fila é **global**, e não por evento, porque o limite é do banco, que é um só. Com uma fila por evento, N eventos abertos ao mesmo tempo somariam N × eventos compradores no banco.
- **A fila só aparece quando enche.** Com menos de N passes válidos, quem entra é admitido no mesmo request. Com as N vagas ocupadas, a pessoa recebe a posição e espera.
- A pessoa admitida recebe um **passe com prazo** (`WaitingQueue:PassMinutes`). A vaga volta para a fila quando a compra termina (o webhook confirma a booking), quando a pessoa sai (`DELETE /api/waiting-queue/me`) ou quando o passe vence.
- **Só a reserva** (`POST /api/bookings`) exige o passe. Buscar e ver eventos não passa pela fila. Checkout e cancel também não, porque a booking já existe.
- **Não há job.** A limpeza e a admissão dos próximos acontecem quando alguém entra ou consulta a posição, num **script Lua** atômico.
- É **fail-open**: com o Redis fora do ar, todos passam, e o PostgreSQL continua decidindo pelo update condicional.
- Fica atrás da flag **`Features:WaitingQueue`** (desligada quando ausente).

```mermaid
sequenceDiagram
    participant C as Client
    participant API
    participant R as Redis
    participant DB as PostgreSQL
    C->>API: POST /api/waiting-queue
    API->>R: script de admissão
    R-->>API: waiting, posição 12
    API-->>C: 200 waiting (pollAfterSeconds: 5)
    loop a cada pollAfterSeconds
        C->>API: GET /api/waiting-queue/me
        API->>R: script de admissão (heartbeat)
        R-->>API: waiting / admitted
        API-->>C: 200
    end
    C->>API: POST /api/bookings
    API->>R: ZSCORE active (tem passe?)
    API->>DB: reserva (update condicional)
    API->>R: estende o passe até o fim do hold
    API-->>C: 201
```

## Por que contar compradores e não conexões

Uma conexão do pool fica ocupada só alguns milissegundos por query, enquanto o comprador fica minutos no fluxo. O número de conexões abertas oscila a cada request, e cada instância só vê o próprio pool. Por isso a fila conta os **compradores admitidos** no Redis, um número que todas as instâncias compartilham e que não oscila. O N (`WaitingQueue:MaxActiveBuyers`) é o quanto o banco aguenta: parta das conexões disponíveis (o pool do Npgsql tem 100 por instância por padrão) e ajuste com o teste de carga (k6), que mede quantos compradores simultâneos o primário sustenta. Na borda local, o primário chegou ao teto de ~158 compras/s com uns 50 compradores sem pausa. Como uma pessoa de verdade leva segundos entre um clique e outro, o padrão de 100 ficou seguro (ver [`teste-de-carga.md`](teste-de-carga.md)). Com várias instâncias, o pool de cada uma (`Database:MaxPoolSize`) também tem que caber no `max_connections` do PostgreSQL.

## Rotas

| Rota | O que faz | Respostas |
|---|---|---|
| `POST /api/waiting-queue` | Entra na fila, ou é admitido na hora. Entrar de novo mantém o lugar. Rate limit por user `join-queue` (10/min) | `200`, `401`, `429` |
| `GET /api/waiting-queue/me` | Posição e heartbeat. O poll também admite os próximos | `200`, `401`, `404 NotInWaitingQueue` |
| `DELETE /api/waiting-queue/me` | Sai da fila ou devolve o passe | `204`, `401` |
| `POST /api/bookings` | Exige o passe (`[RequiresWaitingQueuePass]`, depois do rate limit) | `403 WaitingQueuePassRequired` sem passe |

Resposta (`WaitingQueueStatusResponse`):

```json
{ "status": "waiting", "position": 12, "aheadOfYou": 11, "waitingCount": 340, "passExpiresAt": null, "pollAfterSeconds": 5 }
{ "status": "admitted", "position": null, "aheadOfYou": null, "waitingCount": 340, "passExpiresAt": "2026-12-04T15:15:00Z", "pollAfterSeconds": null }
```

Com a flag desligada ou o Redis fora do ar, a resposta é `admitted` com `passExpiresAt: null`: nada limita a reserva.

## O modelo no Redis

| Chave | Tipo | Conteúdo |
|---|---|---|
| `waiting-queue:active` | sorted set | userId → fim do passe (ms Unix) |
| `waiting-queue:waiting` | sorted set | userId → número de chegada. O rank é a posição (FIFO) |
| `waiting-queue:seen` | sorted set | userId → último poll (ms), para tirar quem fechou a página |
| `waiting-queue:seq` | string | contador `INCR` do número de chegada |

### O script de admissão

Entrar (`join=1`) e consultar (`join=0`) rodam o mesmo script (`RedisWaitingQueue`), que o Redis executa sem intercalar outro comando:

1. `ZREMRANGEBYSCORE active -inf agora`: os passes vencidos liberam a vaga.
2. Quem está esperando sem poll há mais que `IdleSeconds` sai de `waiting` e `seen`, até 1.000 por chamada.
3. Se o user tem passe válido, responde `admitted`.
4. Se não está na fila: com `join=1`, entra com o próximo `INCR seq`; com `join=0`, responde "fora da fila" (`404`).
5. Atualiza o heartbeat do user em `seen`.
6. `livres = N - ZCARD active`: admite os primeiros `livres` da fila (`ZADD active agora+passe`, `ZREM waiting/seen`).
7. Responde `admitted` com o fim do passe, ou `waiting` com a posição (`ZRANK + 1`) e o total na fila.

Quem foi admitido pelo poll de outra pessoa descobre no próprio próximo poll (passo 3).

Por que um script: a admissão lê (quantos passes, quem é o próximo) e escreve (`ZADD`/`ZREM`) em várias chaves. Feita em comandos separados, duas instâncias poderiam ver a mesma vaga livre e admitir duas pessoas para ela. No script, a sequência é atômica, e o teste com 200 entradas simultâneas nunca passa de N admitidos. Como o ticket lock, o script usa várias chaves e precisa de um Redis de um nó só (num cluster, as chaves precisariam de uma *hash tag*).

As outras operações são comandos simples:

- **Tem passe?** `ZSCORE active user > agora`, no filtro da reserva.
- **Estender o passe:** depois do commit da reserva, `ZADD active XX GT <fim do hold> user`, para a vaga continuar ocupada enquanto a pessoa paga. `XX` só altera um passe que existe, e `GT` nunca encurta.
- **Liberar:** `ZREM` em `active`, `waiting` e `seen`, num batch. Roda no `DELETE /api/waiting-queue/me` e depois que o webhook confirma a booking.

## O client

1. Antes de reservar, `POST /api/waiting-queue`.
2. Se vier `waiting`, mostra a posição e faz `GET /api/waiting-queue/me` a cada `pollAfterSeconds`. Quem para de fazer poll por `IdleSeconds` perde o lugar (o `GET` responde `404`, e o client entra de novo).
3. Com `admitted`, reserva antes de `passExpiresAt`. A reserva estende o passe até o fim do hold, então dá tempo de pagar.
4. Um `403 WaitingQueuePassRequired` na reserva (o passe venceu) manda o client de volta ao passo 1.

## Fail-open

Com o Redis fora do ar, entrar e consultar respondem `admitted`, e o filtro deixa a reserva passar. A API loga um warning e conta `ticketing.waiting_queue.unavailable`. É o mesmo comportamento do ticket lock e do rate limit: o Redis protege o banco, mas não é obrigatório, e o PostgreSQL continua decidindo quem leva o ingresso pelo update condicional.

## Configuração

```json
"Features": { "WaitingQueue": true },
"WaitingQueue": {
  "MaxActiveBuyers": 100,
  "PassMinutes": 15,
  "IdleSeconds": 60,
  "PollSeconds": 5
},
"RateLimiting": { "JoinQueue": { "PermitLimit": 10, "WindowSeconds": 60 } }
```

Com a flag ligada, a API não sobe se `MaxActiveBuyers`, `PassMinutes` ou `PollSeconds` não forem positivos, se `IdleSeconds` for menor que dois polls, ou se `PassMinutes` for menor que `Bookings:HoldMinutes`.

## Métricas

`ticketing.waiting_queue.joined`, `.admitted`, `.pass_required` (reservas barradas sem passe) e `.unavailable`.

## Testes

- `Integration/RedisWaitingQueueTests` (Redis de verdade, Testcontainers) cobre:
  - a admissão direta;
  - a ordem de chegada;
  - entrar de novo sem perder o lugar;
  - o passe vencido e o `DELETE` liberando a vaga;
  - quem para de fazer poll saindo da fila;
  - 200 entradas simultâneas sem passar de N;
  - o `ZADD XX GT`;
  - o fail-open.
- `RequiresWaitingQueuePassAttributeTests`, `WaitingQueueControllerTests`, `WaitingQueueServiceTests` e `WaitingQueueServiceCollectionExtensionsTests` cobrem o filtro, o HTTP, as respostas, a flag e a validação.

## Limites aceitos

- **Ninguém avisa a pessoa admitida.** Ela descobre no próximo poll, então a vaga fica parada até `pollAfterSeconds`. Um push (SSE) resolveria, mas o poll já é o heartbeat.
- **Um passe vale por user, não por compra.** Quem cancela a booking continua com o passe até ele vencer, e pode reservar de novo.
- **A vaga de quem some sem pagar** só volta quando o passe vence: no fim do hold ou do passe, o que vier depois.
