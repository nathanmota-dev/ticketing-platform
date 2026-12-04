# Teste de carga (k6)

O teste de carga mede a borda local inteira: o nginx (CDN e load balancer) na frente de 3 réplicas da API, com PostgreSQL, Redis e RabbitMQ. Ele responde três perguntas: quanto o cache segura na leitura, o que acontece na abertura de vendas e quantos compradores ao mesmo tempo o PostgreSQL aguenta.

## Resumo

- **Leitura:** com o cache da borda, 40,6 mil req/s com p95 de 13 ms. Só com o cache no Redis, 4,7 mil req/s. Sem cache, 693 req/s, com p95 entre 0,5 s e 1 s. A borda atende 59 vezes mais que o banco, e a API nem trabalha.
- **Abertura de vendas:** 1.000 pessoas disputando 500 assentos esgotaram o evento em 9,6 s, sem nenhum erro e sem nenhum assento vendido duas vezes. O gargalo foi o mapa de assentos (p95 de 2,8 s), e não o banco.
- **Compradores:** o PostgreSQL chega ao teto com uns 50 compradores ao mesmo tempo sem pausa: ~158 reservas/s (cada uma com leitura e cancelamento). Acima disso, a vazão cai e a latência sobe, mas sem erros. O `MaxActiveBuyers` padrão (100) fica seguro.
- **O teste achou dois bugs, corrigidos aqui:** o pool de conexões estourava o `max_connections` do PostgreSQL, e um timeout do Redis virava `500` em vez de cair no banco. Na primeira rodada, até 11% dos requests de escrita falharam.

## Como rodar

```bash
docker compose up -d && dotnet ef database update
docker compose --profile edge up -d --build
infra/load/run.sh                  # tudo, ~12 min
infra/load/run.sh reads rush       # só alguns cenários: reads, rush, buyers
```

Só precisa de Docker, curl e jq. O k6 roda num container do Compose (perfil `load`, imagem `grafana/k6` com os scripts dentro) e fala com a borda em `https://nginx`, de dentro da rede do Docker. Assim o teste não passa pelo proxy de portas do Docker Desktop, que seria o gargalo.

| Arquivo | O que faz |
|---|---|
| `infra/load/run.sh` | Sobe as réplicas com a configuração de cada cenário, roda o seed e os cenários, confere no PostgreSQL que nenhum assento saiu duas vezes e monta as tabelas (`infra/load/.data/results/summary.md`) |
| `infra/load/seed.sh` | Cria os dados (ver abaixo) e grava os ids em `infra/load/.data/seed.json` |
| `infra/load/k6/reads.js` | Leitura: listagem e página do evento |
| `infra/load/k6/rush.js` | Abertura de vendas: 1.000 pessoas atrás dos mesmos assentos |
| `infra/load/k6/buyers.js` | Compradores: reserva, leitura da booking e cancelamento, em loop |

O seed cria, a cada rodada, dados novos com outro carimbo:

- um organizer;
- 200 eventos publicados, em 10 cidades e 5 categorias;
- o evento da corrida, com um setor de 10 fileiras × 50 cadeiras (500 assentos);
- o evento dos compradores, com 50.000 ingressos de pista;
- 1.000 customers, inseridos com `psql` usando o hash de senha de um customer cadastrado pela API. Cadastrar mil pela API custaria mil hashes BCrypt antes de o teste começar.

O login dos usuários acontece no `setup()` do k6, fora da parte medida.

### O que o `run.sh` muda durante o teste

| O quê | Por quê | Variável |
|---|---|---|
| Rate limit por IP da borda: 30 r/s → 1.000.000 r/s | Todos os usuários virtuais saem do mesmo IP, o do container do k6 | `EDGE_RATE_LIMIT`, `EDGE_RATE_LIMIT_BURST` (o `nginx.conf.template` lê do ambiente) |
| `Features:Cache` desligado no cenário sem cache | Para comparar | `FEATURES_CACHE` |
| Limite de reservas por user: 5/min → 1.000.000/min nos compradores | Lá, cada usuário reserva em loop | `RESERVE_PERMIT_LIMIT` |

No fim, mesmo se algo falhar, a borda volta aos padrões do `docker-compose.yml`.

## Ambiente

Tudo na mesma máquina: AMD Ryzen 5 7500F (6 núcleos, 12 threads), Docker Desktop com uma VM de 12 vCPUs e 7,4 GiB. O k6, o nginx, as 3 réplicas, o PostgreSQL 18, o Redis 8, o RabbitMQ 4 e o Grafana LGTM dividem a mesma CPU. Os números servem para comparar as configurações entre si, e não como capacidade de produção. As réplicas rodam como `Production`, com `Database:MaxPoolSize` 30 cada (90 conexões no total), contra um `max_connections` de 100 no PostgreSQL. Os números variam entre rodadas: nas rodadas de ajuste do teste, a leitura sem a borda variou de 2 a 3 vezes. Por isso valem as proporções entre as configurações, e não o número exato.

