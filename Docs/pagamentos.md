# Pagamentos com Stripe

## Resumo

- O pagamento usa o Stripe, em modo de teste em dev. A API cria um **PaymentIntent** (PI) e o front paga direto no Stripe com o Stripe.js e o `clientSecret`. O cartão **nunca passa pela API**.
- O PaymentIntent aceita **cartão e Pix**. A conta Stripe é do Brasil e a moeda é BRL. Boleto não é aceito.
- Quem confirma a compra é o **webhook** do Stripe, e não a resposta do checkout. No Pix isso é obrigatório, porque o pagamento acontece no app do banco minutos depois.
- A tabela **`payments`** guarda cada tentativa de pagamento de uma booking. O schema está em [`eventos-e-reservas.md`](eventos-e-reservas.md#payments).
- Ao cancelar ou expirar uma booking, a API cancela o PaymentIntent pendente no Stripe antes de soltar os tickets. Um pagamento que chega depois que a booking perdeu os tickets é **estornado**.
- O ticket tem **preço mínimo** (`Tickets:MinPrice`, padrão R$ 1,00), para que toda booking passe do mínimo de cobrança do Stripe.

## Fluxo de compra

```mermaid
sequenceDiagram
    participant C as Client
    participant A as API
    participant DB as PostgreSQL
    participant S as Stripe

    C->>A: POST /api/bookings { ticketIds }
    A->>DB: booking pending, tickets reserved (hold de Bookings:HoldMinutes)
    A-->>C: 201 booking pending

    C->>A: POST /api/bookings/{id}/checkout
    A->>DB: payment pending (no máximo 1 ativo por booking)
    A->>S: cria PaymentIntent (idempotency key = payment.id)
    S-->>A: pi_... + client_secret
    A->>DB: grava o pi_ no payment
    A-->>C: 200 { clientSecret, publishableKey, amount, expiresAt }

    C->>S: paga com Stripe.js (cartão ou Pix)

    alt pagamento aprovado
        S->>A: webhook payment_intent.succeeded (assinado)
        alt tickets ainda com a booking
            A->>DB: payment succeeded, tickets sold, booking confirmed (1 transação)
            A-->>S: 200
        else tickets tomados ou payment cancelado
            A->>DB: rollback
            A->>S: refund (idempotency key = refund-{paymentId})
            A->>DB: payment refunded
            A-->>S: 200 (502 se o refund falhar, e o Stripe reenvia)
        end
    else cartão recusado ou Pix vencido
        S->>A: webhook payment_intent.payment_failed
        A->>DB: grava payments.last_error (payment continua pending)
        A-->>S: 200
        Note over C,S: o user tenta de novo com o mesmo PaymentIntent
    end

    opt user cancela, ou a booking vence sem pagamento
        C->>A: POST /api/bookings/{id}/cancel (ou GET depois do hold)
        A->>S: cancela o PaymentIntent
        alt PI cancelado
            A->>DB: payment cancelled, tickets livres, booking cancelled/expired
            S->>A: webhook payment_intent.canceled (nada a mudar)
        else PI já pago
            A-->>C: 409 PaymentInProgress (o webhook confirma ou estorna)
        end
    end

    C->>A: GET /api/bookings/{id} (até ver confirmed)
```

- O `userId` vem da sessão (cookie), nunca do body.
- O front consulta a booking até ver `confirmed`. Mais tarde, o SSE vai avisar sem o front precisar perguntar.

### Estados do payment

```mermaid
stateDiagram-v2
    [*] --> pending: checkout
    pending --> pending: payment_failed (grava last_error)
    pending --> succeeded: succeeded, tickets ainda com a booking
    pending --> cancelled: cancel ou expiração da booking / payment_intent.canceled
    pending --> refunded: succeeded, tickets tomados
    cancelled --> refunded: succeeded de um PI cancelado só no banco
    succeeded --> [*]
    refunded --> [*]
```

Toda mudança de estado é um **update condicional** ao estado atual (`WHERE status = ...`). Reprocessar um evento não muda nada, e por isso não existe tabela de eventos processados.

## Como foi implementado

### Camadas

O Stripe fica atrás de uma interface. Outro provider (Mercado Pago, Pagar.me...) seria só mais uma implementação:

```
BookingsController / PaymentsController
        │
BookingService / PaymentService    regras: checkout, webhook, cancel, payments, tickets, booking
        │
BookingHolds                       o que os dois serviços dividem: expiração, soltar tickets, cancelar o PI
        │  recebem IPaymentProvider por injeção
IPaymentProvider                   contrato neutro (Services/Payments/IPaymentProvider.cs)
        │
StripePaymentProvider              a única classe que conhece o Stripe.net
```

- **`IPaymentProvider`**: `CreateChargeAsync`, `GetChargeAsync`, `CancelChargeAsync`, `RefundAsync` e `ParseWebhook`, mais `Name` e `PublicKey`.
- **Tipos neutros** (`PaymentProviderTypes.cs`): `CreateChargeInput`, `Charge`, `RefundInput`, `Refund` e `PaymentEvent`, este com `PaymentEventType` `Succeeded | Failed | Cancelled | Unknown`. Os valores são em reais (`decimal`), e a conversão para centavos é do provider.
- **Erros do provider:** erro de rede, timeout, 429, 409 (mesma idempotency key ainda em andamento) e 5xx viram `PaymentProviderException`, e a API responde `502 PaymentProviderUnavailable`. Um 4xx é bug e vira `500`.
- **Trocar de provider:** implementar `IPaymentProvider` e trocar o registro no `Program.cs`. A rota do webhook é por provider (`/api/payments/stripe/webhook`), porque cada um assina de um jeito.
- **Cancelar o PI fica no `BookingHolds`:** o `BookingService` (cancel) e o `PaymentService` (webhook) dependem dele. Pôr essa lógica no `PaymentService` criaria um ciclo, porque o `PaymentService` já depende do `BookingHolds`.

### Checkout

`POST /api/bookings/{id}/checkout` (dono da booking ou admin).

**Validações:**

| Condição | Resposta |
|---|---|
| A booking não é do user | `404 BookingNotFound` |
| A booking está vencida | `409 BookingExpired` |
| A booking não está `pending` | `409 InvalidBookingStatus` |
| O evento não está `published` | `409 InvalidEventStatus` |
| O total fica abaixo de R$ 0,50 | `409 BookingBelowMinimumCharge` |
| Faltam menos de 60 s de hold | `409 HoldTooShort` |

**É idempotente:**
- Se a booking já tem payment `pending`, a API busca o PI no Stripe e devolve o mesmo `clientSecret`.
- Se dois checkouts correm juntos, o segundo esbarra no índice único parcial `ix_payments_booking_id_active`, relê o payment existente e devolve o mesmo.

**A ordem:**
1. Grava o payment `pending`, ainda sem `provider_payment_id`, e faz commit antes de chamar o Stripe.
2. Cria o PI com:
   - `idempotencyKey = payment.id`
   - `amount` em centavos e `currency = brl`
   - `allowed_payment_method_types = [card, pix]`
   - Pix com `expires_at` = fim do hold
   - `metadata { bookingId, paymentId }`
3. Grava o `pi_...` com update condicional (`WHERE provider_payment_id IS NULL`).

Se o Stripe falhar no meio, a API devolve `502`. O próximo checkout repete a mesma key e recebe o mesmo PI, sem cobrar duas vezes.

O `client_secret` não é gravado: vem do Stripe a cada checkout. A resposta é `{ paymentId, clientSecret, publishableKey, amount, currency, expiresAt }`.

### Webhook

`POST /api/payments/stripe/webhook` (`[AllowAnonymous]`, `PaymentsController`).

- A API lê o body cru e valida a assinatura (`EventUtility.ConstructEvent`). Assinatura inválida dá `400 InvalidWebhookSignature`.
- O payment é encontrado pelo `pi_...`. Se o webhook chegar antes de o `pi_` ser gravado, a busca usa o `metadata.paymentId`.
- Payment desconhecido, valor ou moeda diferentes, ou um evento que a API não trata: a API loga, responde `200` e nada muda.

| Evento | O que a API faz |
|---|---|
| `payment_intent.succeeded` | Numa transação: payment `pending → succeeded`, tickets `reserved → sold` (`WHERE booking_id = @id AND status = 'reserved'`, sem olhar o `reserved_until`) e booking `confirmed`. Depois do commit, solta o lock do Redis. |
| `succeeded`, mas nem todos os tickets estão com a booking | A transação volta e a API estorna: `refund` com `idempotencyKey = refund-{paymentId}`, e o payment vira `refunded`. |
| `succeeded` de um payment `cancelled` | Estorna. É o caso de um PI cancelado só no banco, porque o checkout caiu antes de gravar o `pi_`, e que depois foi pago. |
| `succeeded` de um payment `succeeded` ou `refunded` | É entrega repetida: `200` e nada muda. |
| `payment_intent.payment_failed` | Grava o `last_error` (só se `pending`). O payment continua `pending`: o PI volta a `requires_payment_method` e o user tenta de novo. No Pix, significa QR vencido. |
| `payment_intent.canceled` | Payment `pending → cancelled`, se ainda não estiver. O cancel da API já marca; um cancel feito pelo Dashboard cai aqui. |

- Se o estorno falhar no Stripe, o webhook devolve `502` e o Stripe reenvia. O retry usa a mesma idempotency key, então não há estorno duplo.
- Um cancel que roda junto com o webhook esbarra no `xmin` da booking. Só um dos dois vence: a booking termina `confirmed` ou `cancelled`, nunca as duas coisas.

### Cancel e expiração

`BookingHolds.CancelPaymentAsync` roda fora de transação, porque é uma chamada HTTP. Ele lê o payment ativo da booking:
- Se o payment está `pending` e tem `pi_`, cancela o PI no Stripe. Se o Stripe confirma o cancelamento, o payment vira `cancelled`.
- Se o payment está `pending` sem `pi_` (o checkout caiu no meio), cancela só no banco.
- Cancelar no Stripe um PI já `succeeded`, `processing` ou `canceled` dá `400 payment_intent_unexpected_state`. Nesse caso o provider relê o PI e devolve o estado real, sem lançar exceção.

Cada fluxo trata o resultado de um jeito:

| Fluxo | PI cancelado | PI já pago (ou `processing`) | Stripe fora |
|---|---|---|---|
| **Cancel** (`POST /api/bookings/{id}/cancel`) | Solta os tickets e a booking vira `cancelled` | `409 PaymentInProgress`: a booking fica como está e o webhook a confirma | `502 PaymentProviderUnavailable`, a booking **não** é cancelada e o user tenta de novo |
| **Expiração preguiçosa** (`GET /api/bookings/{id}`, checkout e cancel de uma booking vencida) | Solta os tickets e a booking vira `expired` | A booking **não expira**: fica para o webhook vender, ou estornar se alguém pegou os tickets | Expira mesmo assim; se o PI for pago depois, o webhook estorna |
| **Expiração pelo consumer** (fila `hold-expiry`, com `Features:RabbitMq`; ver [`expiracao-do-hold.md`](expiracao-do-hold.md)) | Igual à preguiçosa | Igual à preguiçosa | Igual à preguiçosa |
| **Expiração em lote** (`GET /api/bookings/me`) | Não chama o Stripe | Não chama o Stripe | Não chama o Stripe |

Na expiração em lote, se alguém pagar um PI esquecido, o webhook estorna. Uma booking `confirmed` não pode ser cancelada: o cancel devolve `409 InvalidBookingStatus`.

### Hold configurável

- O hold vem de `Bookings:HoldMinutes` (`BookingSettings`, padrão 10). O mesmo valor define o `expires_at` da booking e o TTL do lock no Redis.
- A API não sobe com menos de 2 minutos, porque o checkout e o Pix exigem pelo menos 1 min de hold. Em dev, com 2, dá para testar a expiração sem esperar 10 min.

## Decisões

### PaymentIntent, com cartão e Pix

- O **PaymentIntent** deixa a API controlar o prazo e o valor. O front usa o Payment Element do Stripe, que mostra cartão e Pix.
- A **Checkout Session** (página hospedada pelo Stripe) foi descartada, porque o prazo mínimo dela é de 30 min e o hold é de 10.
- No **Pix**, o QR code vence junto com o hold: `payment_method_options.pix.expires_at` recebe o `expires_at` da booking. O Stripe exige pelo menos 60 s, por isso o `409 HoldTooShort`. Um Pix vencido chega como `payment_intent.payment_failed`.
- A API usa o `expires_at`, e não o `expires_after_seconds`, por causa da idempotência. O Stripe recusa uma idempotency key repetida com parâmetros diferentes, e o "tempo que falta" muda a cada retry. O `expires_at` é fixo.

### Pagamento atrasado: vende se o ticket ainda está com a booking

O hold **não ganha tolerância**. Quando ele acaba, o ticket já conta como livre e qualquer pessoa pode reservá-lo. Mas a marca da booking no ticket (`tickets.booking_id`) só sai em dois casos: quando alguém reserva por cima, ou quando a booking é marcada `expired`.

O webhook pode chegar depois do `expires_at`. Por exemplo: a Ana confirma o cartão às 10:09:59 e o 3D Secure só termina às 10:11. Nesse caso, a API olha o estado do ticket naquele instante:

| Situação no webhook | O que acontece |
|---|---|
| Os tickets ainda têm `booking_id` = booking e `status = reserved` (ninguém pegou) | Vende para quem pagou |
| Algum ticket foi reservado por outra pessoa, ou a booking foi cancelada/expirada | Estorna, e o payment vira `refunded` |

Alternativas descartadas:

| | Hold | Atrasado, assento livre | Atrasado, assento tomado |
|---|---|---|---|
| **Escolhida** | 10 min | vende | estorna |
| Estrita | 10 min | estorna | estorna |
| Tolerância (+10 min esperando o webhook) | até 20 min | vende | não acontece (o assento fica preso) |

- A **estrita** estorna à toa quando ninguém quis o assento.
- A **tolerância** deixa um assento preso até 20 min por alguém que pode ter desistido. Na abertura de vendas, isso significa menos assentos girando.
- A escolhida segue a regra do projeto: **quem decide é o PostgreSQL**, com um update condicional, e não o relógio.

### Cancelar o PI antes de soltar os tickets

- Se a API soltasse os tickets primeiro, o user ainda conseguiria pagar o PI de uma booking morta, e o webhook teria que estornar.
- Cancelando o PI primeiro, o Stripe recusa o pagamento. Se o PI já foi pago, o cancel para (`409 PaymentInProgress`) e o webhook decide.
- A expiração em lote do `/me` é a exceção: ela não chama o Stripe, para que listar as compras não faça várias chamadas HTTP. O estorno do webhook cobre esse caso.

### Preço mínimo do ticket

- O Stripe cobra no mínimo **R$ 0,50** em BRL (cartão e Pix). Por isso o ticket tem preço mínimo de **R$ 1,00**.
- O valor fica no appsettings (`Tickets:MinPrice`), para mudar sem deploy de código. A API não sobe com um mínimo abaixo de R$ 0,50.
- A regra vale no preço do lote (`POST /api/events/{id}/tickets`). Abaixo do mínimo, a API devolve `400 InvalidParameters` com o campo `price`.
- Lotes gravados antes da regra não mudam. Por isso o checkout também recusa uma booking com total abaixo de R$ 0,50.
- Não existe ingresso grátis: todo ingresso tem valor.

## Como o webhook chega

O webhook é o Stripe chamando a API: quando um PaymentIntent muda de estado, os servidores do Stripe fazem um `POST /api/payments/stripe/webhook` com o evento em JSON.

- **A rota é anônima**, porque o Stripe não tem cookie.
  - Para ninguém forjar um "pi_123 foi pago", o Stripe assina cada chamada com o **`WebhookSecret`** (`whsec_...`): é um HMAC do body, enviado no header `Stripe-Signature`.
  - A API recalcula a assinatura e recusa com `400` se não bater.
- **Em dev, o Stripe não alcança o `localhost`.** A Stripe CLI abre uma conexão de saída e repassa os eventos da conta de teste:
  ```bash
  stripe login
  stripe listen --events payment_intent.succeeded,payment_intent.payment_failed,payment_intent.canceled \
    --forward-to localhost:5158/api/payments/stripe/webhook
  ```
  - O `listen` mostra o `whsec_` que vai no `appsettings.json`. É o mesmo a cada `listen` no mesmo computador, e `stripe listen --print-secret` mostra de novo.
  - A CLI exige `--events` (ou `--all-snapshot`).
- **A versão da API no evento** é a da conta (ou da CLI), que pode ser mais nova que a fixada no Stripe.net. Por isso o `ParseWebhook` usa `throwOnApiVersionMismatch: false` e só lê campos do PaymentIntent que toda versão tem.
- **Em produção**, o endpoint é cadastrado no Dashboard (Developers → Webhooks):
  - com a URL pública;
  - com os eventos `payment_intent.succeeded`, `payment_intent.payment_failed` e `payment_intent.canceled` (categoria Payment Intent, não Billing);
  - esse endpoint tem um `whsec_` próprio, diferente do da CLI.
- O Stripe entrega **pelo menos uma vez** e às vezes fora de ordem, então o mesmo evento pode chegar duas vezes. Os updates condicionais cobrem isso.

## Configuração

As chaves estão no `appsettings.json.template`. A API não sobe sem as três chaves do Stripe com os prefixos `pk_`, `sk_` e `whsec_`, com um `MinPrice` abaixo de 0,50 ou com um `HoldMinutes` abaixo de 2.

```json
"Tickets": { "MinPrice": 1.00 },
"Bookings": { "HoldMinutes": 10 },
"Stripe": {
  "PublishableKey": "pk_test_...",
  "SecretKey": "sk_test_...",
  "WebhookSecret": "whsec_..."
}
```

## Erros

| Código | Status | Quando |
|---|---|---|
| `BookingBelowMinimumCharge` (8000) | 409 | O total da booking fica abaixo de R$ 0,50 |
| `HoldTooShort` (8001) | 409 | Faltam menos de 60 s de hold no checkout |
| `InvalidWebhookSignature` (8002) | 400 | A assinatura do webhook não bate |
| `PaymentProviderUnavailable` (8003) | 502 | O Stripe está fora, no checkout, no cancel ou no estorno do webhook |
| `PaymentInProgress` (8004) | 409 | O cancel encontra o PI já pago |

## Métricas

`ticketing.payments.created`, `ticketing.payments.succeeded`, `ticketing.payments.failed`, `ticketing.payments.cancelled` e `ticketing.payments.refunded_late`. Veja [`observabilidade.md`](observabilidade.md).

## Testes

- **`PaymentServiceTests`**, com o provider mockado: checkout, idempotência, webhook aprovado, recusa, cancel, estorno, estorno com o Stripe fora e entrega repetida.
- **`BookingServiceTests`:** cancel e expiração com o PI pendente, já pago e com o Stripe fora.
- **`StripePaymentProviderTests`:** a assinatura do webhook, gerada no teste a partir do secret. Também o cancel com o `IStripeClient` mockado, incluindo o `unexpected_state`.
- **`PaymentsControllerTests`** e **`BookingsControllerTests`:** o mapeamento dos erros.
- **`BookingConcurrencyTests`**, num PostgreSQL de verdade (Testcontainers) com um `FakePaymentProvider` que guarda estado:
  - venda pelo webhook e webhook repetido;
  - 5 checkouts juntos geram 1 payment só;
  - webhook e cancel da mesma booking ao mesmo tempo;
  - cancel e expiração cancelando o PI;
  - pagamento atrasado com o assento livre (vende) e com o assento tomado (estorna uma vez só).
- **`PaymentSchemaTests`:** os índices de `payments` no PostgreSQL.

## Testar sem front

- **Postman:**
  - a pasta 6 cobre o caminho feliz;
  - a pasta 7 cobre o caminho triste, um cenário por subpasta, cada um com a sua booking e o seu PI;
  - rode as pastas 4 e 5 antes, para ter o evento.
- O `pi_...` é o começo do `clientSecret`, antes de `_secret_`. As requests de checkout o salvam numa variável.
- **Comandos da Stripe CLI:**
  - **Cartão aprovado:** `stripe payment_intents confirm pi_... --payment-method pm_card_visa --return-url https://example.com`
  - **Cartão recusado:** o mesmo comando com `--payment-method pm_card_chargeDeclined`
  - **Estado do PI:** `stripe payment_intents retrieve pi_...`
  - **Estorno:** `stripe refunds list --payment-intent pi_...`
  - **Reenviar um evento** (testar a idempotência): `stripe events resend evt_...`
- **Expiração:** ponha `"Bookings": { "HoldMinutes": 2 }` no `appsettings.json` e espere 2 min.
- O `stripe listen` às vezes entrega o webhook com alguns segundos de atraso. Se a booking ainda estiver `pending` logo depois de pagar, espere e consulte de novo.
- **Pix:**
  - O PI devolve um link de instruções do Stripe (`next_action.pix_display_qr_code.hosted_instructions_url`).
  - Em teste, a página tem o botão **"Simulate scan"**, para autorizar ou expirar. O CPF de teste é `000.000.000-00`.
  - O Pix precisa estar ativo no Dashboard (Settings → Payment methods).

## Pendências

- [ ] **Reembolso de evento cancelado** (um evento `published` com vendas que é cancelado). Usa o `IPaymentProvider.RefundAsync`.
- [ ] **Rota de ingresso do user** (`GET /api/tickets/me`, com o código do QR).
- [ ] **Consumer de hold-expiry** no RabbitMQ, cancelando os PIs das bookings vencidas.
