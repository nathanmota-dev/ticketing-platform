# Deploy e feature flags (proposta)

## Resumo

- O projeto é de portfólio. O deploy que fica no ar é o mais barato possível, só para quem visita o portfólio conseguir usar a API pelo front (que fica em outro repo).
- A arquitetura completa do [README](../README.md#arquitetura) continua no código. O que muda entre os ambientes são **feature flags** lidas na subida da API.
- Há **um só IaC (Terraform)** com dois perfis: `demo.tfvars` (o deploy que fica no ar) e `scale.tfvars` (a arquitetura completa, de exemplo ou para subir por algumas horas e rodar o teste de carga).
- Em desenvolvimento nada muda: tudo roda no Docker Compose, e os testes de concorrência usam Testcontainers.

## Perfis

| Peça | `demo` (fica no ar) | `scale` (exemplo / teste de carga) |
|---|---|---|
| API | Heroku, 1 dyno Basic | Heroku, N dynos Standard |
| PostgreSQL | Neon (free tier) | Heroku Postgres Standard com follower (réplica de leitura) |
| Redis | Upstash (free tier) | Heroku Key-Value Store |
| RabbitMQ | nenhum | CloudAMQP |
| Flags | todas desligadas | todas ligadas |

Custo do `demo`: só o dyno, ~US$ 7/mês, pagos com os créditos do Heroku. Os créditos também cobrem outros projetos de portfólio com o mesmo setup.

## Feature flags

Booleanos no config (`Features:*`, classe `FeatureSettings`), lidos no `Program.cs` na subida da API para escolher o que registrar na DI. Flag ausente é flag desligada, e o `appsettings.json.template` traz todas desligadas, como no `demo`. Não usamos biblioteca de feature flag, porque nada muda em tempo de execução. É o mesmo padrão do `IPaymentProvider`: a regra de negócio só vê a interface.

| Flag | Ligada | Desligada |
|---|---|---|
| `Features:Cache` | `CachedEventService`, um decorator do `IEventService`, guarda no Redis os detalhes e a listagem pública de eventos (ver [`eventos-e-reservas.md`](eventos-e-reservas.md#cache-de-eventos)). TTLs em `EventCache:*` | O `EventService` lê direto do banco |
| `Features:RabbitMq` | O publisher de mudança de assento usa a exchange *fanout* do RabbitMQ (uma fila por instância), e o consumer de *hold-expiry* expira as bookings vencidas pela dead-letter exchange | O publisher fica em memória (`Channel<T>`), o que basta com uma instância só. A expiração do hold fica só lazy (a que já existe) |
| `Features:WaitingQueue` | As rotas de compra exigem o passe de admissão da fila no Redis | As rotas de compra não passam pela fila |

### Sem RabbitMQ

- **Assentos em tempo real:** o fanout só serve para avisar as outras instâncias. Com um dyno, o publisher em memória entrega a mudança ao SSE da mesma instância. A interface (`ISeatChangePublisher`) tem as duas implementações.
- **Expiração do hold:** a expiração lazy continua valendo. Quando alguém lê ou altera uma booking vencida, ela é marcada como `expired` e o PaymentIntent pendente dela é cancelado. Os tickets voltam a ficar livres do mesmo jeito, porque o update condicional da reserva considera vencido o hold expirado. O consumer só adianta a mudança de status no banco e o aviso por SSE.

### Sem a waiting queue

A fila só protege o PostgreSQL quando o número de compradores simultâneos passa do N. Num deploy de portfólio isso não acontece, então ela pode ficar desligada. Ligada, ela é **fail-open** como o ticket lock: com o Redis fora do ar, a compra segue para o banco, que continua decidindo pelo update condicional.

Com as três flags desligadas, o Redis no `demo` atende só o ticket lock e o rate limit por user, os dois fail-open.

## Decisões

### Neon, e não Supabase

O free tier do Supabase pausa o projeto depois de cerca de uma semana sem uso, e a demo precisa ficar no ar. O Neon desliga o compute depois de alguns minutos parado, mas acorda sozinho na primeira query. Por enquanto, use a connection string **direta** na API e nas migrations, e não a *pooled* (ver o cuidado do RLS abaixo).

### Um Terraform, dois perfis

Os dois ambientes saem do mesmo código, e só mudam os planos, o número de dynos, o follower e as flags. Isso evita manter dois projetos de IaC que divergem com o tempo.

## Cuidados

- **Os créditos do Heroku têm data de validade:** confira antes de contar com eles por mais de um ano.
- **O health check não consulta o banco.** Um monitor de uptime pingando um endpoint que consulta o banco mantém o Neon sempre acordado e consome as horas do free tier.
- **Dyno Basic, não Eco.** O Eco dorme depois de 30 min sem tráfego.
- **RLS e a connection string *pooled* do Neon.** A *pooled* passa por um PgBouncer em *transaction pooling*. A API aplica o role `ticketing_app` e o user do request como configurações de sessão (ver [`rate-limit-e-rls.md`](rate-limit-e-rls.md#custos-e-limites)), e com esse PgBouncer a query seguinte pode cair em outra conexão do servidor, sem o role ou com o user de outro request. Até o interceptor aplicar o contexto por transação (`set_config(..., true)`), a API usa a connection string direta. Com 1 dyno, o pool do próprio Npgsql basta.
- **O role `ticketing_app`.** A migration `EnableRowLevelSecurity` cria esse role (`NOLOGIN`) e o concede ao user das migrations. No Neon, o user padrão tem `CREATEROLE` (é membro de `neon_superuser`), então a migration roda sem passo manual. Sem a migration aplicada, a API não abre conexão, porque o role não existe.

## Pendências

- [x] Flag `Features:Cache`, com o cache de eventos.
- [ ] Flags `Features:RabbitMq` e `Features:WaitingQueue`, junto com as features.
- [ ] Aplicar o contexto do RLS por transação, para a API poder usar a connection string *pooled* do Neon e o PgBouncer do `scale`.
- [ ] Terraform com os perfis `demo` e `scale`.
- [ ] Deploy do `demo` no Heroku com Neon e Upstash.
- [ ] Subir o `scale` por algumas horas, rodar o k6 e registrar os números no README.
