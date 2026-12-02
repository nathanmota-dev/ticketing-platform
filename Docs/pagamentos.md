# Pagamentos com Stripe (proposta)

> O pagamento é pelo Stripe em modo de teste, dividido em **3 PRs**. O **PR 1** (tabela `payments` e preço mínimo do ticket) e o **PR 2** (checkout, webhook `succeeded` e idempotência) estão feitos. O PR 3 (caminho triste) está descrito aqui para ser implementado depois.

## Resumo

- A API cria um **PaymentIntent** no Stripe, e o front paga direto no Stripe (Stripe.js, com o `clientSecret`). O cartão **nunca passa pela API**.
- O PaymentIntent aceita **cartão e Pix**. A conta Stripe é do Brasil e a moeda é BRL. Boleto fica de fora.
- Quem confirma a compra é o **webhook** do Stripe, não a resposta do checkout. No Pix isso é obrigatório: o pagamento acontece no app do banco, minutos depois.
- A tabela **`payments`** guarda cada tentativa de pagamento de uma booking. O schema está em [`eventos-e-reservas.md`](eventos-e-reservas.md#payments).
- O ticket tem **preço mínimo** (`Tickets:MinPrice`, padrão R$ 1,00), para toda booking passar do mínimo de cobrança do Stripe.

## Fluxo de compra

```mermaid
sequenceDiagram
    participant C as Client
    participant A as API
    participant DB as PostgreSQL
    participant S as Stripe

    C->>A: POST /api/bookings { ticketIds }
    A->>DB: booking pending, tickets reserved (10 min)
    A-->>C: 201 booking pending

    C->>A: POST /api/bookings/{id}/checkout
    A->>DB: payment pending (no máximo 1 ativo por booking)
    A->>S: cria PaymentIntent (idempotency key = payment.id)
    S-->>A: pi_... + client_secret
    A-->>C: 200 { clientSecret, publishableKey, amount, expiresAt }

    C->>S: paga com Stripe.js (cartão ou Pix)
    S->>A: webhook payment_intent.succeeded (assinado)
    A->>DB: payment succeeded, tickets sold, booking confirmed (1 transação)
    A-->>S: 200

    C->>A: GET /api/bookings/{id} (até ver confirmed)
```

- O `userId` continua vindo da sessão (cookie), nunca do body.
- O front consulta a booking até ver `confirmed`. Depois, o SSE avisa sem o front precisar perguntar (fora destes PRs).

## Decisões

### PaymentIntent, com cartão e Pix

- O **PaymentIntent** deixa a API controlar o prazo e o valor, e o front usa o Payment Element do Stripe, que mostra cartão e Pix.
- A **Checkout Session** (página hospedada pelo Stripe) foi descartada: o prazo mínimo dela é de 30 min, e o hold é de 10.
- No **Pix**, o QR code vence junto com o hold: `payment_method_options.pix.expires_at` recebe o `expires_at` da booking. O Stripe exige pelo menos 60 s, então o checkout recusa quando falta menos de 1 min (`409 HoldTooShort`). Pix vencido chega como `payment_intent.payment_failed`.
- O `expires_at` é usado em vez do `expires_after_seconds` por causa da idempotência: o Stripe recusa uma idempotency key repetida com parâmetros diferentes, e o "tempo que falta" muda a cada retry. O `expires_at` é fixo.

### Pagamento atrasado: vende se o ticket ainda está com a booking

O hold é de 10 min e **não ganha tolerância**. Às 10:10 o ticket já conta como livre e qualquer pessoa pode reservá-lo. Mas a marca da booking (`tickets.booking_id`) só sai quando alguém reserva por cima ou quando a booking é marcada `expired`.

Quando o webhook de um pagamento chega depois do `expires_at` (por exemplo, a Ana confirmou o cartão aos 10:09:59 e o 3D Secure terminou aos 10:11), a API olha o estado do ticket naquele instante:

| Situação no webhook | O que acontece |
|---|---|
| Os tickets ainda têm `booking_id` = booking e `status = reserved` (ninguém pegou) | vende para quem pagou |
| Algum ticket foi reservado por outra pessoa, ou a booking foi cancelada/expirada | estorna, e o payment vira `refunded` |

Alternativas descartadas:

| | Hold | Atrasado, assento livre | Atrasado, assento tomado |
|---|---|---|---|
| **Escolhida** | 10 min | vende | estorna |
| Estrita | 10 min | estorna | estorna |
| Tolerância (+10 min esperando o webhook) | até 20 min | vende | não acontece (o assento fica preso) |

- A **estrita** estorna à toa quando ninguém quis o assento.
- A **tolerância** deixa um assento preso até 20 min por alguém que pode ter desistido. Na abertura de vendas, isso significa menos assentos girando.
- A escolhida segue a regra do projeto: **quem decide é o PostgreSQL**, com um update condicional, e não o relógio.

### Preço mínimo do ticket

- O Stripe cobra no mínimo **R$ 0,50** em BRL (cartão e Pix). O ticket passa a ter preço mínimo **R$ 1,00**.
- O valor fica no appsettings (`Tickets:MinPrice`), para mudar sem deploy de código. A API não sobe com um mínimo abaixo de R$ 0,50.
- A regra fica no preço do lote (`POST /api/events/{id}/tickets`). Abaixo do mínimo, devolve `400 InvalidParameters` com o campo `price`. Como todo ticket custa pelo menos o mínimo, toda booking passa do mínimo do Stripe.
- Lotes gravados antes da regra não mudam. Por isso o checkout (PR 2) também recusa booking com total abaixo de R$ 0,50.
- Ingresso grátis não existe: ingresso tem que ter valor.

### Provider desacoplado

O Stripe fica atrás de uma interface, para outro provider (Mercado Pago, Pagar.me...) ser só mais uma implementação:

```
BookingsController / PaymentsController
        │
PaymentService (IPaymentService)   regras: checkout, webhook, payments, tickets, booking
        │  recebe IPaymentProvider por injeção
IPaymentProvider                   contrato neutro (Services/Payments/IPaymentProvider.cs)
        │
StripePaymentProvider              a única classe que conhece o Stripe.net
```

- **`IPaymentProvider`**: `CreateChargeAsync`, `GetChargeAsync`, `RefundAsync`, `ParseWebhook`, mais `Name` e `PublicKey`.
- **Tipos neutros** (`PaymentProviderTypes.cs`): `CreateChargeInput`, `Charge`, `RefundInput`, `Refund`, `PaymentEvent` (com `PaymentEventType` `Succeeded | Failed | Cancelled | Unknown`). Valores em reais (`decimal`); a conversão para centavos é do provider.
- Erro de rede, timeout, 429, 409 (mesma idempotency key ainda em andamento) e 5xx viram `PaymentProviderException`, que o checkout devolve como `502 PaymentProviderUnavailable`. Um 4xx é bug e vira `500`.
- Para trocar de provider: implementar `IPaymentProvider` e trocar o registro no `Program.cs`. A rota do webhook é por provider (`/api/payments/stripe/webhook`), porque cada um assina de um jeito.

### Três PRs

| PR | Escopo |
|---|---|
| **1 (feito)** | Tabela `payments`, preço mínimo configurável, docs |
| **2 (feito)** | Checkout, webhook `succeeded` e idempotência |
| **3: caminho triste** | Recusa, cancel e expiração cancelando o PI, estorno do pagamento atrasado |

**Ficam fora destes PRs:** a rota de ingresso do user (`GET /api/tickets/me`, com o código do QR) e o RabbitMQ (SSE de assentos e o consumer de hold-expiry). Entram depois.

## Como o webhook chega

O webhook é o Stripe chamando a API: quando um PaymentIntent muda de estado, os servidores do Stripe fazem um `POST /api/payments/stripe/webhook` com o evento em JSON.

- A rota é **anônima** (o Stripe não tem cookie). Para ninguém forjar um "pi_123 foi pago", o Stripe assina cada chamada com o **`WebhookSecret`** (`whsec_...`, um HMAC do body no header `Stripe-Signature`). A API recalcula a assinatura e recusa com `400` se não bater.
- **Em dev**, o Stripe não alcança o `localhost`. A Stripe CLI abre uma conexão de saída e repassa os eventos da conta de teste:
  ```bash
  stripe login
  stripe listen --events payment_intent.succeeded,payment_intent.payment_failed,payment_intent.canceled \
    --forward-to localhost:5158/api/payments/stripe/webhook
  ```
  O `listen` mostra o `whsec_` que vai no `appsettings.json` (é o mesmo a cada `listen` no mesmo computador; `stripe listen --print-secret` mostra de novo). A CLI exige `--events` (ou `--all-snapshot`).
- A versão da API do evento é a da conta (ou da CLI), que pode ser mais nova que a fixada no Stripe.net. O `ParseWebhook` usa `throwOnApiVersionMismatch: false` e só lê campos do PaymentIntent que toda versão tem.
- **Em produção**, o endpoint é cadastrado no Dashboard (Developers → Webhooks) com a URL pública e os eventos `payment_intent.succeeded`, `payment_intent.payment_failed` e `payment_intent.canceled` (categoria Payment Intent, não Billing). Esse endpoint tem um `whsec_` próprio, diferente do da CLI.
- O Stripe entrega **pelo menos uma vez** e às vezes fora de ordem. O mesmo evento pode chegar duas vezes.

Config (no `appsettings.json.template`; a API não sobe sem as três chaves com os prefixos `pk_`, `sk_` e `whsec_`):

```json
"Tickets": { "MinPrice": 1.00 },
"Stripe": {
  "PublishableKey": "pk_test_...",
  "SecretKey": "sk_test_...",
  "WebhookSecret": "whsec_..."
}
```

## PR 1: modelagem (feito)

- Tabela `payments` (`Models/Payment.cs`, `PaymentStatus`), migration `CreatePayments`. Colunas, status e índices em [`eventos-e-reservas.md`](eventos-e-reservas.md#payments).
- Índice único parcial `ix_payments_booking_id_active` (`booking_id WHERE status IN ('Pending', 'Succeeded')`): dois checkouts da mesma booking ao mesmo tempo não criam dois payments ativos.
- Índice único em `provider_payment_id`: o webhook acha o payment pelo `pi_...`.
- Preço mínimo do lote (`TicketSettings`, `Tickets:MinPrice`).
- O `bookings.payment_reference` continua, porque o `confirm` fake ainda o usa. Sai no PR 2.
- Testes: `PaymentSchemaTests` (os índices num PostgreSQL de verdade) e `TicketDtosValidationTests` (o preço mínimo).

## PR 2: caminho feliz (feito)

**Infra**
- Pacote `Stripe.net`. `StripeSettings` (`PublishableKey`, `SecretKey`, `WebhookSecret`), validado na subida.
- `IPaymentProvider` + `StripePaymentProvider` (ver **Provider desacoplado**). O `FakePaymentService` e o `PaymentDetails` saíram.
- `IPaymentRepository` / `PaymentRepository`. Toda escrita roda na hora e é condicional ao estado atual.
- `BookingHolds`: o que o `BookingService` e o `PaymentService` dividem (quem vê a booking, a expiração preguiçosa, soltar os tickets e o lock do Redis).

**Checkout** (`POST /api/bookings/{id}/checkout`, dono da booking e admin, no lugar do `confirm`)
- Valida como o `confirm` fazia: booking do user (`404 BookingNotFound`), não vencida (`409 BookingExpired`), `pending` (`409 InvalidBookingStatus`), evento `published` (`409 InvalidEventStatus`). Recusa total abaixo de R$ 0,50 (`409 BookingBelowMinimumCharge`) e hold com menos de 60 s (`409 HoldTooShort`).
- **Idempotente:** se já existe payment `pending`, busca o PI no Stripe e devolve o mesmo `clientSecret`. Se dois checkouts correm juntos, o segundo esbarra no índice parcial, relê o payment existente e devolve o mesmo.
- Ordem: grava o payment `pending` (sem `provider_payment_id`, commit antes de chamar o Stripe), cria o PI com `idempotencyKey = payment.id`, `amount` em centavos, `currency = brl`, `allowed_payment_method_types = [card, pix]`, Pix com `expires_at` = fim do hold e `metadata { bookingId, paymentId }`, e grava o `pi_...` com um update condicional (`WHERE provider_payment_id IS NULL`). Se o Stripe falhar no meio (`502 PaymentProviderUnavailable`), o próximo checkout repete a mesma key e recebe o mesmo PI, sem cobrar duas vezes.
- O `client_secret` não é gravado: vem do Stripe a cada checkout.
- Resposta: `{ paymentId, clientSecret, publishableKey, amount, currency, expiresAt }`.

**Webhook** (`POST /api/payments/stripe/webhook`, `[AllowAnonymous]`, `PaymentsController`)
- Lê o body cru e valida a assinatura (`EventUtility.ConstructEvent`). Assinatura inválida: `400 InvalidWebhookSignature`. Evento que a API não trata: `200` e nada muda.
- `payment_intent.succeeded`:
  1. Acha o payment pelo `pi_...` (ou pelo `metadata.paymentId`, se o webhook chegar antes do `pi_` ser gravado) e confere `amount` e `currency`. Payment desconhecido ou valor diferente: loga e devolve `200`, sem mudar nada.
  2. Numa transação: payment `pending → succeeded` com update condicional. Se não estava `pending`, é entrega repetida: `200` sem fazer nada.
  3. `UPDATE tickets SET status = 'sold', reserved_until = NULL WHERE booking_id = @bookingId AND status = 'reserved'`. Não olha o `reserved_until`: o pagamento atrasado vende se ninguém pegou os tickets.
  4. Booking `confirmed` e `confirmed_at`. Commit.
  5. Solta o lock do Redis.
- Se no passo 3 as linhas não baterem com os itens da booking, a transação volta, o payment continua `pending` e a API loga um warning. O estorno entra no PR 3. A venda duplicada continua impossível (o update condicional barra).
- Um cancel ao mesmo tempo que o webhook esbarra no `xmin` da booking: o webhook recebe `409`, o Stripe reenvia e o reprocessamento não vende (os tickets já voltaram).
- **Idempotência por estado:** toda mudança é condicional ao status atual, então reprocessar um evento não muda nada. Sem tabela de eventos processados.

**Limpeza**
- Saíram `POST /api/bookings/{id}/confirm`, `ConfirmBookingRequest`/`PaymentDetailsRequest`, `bookings.payment_reference` (migration `RemoveBookingPaymentReference`) e o `402 PaymentDeclined`.
- Error codes novos na faixa `8xxx` (`BookingBelowMinimumCharge`, `HoldTooShort`, `InvalidWebhookSignature`, `PaymentProviderUnavailable`). Métricas `ticketing.payments.created` e `ticketing.payments.succeeded` (sai `ticketing.bookings.payment_declined`).
- Testes: `PaymentServiceTests` (provider mockado), `StripePaymentProviderTests` (assinatura gerada no teste a partir do secret), `PaymentsControllerTests`, e em `BookingConcurrencyTests` (PostgreSQL de verdade, `FakePaymentProvider`): venda pelo webhook, webhook repetido, 5 checkouts juntos com 1 payment só, pagamento atrasado com o assento livre (vende) e tomado (não vende).

## PR 3: caminho triste (a implementar)

- **Recusa:** `payment_intent.payment_failed` grava o `last_error`. O payment continua `pending`: o PI volta a `requires_payment_method` e o user tenta de novo com o mesmo PI. No Pix, `payment_failed` significa QR vencido.
- **Cancel** de booking com payment `pending`: cancela o PI no Stripe **antes** de cancelar a booking. Se o Stripe disser que o PI já foi pago, o cancel devolve `409 PaymentInProgress` e o webhook confirma a booking. Payment vira `cancelled`.
- **Expiração preguiçosa** (`ExpireIfDueAsync`): cancela o PI no Stripe em best effort, fora da transação, e o payment vira `cancelled`. A expiração em lote do `GET /api/bookings/me` não chama o Stripe; se alguém pagar um PI esquecido, o webhook estorna.
- **`payment_intent.canceled`:** payment `pending → cancelled`, se ainda não estiver.
- **Pagamento atrasado com ticket tomado:** no webhook `succeeded`, quando os tickets não batem, faz o estorno (`refund` com `idempotencyKey = refund-{paymentId}`) e marca o payment `refunded`. O `IPaymentService` ganha `CancelIntentAsync` e `RefundAsync`.
- Métricas: `payment.refunded_late`, `payment.cancelled`.
- Testes de concorrência (Testcontainers): webhook × cancel da mesma booking, webhook atrasado com o assento tomado por outro user (estorno) e com o assento livre (vende).

## Testar sem front

- Reserve e faça o checkout (Postman, pasta 6). O `pi_...` é o começo do `clientSecret` (antes de `_secret_`).
- **Cartão aprovado:** `stripe payment_intents confirm pi_... --payment-method pm_card_visa`.
- **Cartão recusado:** `--payment-method pm_card_chargeDeclined`.
- **Reenviar um evento** (testar a idempotência): `stripe events resend evt_...`.
- **Pix:** o PI devolve um link de instruções do Stripe (`next_action.pix_display_qr_code.hosted_instructions_url`). Em teste, a página tem o botão **"Simulate scan"**, para autorizar ou expirar. CPF de teste: `000.000.000-00`.
- Pix precisa estar ativo no Dashboard (Settings → Payment methods).

## Pendências

- [ ] **Reembolso de evento cancelado** (evento `published` com vendas que é cancelado). Usa o `RefundAsync` do PR 3.
- [ ] **Rota de ingresso do user** (`GET /api/tickets/me`, código do QR).
- [ ] **Consumer de hold-expiry** no RabbitMQ cancelando os PIs das bookings vencidas.
