# Expiração do hold

Uma reserva segura os tickets por `Bookings:HoldMinutes` (10 min por padrão). Quando o prazo vence sem pagamento, a booking tem que virar `expired` e os assentos têm que voltar ao mapa de quem está olhando. Esta etapa faz isso na hora, por uma fila com TTL e *dead-letter* no RabbitMQ, em vez de esperar alguém tocar na booking.

## Resumo

- Depois do **commit** do reserve, a API agenda a expiração da booking: uma mensagem persistente numa **fila de espera** sem consumer, cujo TTL é o hold mais uma margem (`RabbitMq:HoldExpiryGrace`, 5 s).
- Quando o TTL vence, o RabbitMQ manda a mensagem para a **dead-letter exchange** `hold-expiry`, que a entrega à fila `hold-expiry`. Essa fila é **compartilhada** pelas instâncias da API, e cada mensagem é processada por uma só.
- O consumer chama a mesma regra da expiração lazy (`BookingHolds.ExpireIfDueAsync`): cancela o PaymentIntent pendente, solta os tickets, libera o lock no Redis e **publica `available`** no SSE.
- Vem com a flag **`Features:RabbitMq`**, a mesma dos assentos em tempo real. Desligada, nada muda: a expiração continua só lazy.
- É **best effort**. A correção nunca dependeu do consumer: um hold vencido já conta como livre na próxima reserva, e o webhook estorna um pagamento que chega atrasado. Uma mensagem perdida só deixa a booking para a expiração lazy.

```mermaid
flowchart LR
    R["POST /api/bookings"] -->|"após o commit"| S["IHoldExpiryScheduler"]
    S -->|"buffer em memória"| F["HoldExpiryForwarder<br/>(worker)"]
    F -->|"publish persistente<br/>+ publisher confirm"| W[("hold-expiry.wait.605s<br/>TTL 605 s, sem consumer")]
    W -->|"TTL vence<br/>(dead-letter)"| X{{"exchange fanout<br/>hold-expiry"}}
    X --> Q[("fila hold-expiry<br/>compartilhada")]
    Q --> CA["HoldExpiryConsumer A"]
    Q --> CB["HoldExpiryConsumer B"]
    CA --> H["HoldExpiryHandler<br/>→ BookingHolds.ExpireIfDueAsync"]
    CB --> H
    H -->|"available"| P["ISeatChangePublisher<br/>(SSE)"]
```

## Topologia

| Nome | Tipo | Detalhes |
|---|---|---|
| `hold-expiry.wait.<N>s` | fila durável, sem consumer | `x-message-ttl` = hold + margem, arredondado para cima em segundos; `x-dead-letter-exchange` = `hold-expiry`. O publish vai pela exchange default, com a fila como routing key. |
| `hold-expiry` | exchange *fanout*, durável | Recebe as mensagens que venceram na fila de espera. |
| `hold-expiry` | fila durável, compartilhada | Ligada à exchange. Os consumers de todas as instâncias leem dela (*competing consumers*). |

O forwarder e o consumer declaram tudo ao subir (declarar é idempotente), então tanto faz quem sobe primeiro.

## Por que assim

- **O TTL é da fila, e não de cada mensagem.** O RabbitMQ só descarta a mensagem que está na **cabeça** da fila. Com TTL por mensagem, uma de 10 min na frente seguraria uma de 2 min atrás dela. Como toda mensagem espera o mesmo tempo, a ordem da fila já é a ordem de vencimento.
- **O TTL está no nome da fila.** O RabbitMQ recusa (`PRECONDITION_FAILED`) declarar de novo uma fila com outro `x-message-ttl`. Se `HoldMinutes` mudar, a API passa a usar uma fila nova, e a antiga esvazia sozinha na mesma exchange. Por isso o publish vai direto na fila atual: uma exchange com as duas filas ligadas mandaria cópia para as duas.
- **A margem (`HoldExpiryGrace`).** O `ExpiresAt` é calculado no começo do reserve, e o publish acontece depois do commit. Os relógios das instâncias também podem diferir um pouco. Sem a margem, a mensagem poderia chegar antes do vencimento, quando a booking ainda não pode expirar.
- **Fila compartilhada, e não uma por instância.** Os assentos em tempo real usam fanout com uma fila por instância, porque **todas** as instâncias precisam avisar os próprios clients. Aqui é o contrário: cada expiração tem que acontecer **uma vez**. Quem tem SSE aberto em outra instância recebe o `available` pelo fanout do `seat-changes`.
- **Mensagem persistente com publisher confirm.** Diferente da mudança de assento (transiente, inútil depois de alguns segundos), cada mensagem aqui é uma booking que precisa expirar dali a 10 min. O forwarder só considera publicada a mensagem que o broker confirmou.
- **Sem outbox.** Commit e publish são duas escritas. Se a instância cair entre as duas, a mensagem se perde. Um *transactional outbox* (gravar a mensagem na mesma transação e publicar depois) fecharia esse buraco, mas com uma tabela e um job a mais. Como a expiração lazy cobre a perda e a correção não depende do consumer, o projeto aceita a perda, coerente com o fail-open do resto.

