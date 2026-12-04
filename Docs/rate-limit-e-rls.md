# Rate limit por user e RLS

Duas proteções da API que não dependem da regra de negócio: um limite de requests por user nas rotas sensíveis e o row-level security (RLS) do PostgreSQL nas tabelas privadas de quem está logado.

## Rate limit por user

O limite por IP fica no load balancer, e a API não o implementa. Na API existe um segundo limite, por user, só nas rotas sensíveis: a reserva e a entrada na fila virtual (ver [`fila-virtual.md`](fila-virtual.md)). O poll da posição na fila não tem limite por user, e fica só com o limite por IP.

| Política | Rota | Padrão | Config |
|---|---|---|---|
| `reserve` | `POST /api/bookings` | 5 por minuto | `RateLimiting:Reserve:PermitLimit` e `WindowSeconds` |
| `join-queue` | `POST /api/waiting-queue` | 10 por minuto | `RateLimiting:JoinQueue:PermitLimit` e `WindowSeconds` |

- **Resposta:** passou do limite, a API responde `429 TooManyRequests` com o header `Retry-After` (segundos até a próxima janela). O request não chega à action: não lê o body e não toca no banco.
- **Onde roda:** o atributo `[UserRateLimit(RateLimitPolicies.Reserve)]` (`Controllers/Filters/UserRateLimitAttribute.cs`) é um *resource filter*. Ele roda depois da autorização, então já sabe quem é o user, e antes do model binding. Um request com o body inválido também conta.
- **Algoritmo:** janela fixa no Redis, sem script. A chave é `rate-limit:{policy}:{userId}:{janela}`, onde a janela é o número de janelas desde a época Unix. Cada request faz `INCR` e `EXPIRE` num batch do StackExchange.Redis (um round trip). O `INCR` é atômico, então duas instâncias contando juntas não perdem request. A chave muda a cada janela, e o TTL só limpa as chaves antigas.
- **Por que no Redis:** com N instâncias da API, um contador em memória deixaria passar N vezes o limite. No Redis, todas as instâncias contam no mesmo lugar.
- **Janela fixa e não deslizante:** um user pode fazer até 2× o limite na virada da janela (5 no fim de uma e 5 no começo da outra). Para barrar abuso por user isso basta, e cada request custa só um `INCR`.
- **Fail-open:** com o Redis fora do ar, o request passa, a API loga um warning e conta `ticketing.rate_limit.unavailable`. É o mesmo comportamento do ticket lock: o Redis protege, mas não é obrigatório.
- **Métricas:** `ticketing.rate_limit.rejected` (tag `policy`) e `ticketing.rate_limit.unavailable`.

## RLS em `bookings`, `booking_items` e `payments`

Só as tabelas com dados privados de quem está logado têm RLS. Eventos, locais, tickets e o mapa de assentos são públicos e ficam sem RLS. `users` e `user_sessions` também ficam de fora, porque o login, o register e a validação do cookie leem essas tabelas antes de existir um user logado.

O RLS não substitui a checagem do service (`CurrentUser.CanManage`, que devolve `404 BookingNotFound` para a booking de outra pessoa). Ele é uma segunda barreira: uma query que esquecer o filtro por user não devolve a booking de outra pessoa.

### Quem vê o quê

| Quem | `bookings` | `booking_items`, `payments` |
|---|---|---|
| User logado | só as dele | só as das bookings dele |
| Admin | todas | todas |
| Webhook do Stripe (sistema) | todas | todas |
| Anônimo | nenhuma | nenhuma |

As policies valem para leitura e escrita (`USING` e `WITH CHECK`). Um user não cria booking com o `user_id` de outra pessoa (erro `42501`) e não altera a booking de outra pessoa (o `UPDATE` altera 0 linhas). `booking_items` e `payments` seguem a booking: a policy delas é um `EXISTS` em `bookings`, e esse subselect já passa pelo RLS de `bookings`.

As checagens de FK e os índices únicos não passam pelo RLS. As corridas continuam dando `409` como antes, por exemplo duas checkouts que batem no `ix_payments_booking_id_active`.

### Como a API aplica

O user do banco no docker-compose (`ticketing`) é superuser, e no Neon é o dono das tabelas. Os dois ignoram o RLS, mesmo com `FORCE`. Por isso:

1. A migration `EnableRowLevelSecurity` cria o role `ticketing_app` (`NOLOGIN`, sem senha), dá a ele `SELECT/INSERT/UPDATE/DELETE` nas tabelas (e nas que vierem depois, por `ALTER DEFAULT PRIVILEGES`) e cria as policies.
2. A cada conexão aberta, o `RowLevelSecurityInterceptor` (`Data/Security/`) roda um só comando: `set_config('role', 'ticketing_app')` (o mesmo que `SET ROLE`) e as variáveis `app.user_id`, `app.is_admin` e `app.system`. As policies leem essas variáveis pelas funções `app_user_id()`, `app_is_admin()` e `app_is_system()`. Sem valor, ninguém vê nada.
3. O middleware `UseRowLevelSecurity()`, logo depois do `UseAuthentication()`, passa o user logado para o `DbAccessContext` do request. Uma sessão revogada já chega anônima.
4. O webhook do Stripe é anônimo e mexe na booking de qualquer user. O `PaymentService` chama `DbAccessContext.AsSystem()` **só depois** de validar a assinatura do Stripe. Um payload sem assinatura válida não ganha o bypass.

As migrations (`dotnet ef database update`) continuam com o dono: o interceptor não é registrado em design time (`EF.IsDesignTime`). Os testes que usam `PostgresFixture.CreateContext()` também conectam como dono, e `CreateContext(access)` roda como a API (ver `RowLevelSecurityTests`).

### Custos e limites

- **Um round trip a mais por conexão aberta.** Fora de transação, o EF abre e fecha a conexão a cada comando, então cada query paga o `set_config`. Medir no teste de carga (k6).
- **Pool de conexões:** o interceptor grava as quatro variáveis a cada abertura, então nada de um request sobra para o próximo na mesma conexão do pool.
- **PgBouncer:** as variáveis são de sessão. Com PgBouncer em *transaction pooling*, a sessão do servidor muda entre transações, e o contexto teria que ir com `set_config(..., true)` (local) no início de cada transação.
- **Tabela nova com dados privados de user:** ganha `ENABLE ROW LEVEL SECURITY` e uma policy na própria migration.
