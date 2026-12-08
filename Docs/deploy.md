# Deploy e feature flags (proposta)

## Resumo

- O projeto é de portfólio. O deploy que fica no ar é o mais barato possível, só para quem visita o portfólio conseguir usar a API pelo front (que fica em outro repo).
- A arquitetura completa do [README](../README.md#architecture) continua no código. O que muda entre os ambientes são **feature flags** lidas na subida da API.
- Há **um só IaC (Terraform)** com dois perfis: `demo.tfvars` (o deploy que fica no ar) e `scale.tfvars` (a arquitetura completa, de exemplo ou para subir por algumas horas e rodar o teste de carga).
- Em desenvolvimento nada muda: tudo roda no Docker Compose, e os testes de concorrência usam Testcontainers.

## Perfis

| Peça | `demo` (fica no ar) | `scale` (exemplo / teste de carga) |
|---|---|---|
| API | Heroku, 1 dyno Basic | Heroku, N dynos Standard |
| PostgreSQL | Neon (free tier) | Heroku Postgres Standard com follower (réplica de leitura) |
| Redis | Upstash (free tier) | Heroku Key-Value Store |
| RabbitMQ | nenhum | CloudAMQP |
| Borda (CDN, TLS, rate limit por IP) | nenhuma: direto no router do Heroku | Cloudflare free na frente do Heroku ([`borda.md`](borda.md)) |
| Flags | todas desligadas | todas ligadas |

Custo do `demo`: só o dyno, ~US$ 7/mês, pagos com os créditos do Heroku. Os créditos também cobrem outros projetos de portfólio com o mesmo setup.

## Feature flags

Booleanos no config (`Features:*`, classe `FeatureSettings`), lidos no `Program.cs` na subida da API para escolher o que registrar na DI. Flag ausente é flag desligada, e o `appsettings.json.template` traz todas desligadas, como no `demo`. Não usamos biblioteca de feature flag, porque nada muda em tempo de execução. É o mesmo padrão do `IPaymentProvider`: a regra de negócio só vê a interface.

| Flag | Ligada | Desligada |
|---|---|---|
| `Features:Cache` | `CachedEventService`, um decorator do `IEventService`, guarda no Redis os detalhes e a listagem pública de eventos (ver [`eventos-e-reservas.md`](eventos-e-reservas.md#cache-de-eventos)). TTLs em `EventCache:*` | O `EventService` lê direto do banco |
| `Features:RabbitMq` | O publisher de mudança de assento usa a exchange *fanout* `seat-changes` do RabbitMQ (uma fila por instância, ver [`assentos-em-tempo-real.md`](assentos-em-tempo-real.md)). O reserve agenda a expiração do hold numa fila com TTL, e o consumer de `hold-expiry` expira as bookings vencidas pela dead-letter exchange e anuncia os assentos (ver [`expiracao-do-hold.md`](expiracao-do-hold.md)). Conexão na seção `RabbitMq` | O publisher fica em memória e entrega direto ao SSE da mesma instância, o que basta com uma instância só. A expiração do hold fica só lazy (a que já existe) |
| `Features:WaitingQueue` | A reserva exige o passe da fila virtual no Redis: no máximo `WaitingQueue:MaxActiveBuyers` compradores ao mesmo tempo, e os outros esperam na fila (ver [`fila-virtual.md`](fila-virtual.md)) | Todo mundo é admitido, e a reserva não passa pela fila |

### Sem RabbitMQ

- **Assentos em tempo real:** o fanout só serve para avisar as outras instâncias. Com um dyno, o publisher em memória (`InMemorySeatChangePublisher`) entrega a mudança ao SSE da mesma instância. A interface (`ISeatChangePublisher`) tem as duas implementações, e o `AddSeatChanges` escolhe pela flag.
- **Expiração do hold:** a expiração lazy continua valendo. Quando alguém lê ou altera uma booking vencida, ela é marcada como `expired` e o PaymentIntent pendente dela é cancelado. Os tickets voltam a ficar livres do mesmo jeito, porque o update condicional da reserva considera vencido o hold expirado. O consumer de `hold-expiry` só adianta a mudança de status no banco e o aviso por SSE.

### Sem a waiting queue

A fila só protege o PostgreSQL quando o número de compradores simultâneos passa do N. Num deploy de portfólio isso não acontece, então ela pode ficar desligada. Ligada, ela é **fail-open** como o ticket lock: com o Redis fora do ar, a compra segue para o banco, que continua decidindo pelo update condicional.

Com as três flags desligadas, o Redis no `demo` atende só o ticket lock e o rate limit por user, os dois fail-open.

### A borda não tem flag

O cache do CDN depende do `Cache-Control: public, max-age=0, s-maxage=N` que a API manda nas leituras públicas (filtro `[EdgeCache]`). Sem CDN na frente, como no `demo`, ninguém usa esse header: o router do Heroku não cacheia, e o navegador vê `max-age=0`. Por isso ele vai sempre, sem flag (ver [`borda.md`](borda.md#cache)).

### SSE no Heroku

O router do Heroku corta uma resposta que não manda bytes por 55 s. O stream de assentos manda um `heartbeat` a cada 15 s sem mudança, então a conexão fica aberta. Cada client SSE segura uma conexão do dyno enquanto o mapa está aberto.

## Deploy automático

Todo push na `main` (merge de PR incluso) roda o CI e, com os testes e o Terraform verdes, o job `deploy` do [`ci.yml`](../.github/workflows/ci.yml):

1. Lê as `Database__*` das config vars do app no Heroku e aplica as migrations pendentes no banco de produção. Se falhar, o deploy não acontece.
2. Faz `git push` da `main` para o Heroku, que builda e sobe a release.

PR e outras branches não fazem deploy. Para rodar de novo sem commit, use *Run workflow* na `main`.

Configuração, uma vez só (cria um token do Heroku e grava no secret `HEROKU_API_KEY` do repo):

```bash
heroku authorizations:create -s write-protected,identity -d "GitHub Actions" --short | gh secret set HEROKU_API_KEY
```

- **O token precisa dos dois escopos.** O `write-protected` dá acesso ao app e às config vars, e o `identity`, aos dados da conta. Se o `git push` falhar com `Couldn't find that user`, confira os escopos do token.
- **Deixe o *Automatic deploys* do painel do Heroku desligado.** Ele sobe o código por conta própria, sem esperar a migration.
- **A migration roda com o código antigo ainda no ar.** Ela precisa ser compatível com ele: adicionar coluna é seguro; para remover ou renomear, suba antes o código que não usa mais a coluna.
- **As config vars continuam manuais** (`heroku config:set`). Uma variável nova deve ir para o Heroku antes do merge do código que precisa dela.

## Decisões

### Neon, e não Supabase

O free tier do Supabase pausa o projeto depois de cerca de uma semana sem uso, e a demo precisa ficar no ar. O Neon desliga o compute depois de alguns minutos parado, mas acorda sozinho na primeira query. Por enquanto, use a connection string **direta** na API e nas migrations, e não a *pooled* (ver o cuidado do RLS abaixo).

### Um Terraform, dois perfis

Os dois ambientes saem do mesmo código, e só mudam os planos, o número de dynos, o follower e as flags. Isso evita manter dois projetos de IaC que divergem com o tempo.

## Cuidados

- **Os créditos do Heroku têm data de validade:** confira antes de contar com eles por mais de um ano.
- **O health check não consulta o banco.** Um monitor de uptime pingando um endpoint que consulta o banco mantém o Neon sempre acordado e consome as horas do free tier.
- **IP do cliente:** configure `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` no app. O router do Heroku acrescenta o IP do cliente no `X-Forwarded-For`, e sem essa variável a sessão grava o IP do router.
- **Front em outro domínio:** configure `Cors__AllowedOrigins__0` com a origem do front e `Auth__CookieSameSite=None`. Sem os dois, o login funciona mas as chamadas seguintes do front voltam `401` (ver [`autenticacao.md`](autenticacao.md#front-em-outro-site-cors)).
- **Imagem:** o `Dockerfile` da raiz já escuta na `$PORT` do Heroku, se o deploy for por container.
- **Dyno Basic, não Eco.** O Eco dorme depois de 30 min sem tráfego.
- **RLS e a connection string *pooled* do Neon.** A *pooled* passa por um PgBouncer em *transaction pooling*. A API aplica o role `ticketing_app` e o user do request como configurações de sessão (ver [`rate-limit-e-rls.md`](rate-limit-e-rls.md#custos-e-limites)), e com esse PgBouncer a query seguinte pode cair em outra conexão do servidor, sem o role ou com o user de outro request. Até o interceptor aplicar o contexto por transação (`set_config(..., true)`), a API usa a connection string direta. Com 1 dyno, o pool do próprio Npgsql basta.
- **O role `ticketing_app`.** A migration `EnableRowLevelSecurity` cria esse role (`NOLOGIN`) e o concede ao user das migrations. No Neon, o user padrão tem `CREATEROLE` (é membro de `neon_superuser`), então a migration roda sem passo manual. Sem a migration aplicada, a API não abre conexão, porque o role não existe.

## Pendências

- [x] Flag `Features:Cache`, com o cache de eventos.
- [x] Flag `Features:RabbitMq`, com os assentos em tempo real (fanout + SSE).
- [x] Consumer de *hold-expiry* atrás da mesma `Features:RabbitMq` (ver [`expiracao-do-hold.md`](expiracao-do-hold.md)).
- [x] Flag `Features:WaitingQueue`, com a fila virtual.
- [ ] Aplicar o contexto do RLS por transação, para a API poder usar a connection string *pooled* do Neon e o PgBouncer do `scale`.
- [x] Terraform da borda (Cloudflare), validado com `terraform test` e simulado localmente com nginx (ver [`borda.md`](borda.md)).
- [ ] Terraform com os perfis `demo` e `scale` (app, dynos e serviços de dados).
- [ ] Deploy do `demo` no Heroku com Neon e Upstash.
- [ ] Subir o `scale` por algumas horas, rodar o k6 e registrar os números no README.