## O consumer

Para cada mensagem, o `HoldExpiryConsumer` abre um scope (um `DbContext` por mensagem) e chama o `HoldExpiryHandler`. O handler:

1. Chama `DbAccessContext.AsSystem()` antes da primeira query. A mensagem não tem user por trás, e a booking pode ser de qualquer um (ver [`rate-limit-e-rls.md`](rate-limit-e-rls.md)). Só a API publica nessas filas, porque só ela tem as credenciais do broker, do mesmo jeito que só o Stripe assina o webhook.
2. Lê a booking e decide:

| Outcome | Quando | O que faz |
|---|---|---|
| `expired` | `pending` e vencida | Expira como a lazy: cancela o PI, solta os tickets, publica `available` e registra o atraso. |
| `settled` | Não está mais `pending` (paga, cancelada ou já expirada pela lazy), ou outra request a mudou no meio (`xmin`) | Nada. |
| `payment_in_progress` | O PI já foi pago | Nada: o webhook confirma a booking. |
| `not_due` | O hold ainda não acabou (relógio adiantado além da margem) | Nada: fica para a expiração lazy. |
| `not_found` | Não existe booking com esse id | Nada. |

- **Ack só depois de processar.** Se a instância parar no meio, a mensagem volta para a fila e outra instância a pega. Por isso tudo é idempotente: a mesma mensagem duas vezes encontra a booking `settled`.
- **Falha** (o banco fora, por exemplo): espera 5 s e devolve a mensagem para a fila (`nack` com requeue). Se ela falhar de novo (`redelivered`), é descartada e contada, e a booking fica para a lazy. Assim uma mensagem ruim não fica girando para sempre.
- **Mensagem ilegível:** ack e descarte, contado.
- Prefetch 16 e até 4 mensagens processadas ao mesmo tempo, porque cada uma lê o banco e pode chamar o Stripe.

## Fail-open

- **Broker fora no publish:** o forwarder descarta a mensagem, conta (`broker_unavailable`) e loga uma vez só até voltar. O reserve nunca espera o broker: o agendamento só entra num buffer em memória (1024). Com o buffer cheio, a mensagem é descartada (`buffer_full`).
- **Broker fora no consumo:** as mensagens esperam no broker (filas duráveis) e são entregues quando a conexão volta. O client reconecta sozinho.
- **API sobe sem RabbitMQ:** os workers conectam em segundo plano, com retry.
- **Em todos os casos**, a booking que não foi expirada pelo consumer expira na próxima leitura, checkout ou cancel, e os tickets dela já estão livres para a próxima reserva.

## Sem RabbitMQ (`Features:RabbitMq` desligada)

