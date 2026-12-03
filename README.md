# ticketing-platform

Plataforma de venda de ingressos para eventos, no estilo do Ticketmaster: busca de eventos, visualização de detalhes e reserva e compra de ingressos.

## Arquitetura

```mermaid
%%{init: {"flowchart": {"curve": "linear"}}}%%
flowchart LR
    Obs["OTel Collector<br/>Grafana (LGTM)"]
    Client["Client"]
    CDN["CDN<br/>static assets<br/>seat layouts"]
    LB["Load balancer<br/>reverse proxy<br/>rate limiting by IP"]
    Queue["Virtual waiting queue (in the API)<br/>max N active buyers"]
    App["API .NET<br/>N instances<br/><br/>auth and rate limiting<br/>events and search<br/>bookings"]
    DB[("PostgreSQL primary<br/>source of truth")]
    Replica[("PostgreSQL<br/>read replica")]
    Lock[("Redis<br/>ticket lock<br/>waiting queue")]
    Cache[("Redis<br/>event cache")]
    MQ{{"RabbitMQ"}}
    Stripe["Stripe"]
    SSE["SSE (in the API)<br/>seat changes"]
    Workers["Consumers (in the API)<br/>hold expiry"]

    Client --> CDN
    CDN --> LB
    LB --> Queue
    Queue --> App
    App -->|"writes"| DB
    App -->|"public reads"| Replica
    DB -.->|"replication"| Replica
    App --> Lock
    App -->|"read cache"| Cache
    App <-->|"PaymentIntent<br/>webhook"| Stripe
    App -->|"publish"| MQ
    MQ -->|"seat-changes"| SSE
    MQ -->|"hold-expiry"| Workers
    LB -->|"stream"| SSE
    Obs ~~~ CDN
    Obs -.-|"OTLP"| App
```

### Por que essa arquitetura

As decisões de arquitetura foram tomadas pensando em como o tráfego de uma venda de ingressos se comporta. Na abertura de vendas de um show grande, acontecem duas coisas ao mesmo tempo:

1. **Muita gente olhando.** A maior parte do tráfego é leitura: página do evento, listagem e busca. Dezenas de milhares de pessoas abrem a mesma página no mesmo minuto.
2. **Pouca coisa sendo disputada.** A compra é escrita, e escrita concentrada: milhares de pessoas querendo os mesmos assentos, nas mesmas linhas do banco. A escrita é a parte cara de escalar, porque só o primário do PostgreSQL a recebe, e ele tem um limite de conexões.

Por isso a leitura e a escrita são tratadas de formas diferentes:

- **A leitura escala adicionando peças.** O CDN serve os assets e o layout dos assentos. O cache no Redis segura os eventos quentes, que são o mesmo dado para todo mundo. A réplica de leitura atende o que escapa do cache: os eventos menos acessados e a busca, com combinações de filtro muito variadas. E a API, sem estado na memória, ganha instâncias atrás do load balancer.
- **A escrita tem um teto.** A virtual waiting queue deixa no máximo N pessoas comprando ao mesmo tempo, e quem está esperando não consome o banco. O ticket lock barra no Redis a disputa pelo mesmo assento. No fim, quem decide é o PostgreSQL, com um update condicional. O N vem do teste de carga: quantos compradores simultâneos o primário aguenta, dado o limite de conexões e a duração da transação de compra.
- **Uma API só, dividida em módulos, e não microserviços.** Microserviços resolvem o problema de vários times fazendo deploy separado, e aqui é um time só. A escala vem de várias instâncias iguais da mesma API, e não de serviços separados. A sessão fica no PostgreSQL, o lock e a fila ficam no Redis, e nenhuma tarefa depende de uma instância específica.
- **Sem Elasticsearch.** Os filtros (nome, cidade, categoria e data) cabem no PostgreSQL com um índice trigram. O Elasticsearch traria um índice a mais para manter sincronizado (CDC) sem ganho para essas buscas.

Assim, o pico vira dois problemas separados. A leitura cresce com mais cache, réplicas e instâncias. A escrita fica limitada pela fila a um volume que o banco aguenta. Nenhuma camada recebe mais do que consegue atender. A capacidade real (quantos usuários e quantas reservas por segundo) vai ser medida com teste de carga (k6) e registrada aqui.

### Componentes