## Resultados

Rodada de 04/12/2026: leitura e compradores numa rodada completa, e a corrida numa rodada logo depois, já com a estratégia de escolha de assento descrita abaixo. CPU em núcleos (100% = 1 núcleo), em média durante o cenário. A coluna "API" soma as 3 réplicas.

### Leitura

200 usuários anônimos, sem pausa, por 60 s. Cada iteração pede a listagem (cidade e categoria aleatórias, 20 por página) e depois a página de um evento aleatório do catálogo.

| Configuração | Req/s | Página do evento: mediana / p95 | Listagem: mediana / p95 | Falhas | CPU: API / PostgreSQL / nginx / LGTM |
|---|---:|---|---|---:|---|
| Borda (cache do nginx) | **40.630** | 2,3 / 12,5 ms | 2,4 / 12,6 ms | 0% | 0,1 / 0,0 / 3,1 / 0,3 |
| Sem a borda, com o cache no Redis | 4.658 | 18,6 / 139 ms | 23,9 / 161 ms | 0% | 3,2 / 0,1 / 0,9 / 3,3 |
| Sem cache (PostgreSQL) | 693 | 137 / 544 ms | 289 / 959 ms | 0% | 3,2 / 1,8 / 0,2 / 4,8 |

- **Na borda, a API fica parada.** 99,85% dos requests foram `HIT`. Os 0,15% restantes são o primeiro acesso de cada chave e a renovação a cada 10 s (`s-maxage`). Quem trabalha é o nginx.
- **Sem a borda, o Redis tira o banco do caminho** (0,1 núcleo de PostgreSQL), mas a API ainda serializa cada resposta. Aí o limite passa a ser a CPU das réplicas e do coletor de telemetria.
- **Sem cache, a listagem é a parte cara** (filtro por cidade e categoria, com o join do local). As 90 conexões do pool ficam todas ocupadas, e o resto dos requests espera na fila do pool.
- **Para contornar a borda, o script pede as mesmas rotas com uma barra no fim** (`/api/events/`). O ASP.NET Core trata como a mesma rota, mas o nginx as manda para o `location` sem cache.

### Abertura de vendas

1.000 usuários logados abrem o mapa de assentos no mesmo instante, e cada um tenta reservar 2 assentos. A primeira tentativa vai nos melhores assentos ainda livres (os 40 primeiros do mapa), porque todo mundo quer os mesmos. Quem perde (`409`) recarrega o mapa e pega quaisquer 2 assentos livres, em até 5 tentativas (o limite por user é de 5 reservas por minuto). A procura (2.000 assentos) é 4 vezes a oferta (500).

| Medida | Valor |
|---|---|
| Assentos reservados | 500 de 500, em 250 bookings |
| Da primeira à última reserva | 9,6 s |
| Assentos em duas bookings ativas | **0** (conferido no PostgreSQL) |
| Erros (`5xx` ou status inesperado) | 0 |
| Conflitos (`409`, perdeu a disputa) | 3.827 |
| Usuários que desistiram depois de 5 derrotas | 566 |
| Usuários que acharam o evento esgotado | 184 |
| `POST /api/bookings`: mediana / p95 / p99 | 403 ms / 2,2 s / 3,5 s |
| Mapa de assentos (500 assentos): mediana / p95 / p99 | 1,5 s / 2,8 s / 3,0 s |
| CPU: API / PostgreSQL | 5,2 / 0,7 núcleos |

- **A integridade aguentou:** o ticket lock no Redis barra a maior parte das disputas, e o update condicional no PostgreSQL decide o resto. Nenhum assento foi parar em duas bookings, e todo assento reservado aponta para uma booking pendente.
- **O gargalo é o mapa de assentos.** Ele não tem cache, de propósito, porque muda em tempo real. Cada perdedor recarrega o mapa inteiro (500 assentos), e foram ~4.300 cargas do mapa. A CPU que pesa é a da API (montar e serializar o JSON), e não a do banco (0,7 núcleo). A média de CPU da API inclui os 1.000 logins (BCrypt) do `setup()`.
- **Muita gente desiste antes de o evento esgotar:** com 1.000 pessoas atrás dos mesmos assentos, 57% perderam 5 vezes seguidas e esbarraram no limite por user.

### Compradores ao mesmo tempo

Cada usuário faz o caminho de escrita de uma compra em loop, sem pausa: reserva 1 ingresso de pista, lê a booking e cancela (o cancelamento devolve o ingresso, então o estoque não acaba). O pagamento passa pelo Stripe e fica de fora. 30 s por nível.