O `NoOpHoldExpiryScheduler` não agenda nada, e não há conexão nem worker. A expiração continua só lazy, como antes desta etapa. Isso basta para o deploy `demo`, com um dyno (ver [`deploy.md`](deploy.md#sem-rabbitmq)).

## Configuração

```json
"Bookings": { "HoldMinutes": 10 },
"RabbitMq": {
  "HoldExpiryGrace": "00:00:05"
},
"Features": { "RabbitMq": true }
```

- A conexão é a mesma seção `RabbitMq` dos assentos em tempo real (ver [`assentos-em-tempo-real.md`](assentos-em-tempo-real.md#configuração)).
- A API não sobe com `HoldExpiryGrace` negativo.
- Com `HoldMinutes` 10 e a margem padrão, a fila de espera é a `hold-expiry.wait.605s`.

## Métricas

| Métrica | O que mostra |
|---|---|
| `ticketing_hold_expiry_scheduled_total` | Agendamentos depois de um reserve. |
| `ticketing_hold_expiry_dropped_total` | Mensagens perdidas, por `reason`: `buffer_full`, `broker_unavailable`, `invalid_message` ou `failed` (falhou duas vezes). Essas bookings expiram pela lazy. |
| `ticketing_hold_expiry_processed_total` | Mensagens processadas pelo consumer, por `outcome` (tabela acima). |
| `ticketing_hold_expiry_lag_seconds` | Histograma do atraso entre o fim do hold e a expiração pelo consumer. Fica perto da margem; acima disso, o consumer está atrasado. |

A `ticketing_bookings_expired_total` conta as duas expirações (lazy e consumer).

## Ver funcionando

1. `docker compose -p ticketing-platform up -d`.
2. Suba a API com o hold curto e a flag ligada, por variável de ambiente: `Features__RabbitMq=true Bookings__HoldMinutes=2 dotnet run --launch-profile http`.
3. Abra o stream do evento (`curl -N http://localhost:5158/api/events/{eventId}/tickets/stream`) e reserve um assento: chega `taken`.
4. Sem fazer mais nenhuma request, uns 2 min e 5 s depois chega `available`, e `GET /api/bookings/{id}` mostra `expired`.
5. Na UI do RabbitMQ (http://localhost:15672): a fila `hold-expiry.wait.125s` segura a mensagem durante o hold e a `hold-expiry` esvazia logo depois. Em *Connections* aparecem a `ticketing-api hold-expiry publisher` e a `ticketing-api hold-expiry consumer`.
6. No Grafana: `ticketing_hold_expiry_processed_total{outcome="expired"}` e o histograma `ticketing_hold_expiry_lag_seconds`.
7. Com a flag desligada, o stream não recebe `available` sozinho, e o RabbitMQ não tem nenhuma conexão da API.

## Testes

| Teste | O que cobre |
|---|---|
| `HoldExpiryHandlerTests` | Cada outcome; `AsSystem` antes da query; a expiração publica `available` com os assentos soltos e mede o atraso; PI pago não solta nada; conflito de `xmin` vira `settled`; outros erros passam adiante para a mensagem voltar. |
| `HoldExpiryServiceCollectionExtensionsTests` | A flag escolhe o NoOp (sem workers) ou o RabbitMQ (2 workers e o handler por scope); as settings compartilhadas com os assentos em tempo real; a margem negativa é recusada; o nome e o TTL da fila de espera. |
| `BookingServiceTests` (seção *Hold expiry*) | O reserve agenda depois do commit; um reserve que falha não agenda. |
| `RowLevelSecurityTests.HoldExpiryHandler_ExpiresTheBookingOfAnyUser_AsSystem` | O handler, num scope vazio como o do consumer, expira a booking de outro user sob RLS no PostgreSQL de verdade. |
| `RabbitMqHoldExpiryTests` (Testcontainers, `rabbitmq:4-management`, hold de 0 min e margem de 1 s) | A mensagem chega depois do TTL; os argumentos e os bindings das filas (pela API de management); duas instâncias processam cada booking uma vez só; a mensagem espera no broker até um consumer subir; uma falha volta para a fila; duas falhas descartam; mensagem ilegível não para o consumer. |

Sem Docker, os testes de integração são pulados.

## Limites aceitos

- **Mensagem perdida** (instância caiu entre o commit e o publish, broker fora, buffer cheio): a booking expira pela lazy, e os tickets já estão livres para a próxima reserva. Só o aviso por SSE atrasa.
- **A expiração em lote do `GET /api/bookings/me`** continua sem publicar. Com o consumer, ela só pega uma booking nos poucos segundos entre o fim do hold e a mensagem chegar (a margem). Depois disso, o consumer já expirou e anunciou.
- **Container recriado localmente:** o RabbitMQ do docker-compose não tem volume, então as mensagens que estavam esperando se perdem. Num broker hospedado, as filas duráveis guardam as mensagens.
- **Classic queues, sem réplica.** Num cluster, as filas seriam *quorum queues*, com dead-lettering `at-least-once`. Com um nó só, a classic durável basta.