- **Borda:** o **load balancer** termina o TLS, limita requests por IP e distribui as requisições entre as instâncias. Na API, os endpoints sensíveis (reserve, entrada na fila) têm um segundo limite, por user, contado no Redis (ver [`Docs/rate-limit-e-rls.md`](Docs/rate-limit-e-rls.md)).
- **Reserva:** o **Ticket Lock no Redis** barra a disputa pelo mesmo assento antes do banco: quem perde recebe `409` sem tocar no PostgreSQL. O **PostgreSQL continua a fonte da verdade** da reserva (update condicional com `SKIP LOCKED`), então o Redis fora do ar não vende ingresso duas vezes. A pista (por quantidade) não usa o lock.
- **Pagamento:** o checkout cria um PaymentIntent no **Stripe** (cartão e Pix), e o webhook do Stripe confirma a booking e vende os tickets. O Stripe fica atrás de uma interface (`IPaymentProvider`), para trocar ou somar providers sem mexer nas regras.
- **Assentos em tempo real:** depois do commit, a API publica a mudança de assento numa exchange *fanout* do **RabbitMQ**. Cada instância tem a própria fila e repassa a mudança, por **SSE**, aos clients que acompanham aquele evento. O client carrega o mapa de assentos e aplica as mudanças por cima. Quando reconecta, carrega o mapa de novo.
- **Expiração do hold:** a reserva publica uma mensagem com TTL de 10 min. Quando o TTL vence, a mensagem vai para a *dead-letter exchange*, e um consumer expira a booking se ela ainda estiver pendente e avisa que os assentos voltaram a ficar livres.
- **Virtual Waiting Queue:** na abertura de vendas de um evento muito procurado, o user entra numa fila no Redis e só reserva depois de ser admitido. No máximo N pessoas compram ao mesmo tempo. Cada pessoa admitida recebe um passe com prazo de validade, e uma nova pessoa só entra quando outra sai: quando termina a compra ou quando o passe vence. O N sai do teste de carga: quantos compradores simultâneos o PostgreSQL aguenta. A fila só protege as rotas de compra. Buscar e ver eventos não passa por ela. Não há job: a limpeza dos passes vencidos e a admissão dos próximos acontecem quando alguém consulta a posição, com comandos simples do Redis chamados em C# (sorted set com `ZADD`/`ZRANK`, e a admissão numa transação `MULTI`/`EXEC` do StackExchange.Redis), sem script Lua.
- **Cache de eventos:** os dados mais acessados (detalhes do evento, listagem pública) ficam em cache no **Redis**. Na abertura de vendas, as leituras repetidas não chegam ao PostgreSQL, que fica livre para as reservas.
- **Banco:** o PostgreSQL primário recebe todas as escritas, com um PgBouncer na frente para que as instâncias da API não estourem o limite de conexões. A réplica de leitura atende as leituras públicas (página do evento, listagem e busca). O mapa de assentos de quem foi admitido na fila, as bookings e "minhas compras" leem do primário, porque a réplica pode estar alguns instantes atrasada. As tabelas privadas (bookings, itens e pagamentos) têm row-level security: cada user só vê as próprias linhas.
- **Busca:** fica no PostgreSQL (índice trigram para a busca parcial por nome), sem Elasticsearch. Os filtros são por nome, cidade, categoria e data, e o banco dá conta disso.

Hoje já estão prontos: a API com auth, locais, eventos, lotes de ingressos, reservas, o ticket lock no Redis, o pagamento com Stripe (checkout, webhook, recusa, cancel e estorno do pagamento atrasado), o cache de eventos no Redis (detalhes e listagem pública, ligado pela flag `Features:Cache`), o rate limit por user no reserve e o row-level security das bookings e pagamentos. Os próximos passos são RabbitMQ com SSE, Waiting Queue, CDN e réplica de leitura.

## Stack

- .NET 10 (ASP.NET Core)
- PostgreSQL
- Entity Framework Core
- OpenTelemetry + Grafana (traces, métricas e logs)
- Redis
- RabbitMQ (planejado)
- Stripe

A arquitetura vai crescer aos poucos à medida que o projeto evolui.

## Observabilidade

A API envia traces, métricas e logs com o **OpenTelemetry SDK**, por OTLP, para um **OTel Collector**. O Collector repassa tudo para Tempo, Loki e Prometheus, e o **Grafana** (http://localhost:3001) consulta os três. Em desenvolvimento, tudo roda no container `otel-lgtm` do `docker-compose.yml`. Arquitetura, portas e consultas de exemplo em [`Docs/observabilidade.md`](Docs/observabilidade.md).

## Deploy

O deploy de demo roda no Heroku com 1 dyno, Neon e Upstash, com cache, RabbitMQ e waiting queue desligados por feature flag. A arquitetura completa sai do mesmo Terraform, com outro perfil. Perfis, flags e decisões em [`Docs/deploy.md`](Docs/deploy.md).