| Compradores | Compras/s | Req/s | Reserva: mediana / p95 | Cancelamento: p95 | Falhas | CPU: API / PostgreSQL |
|---:|---:|---:|---|---|---:|---|
| 25 | 124 | 371 | 96 / 178 ms | 102 ms | 0% | 4,2 / 4,2 |
| 50 | **158** | 476 | 155 / 281 ms | 167 ms | 0% | 3,1 / 5,4 |
| 100 | 154 | 466 | 288 / 527 ms | 352 ms | 0% | 3,2 / 5,4 |
| 200 | 139 | 421 | 524 / 816 ms | 569 ms | 0% | 3,3 / 5,0 |
| 400 | 108 | 332 | 1.058 / 1.544 ms | 1.199 ms | 0% | 3,9 / 4,1 |

- **O teto é o PostgreSQL**, com ~158 compras/s (reserva, leitura e cancelamento) a partir de uns 50 compradores ao mesmo tempo. Daí para cima, a latência cresce quase na proporção do número de compradores (os requests esperam conexão do pool), e a vazão cai, porque todos disputam as linhas do mesmo lote.
- **Nenhum erro, nem com 400.** Com o pool dimensionado, o excesso espera em vez de falhar.
- **Para o N da fila virtual** (`WaitingQueue:MaxActiveBuyers`): aqui cada usuário é um robô sem pausa, que faz ~3 requests por segundo. Uma pessoa de verdade leva segundos entre um clique e outro, então 100 pessoas admitidas geram muito menos carga que os 100 robôs da tabela, que já cabem com p95 de 0,5 s. O padrão de 100 fica seguro nesta máquina. Para subir o N, a referência é o teto de ~150 reservas/s.

## O que o teste achou

A primeira rodada teve falhas em quase todos os cenários: 62% na leitura só com o Redis, 8% na leitura sem cache, 11% na corrida (651 respostas `500`) e até 11% nos compradores. Foram três causas:

1. **O pool de conexões estourava o PostgreSQL.** O pool do Npgsql abre até 100 conexões por instância. Com 3 réplicas, são até 300, e o `max_connections` do PostgreSQL é 100. Sob carga, o banco recusou 35 mil conexões (`FATAL: sorry, too many clients already`), e cada recusa virou um `500`. **Correção:** `Database:MaxPoolSize` (padrão 100, o do Npgsql), e o Compose usa 30 por réplica (3 × 30 = 90). Dentro do limite, o request espera uma conexão livre em vez de falhar. Com mais réplicas, o valor tem que cair, ou entra o PgBouncer previsto na [arquitetura](arquitetura.md).
2. **Um Redis lento derrubava o request.** Com a CPU disputada, o Redis passou dos 500 ms de timeout do client. O `RedisTimeoutException` herda de `TimeoutException`, e não de `RedisException`. O cache de eventos e o ticket lock só tratavam `RedisException`, então o timeout virava `500` em vez de cair no banco. O rate limit e a fila virtual já tratavam os dois. **Correção:** os dois passam a tratar `RedisException or RedisTimeoutException`, com testes que simulam o timeout.
3. **Query strings aleatórias esgotam o cache do nginx.** A primeira versão do teste contornava a borda com um parâmetro único em cada request. Cada um virou uma chave nova no cache, e com a zona de chaves cheia (10 MB, umas 80 mil chaves) o nginx respondeu `500` (`could not allocate node in cache keys zone`) sem nem chamar a API. Isso era um defeito do teste, que agora usa a barra no fim, mas o nginx mostra um risco real: qualquer um pode encher o cache com query strings inventadas. No Cloudflare isso não derruba nada, mas cada chave nova é um miss que chega na API. Fica como pendência.

## Outras observações

- **A telemetria custa caro aqui.** O container do Grafana LGTM chegou a usar 4,8 núcleos (com 3,2 da API), porque grava o trace de 100% dos requests. Em produção, o caminho é amostrar os traces (por exemplo, `ParentBased(TraceIdRatioBased)`) e mandar para um backend fora da máquina da API.
- **A borda local é o limite da leitura com cache:** 3,1 núcleos de nginx para 40 mil req/s, a maior parte em TLS e HTTP/2. Num CDN de verdade, esse custo nem aparece para a origem.

## Pendências

- [ ] Rodar no perfil `scale` do Heroku e registrar os números de lá (ver [`deploy.md`](deploy.md)).
- [ ] Mapa de assentos mais barato na corrida: um cache de 1 s no Redis, ou o client recarregar menos e confiar no SSE.
- [ ] Normalizar a query string na borda (só os parâmetros conhecidos entram na chave do cache), para que query strings inventadas não encham o cache.
- [ ] Amostrar os traces do OpenTelemetry fora do desenvolvimento.
- [ ] Medir à parte o custo do `set_config` do RLS por conexão (ver [`rate-limit-e-rls.md`](rate-limit-e-rls.md)).
