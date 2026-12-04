# Borda: CDN e load balancer

Na frente da API ficam o CDN (TLS, cache das leituras públicas e rate limit por IP) e o load balancer (distribui os requests entre as N instâncias). Em produção, o CDN seria o **Cloudflare** (plano free, em Terraform) e o load balancer, o **router do Heroku**. Localmente, um **nginx** na frente de N réplicas da API faz os dois papéis.

## Resumo

- **O deploy que fica no ar não usa a borda.** O `demo` é só a API no Heroku (ver [`deploy.md`](deploy.md)). A borda existe como IaC validado (`terraform test`, sem apply e sem conta) e como simulação local, e o smoke test local é o que prova que ela funciona.
- **Terraform só do Cloudflare** (`infra/terraform/edge/`): DNS com proxy, TLS, cache rules e uma regra de rate limit por IP. O Load Balancing do Cloudflare é pago, e com o Heroku o router já balanceia entre os dynos.
- **Local:** `docker compose --profile edge up -d --build` sobe 3 réplicas da API e um nginx em https://localhost:8443. O `infra/local/smoke-test.sh` testa TLS, balanceamento, cache, SSE, failover, escala e rate limit.
- **O TTL do cache vem da API** (`Cache-Control: s-maxage`). Sem CDN na frente, o header não faz nada, então não há feature flag.

## Produção e local, lado a lado

| Papel | Produção (Cloudflare + Heroku) | Local (nginx, `infra/local/nginx/nginx.conf.template`) |
|---|---|---|
| TLS | Universal SSL do Cloudflare, `always_use_https`, TLS ≥ 1.2, `ssl = full` até o Heroku | Certificado autoassinado (serviço `edge-cert`); `:8080` → 301 → `:8443` |
| Cache (CDN) | Cache rule com `edge_ttl = respect_origin` nas leituras públicas | `proxy_cache` respeitando o `s-maxage`, nas mesmas rotas |
| Rate limit por IP | 1 regra: 300 requests a cada 10 s por IP, bloqueio de 10 s | `limit_req` a 30 r/s com burst de 60 (`EDGE_RATE_LIMIT`, `EDGE_RATE_LIMIT_BURST`); `429` com corpo JSON e `Retry-After` |
| Load balancer | Router do Heroku, N dynos | `upstream` com `least_conn` e `resolve` (DNS do Docker) |
| IP do cliente | O router acrescenta no `X-Forwarded-For` | O nginx sobrescreve o `X-Forwarded-For` com o IP que ele viu |

Nos dois casos, a API lê o `X-Forwarded-For` e o `X-Forwarded-Proto` com `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` (variável de ambiente, sem código). A sessão grava o IP do cliente, e não o do proxy. Isso só é seguro porque a API não recebe tráfego que não passe pelo proxy: no Compose ela não publica porta, e no Heroku só o router chega nos dynos.

## Cache

| Rota | TTL na borda |
|---|---|
| `GET /api/events` (listagem, cada query string é uma chave) | 10 s |
| `GET /api/events/{id}` | 10 s |
| `GET /api/venues` | 60 s |
| `GET /api/venues/{id}` (o layout dos assentos) | 60 s |

- **A API decide o TTL.** O filtro `[EdgeCache]` (`Controllers/Filters/EdgeCacheAttribute.cs`) grava `Cache-Control: public, max-age=0, s-maxage=N` só num `200` para quem não está logado. O `s-maxage` vale só para cache compartilhado (CDN, proxy), e o `max-age=0` impede o navegador de guardar.
- **Logado não entra no cache.** A API responde `private, no-store`, e a borda nem consulta o cache quando há o cookie `ticketing.session`. Um draft, que só o dono vê, nunca chega no CDN.
- **Erro não fica no cache.** Qualquer status diferente de `200` vai com `no-store`. Sem isso, o Cloudflare guardaria um `404` por alguns minutos com o TTL padrão dele.
- **Nunca o mapa de assentos** (`/tickets`, `/tickets/sections/{id}`, `/stream`). Ele muda em tempo real, e um mapa cacheado faria o client perder mudanças depois do `ready` do SSE (ver [`assentos-em-tempo-real.md`](assentos-em-tempo-real.md)).
- **Por que o TTL vem da origem e não da regra:** no plano free, o TTL fixo mínimo de uma cache rule é 2 h, e 2 h de evento desatualizado não serve. Com `respect_origin`, quem manda é o header. O nginx local respeita o mesmo header, então os dois ficam iguais sem configurar o TTL em dois lugares.
- **Sem flag:** sem CDN na frente (o `demo`), ninguém guarda a resposta. O router do Heroku não cacheia, e o navegador vê `max-age=0`.
- **Desatualização:** um evento cancelado ou editado aparece na borda em até 10 s, e um local em até 60 s. O cache de eventos no Redis (`Features:Cache`) é outra camada, atrás da borda, e é invalidado na hora.
- **Pico na abertura de vendas:** no miss, o nginx manda um request só para a API e segura os outros até a resposta chegar (`proxy_cache_lock`). Mil requests simultâneos para a mesma página de evento custam um. O Cloudflare faz o mesmo de forma nativa.

## Load balancer

- **`least_conn` e não round robin:** cada stream SSE segura uma conexão enquanto o mapa está aberto. A instância com menos conexões abertas recebe a próxima. No empate, vale o round robin.
- **Qualquer instância atende qualquer request:** a sessão e as chaves do cookie (Data Protection) ficam no PostgreSQL, o lock e o rate limit por user ficam no Redis. Não precisa de sticky session.
- **SSE entre instâncias precisa do RabbitMQ:** o stream de um client pode estar numa instância e a reserva cair em outra. Por isso a simulação liga `Features:RabbitMq` (e `Features:Cache`).
- **Retry só idempotente:** com uma instância fora do ar, o nginx manda o request para outra (`proxy_next_upstream`), mas só GET/HEAD. Um `POST /api/bookings` nunca é reenviado, então a reserva não sai duplicada.
- **Escala sem reiniciar o nginx:** o `upstream` usa `server api:8080 resolve`, e o nginx re-resolve o DNS do Docker a cada 5 s. Uma réplica nova (`--scale`), removida ou recriada com outro IP (`up --build`) entra ou sai sozinha.
- **Custo conhecido do `resolve`:** se o nginx re-resolve o DNS bem na hora em que um request está sendo reenviado depois de bater numa réplica morta, esse request recebe `502` (`no live upstreams`), porque o retry roda na lista antiga. Isso foi medido: em ~1 de cada 4 quedas, 1 request em 20 falhou. Com a lista estática não acontece, mas aí qualquer `up --build` que muda os IPs derruba a borda até um reload do nginx. Ficamos com o `resolve`. O `proxy_connect_timeout` de 1 s encurta a janela, e o smoke test aceita no máximo esse request.

## Rate limit por IP

- **Uma regra só, para a API inteira:** 300 requests a cada 10 s por IP. O plano free do Cloudflare permite uma regra, contada por IP, com período e bloqueio de 10 s. O nginx local usa a mesma taxa (30 r/s, burst 60). A taxa e o burst vêm das variáveis `EDGE_RATE_LIMIT` e `EDGE_RATE_LIMIT_BURST`, que o entrypoint da imagem do nginx aplica no `nginx.conf.template`. O teste de carga as aumenta, porque todos os usuários virtuais dele saem do mesmo IP.
- **O limite por user continua na API** (`[UserRateLimit]`, no Redis; ver [`rate-limit-e-rls.md`](rate-limit-e-rls.md)). O por IP barra o volume. O por user barra o abuso de quem está logado, mesmo trocando de IP.
- **Resposta:** o nginx responde `429` com `Retry-After: 1` e o mesmo corpo do `ErrorResponse` da API (`{"code":"TooManyRequests",...}`). No Cloudflare free, o bloqueio devolve a página padrão do Cloudflare (`429`), porque a resposta customizada é de plano pago.

## Rodando localmente

```bash
docker compose up -d                          # PostgreSQL, Redis, RabbitMQ, Grafana
dotnet ef database update                     # as réplicas não rodam migrations
docker compose --profile edge up -d --build   # 3 réplicas da API + nginx
infra/local/smoke-test.sh                     # PASS/FAIL por item
docker compose --profile edge down            # derruba tudo (os volumes ficam)
```

- A API pela borda fica em https://localhost:8443/api/... (certificado autoassinado: `curl -k`). O header `X-Upstream` mostra qual réplica respondeu, e o `X-Cache-Status` mostra o resultado do cache (`MISS`, `HIT`, `BYPASS`).
- Mais réplicas: `docker compose --profile edge up -d --scale api=5`.
- A config do nginx vai na imagem (`infra/local/nginx/Dockerfile`), e não num bind mount, porque o Docker Desktop nem sempre monta a pasta do projeto. Depois de mudar o `nginx.conf.template`: `docker compose --profile edge up -d --build nginx`.
- As réplicas rodam como `Production`, sem Swagger e sem o arquivo de config local: tudo vem de variáveis de ambiente no `docker-compose.yml`. As chaves do Stripe são placeholders, e o checkout não é testado pela borda. Para testar, exporte `STRIPE_PUBLISHABLE_KEY`, `STRIPE_SECRET_KEY` e `STRIPE_WEBHOOK_SECRET`.
- No Grafana (http://localhost:3001), os traces das réplicas aparecem com `host.name` diferente. Na UI do RabbitMQ, aparecem 3 filas `seat-changes.*`.

### O que o smoke test verifica

O script cria os próprios dados: um organizer (promovido via `psql`), um local com setor de assentos, um evento publicado com ingressos e um customer. O rate limit fica por último, porque todos os requests saem do mesmo IP.

| # | Teste | Prova |
|---|---|---|
| 1 | `nginx -t` | A config é válida |
| 2 | `http` → 301; `GET /api/health` em https → 200 | O TLS termina no nginx |
| 3 | 30 GETs → 3 `X-Upstream` diferentes | O balanceamento usa todas as réplicas |
| 4 | 9× `GET /api/auth/me` com o mesmo cookie → 200 em ≥ 2 réplicas | A sessão funciona em qualquer instância |
| 5 | O `ip_address` da sessão é o IP do cliente no log do nginx, e não o IP do nginx | O forwarded headers está ligado |
| 6 | Evento e local: `MISS` → `HIT`; logado: `BYPASS` + `private, no-store`; mapa de assentos: nunca cacheado; query string diferente: outra chave | O cache do CDN cobre só as leituras públicas |
| 7 | 3 streams SSE em 3 réplicas, com `ready` em < 2 s; uma reserva chega nos 3 | `least_conn`, SSE sem buffering, fanout do RabbitMQ entre instâncias |
| 8 | Para uma réplica: ≥ 19/20 GETs 200 na hora, 20/20 depois do refresh do DNS, e a réplica volta ao pool | Failover e retry só de GET |
| 9 | `--scale api=4` → 4 réplicas atendendo, sem reiniciar o nginx | O `resolve` do upstream |
| 10 | Rajada de 400 → `429` com `Retry-After` e corpo JSON; depois volta a 200 | Rate limit por IP |

## Terraform (Cloudflare)

`infra/terraform/edge/` é uma raiz Terraform própria (`cloudflare/cloudflare ~> 5`):

| Arquivo | O que tem |
|---|---|
| `main.tf` | `cloudflare_dns_record` (CNAME com proxy para o Heroku), `cloudflare_zone_setting` (`ssl`, `always_use_https`, `min_tls_version`), `cloudflare_ruleset` de cache (fase `http_request_cache_settings`) e de rate limit (fase `http_ratelimit`) |
| `variables.tf` | `zone_id`, `api_hostname`, `origin_hostname` e `rate_limit_requests_per_period`, com `validation` |
| `tests/edge.tftest.hcl` | `terraform test` com `mock_provider`: o DNS tem proxy, o TLS fica ligado, o cache vale só para GET anônimo fora de `/tickets` e `/mine` e usa `respect_origin`, não há regex, o rate limit é por IP com 10 s/10 s, e valores inválidos são recusados |
| `check.sh` | `fmt -check`, `init`, `validate` e `test` na imagem oficial do Terraform (não precisa instalar), com o módulo entrando pelo stdin. `check.sh lock` atualiza o `.terraform.lock.hcl` |

O CI roda os mesmos passos num job próprio (`Terraform (edge)`).

- **Sem regex:** o operador `matches` não existe no plano free, então as expressões usam `starts_with`, `contains`, `in` e `ne`. O teste garante isso.
- **As regras de cache não se sobrepõem:** uma marca as leituras públicas como cacheáveis, e a outra marca o resto de `/api/` como não cacheável. A ordem não importa.

### Para aplicar um dia

Custo: só o domínio (uns US$ 10/ano no Cloudflare Registrar), ou um subdomínio de um domínio que você já tenha. O plano free do Cloudflare não cobra.

1. Coloque o domínio no Cloudflare. A zona dá o `zone_id`.
2. Registre o hostname no app do Heroku: `heroku domains:add api.example.com`. Ele devolve o DNS target (`xyz.herokudns.com`), que é o `origin_hostname`. O router do Heroku roteia pelo header `Host`, e reescrever o `Host` no Cloudflare é recurso Enterprise.
3. Crie um API token com permissão de edição de DNS, Zone Settings, Cache Rules e WAF na zona, e exporte `CLOUDFLARE_API_TOKEN`.
4. `cp terraform.tfvars.example terraform.tfvars`, preencha, e rode `terraform init` e `terraform apply`.
5. No Heroku, configure `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`.

Cuidados:

- **SSL `full`, e não `strict`:** o `full` cifra até o Heroku sem validar o certificado. O `strict` exige um certificado do domínio no Heroku (ACM), e a validação do ACM com o proxy do Cloudflare ligado costuma dar trabalho.
- **Um ruleset por fase na zona:** se a zona já tem regras de cache ou de rate limit criadas no dashboard, importe o ruleset existente (`terraform import`) em vez de criar outro.
- **Os limites do free vieram da documentação do Cloudflare** e não foram testados numa zona real: o TTL mínimo de 2 h, uma regra de rate limit só por path, e `respect_origin` honrando um `s-maxage` curto. Confira com os headers `cf-cache-status` e `age` no primeiro apply.

## Pendências

- [ ] **IP real atrás do Cloudflare:** com o Cloudflare na frente do Heroku, o router acrescenta o IP do Cloudflare no `X-Forwarded-For`, e a API (que lê a última entrada) grava esse IP na sessão. O IP do cliente vem no `CF-Connecting-IP`. Isso só importa se a borda for aplicada um dia. Sem Cloudflare (o `demo`), a última entrada já é o cliente.
- [x] Teste de carga com k6 pela borda local, comparando com e sem cache (ver [`teste-de-carga.md`](teste-de-carga.md)).
- [ ] **Query string fora da chave do cache:** cada query string diferente é uma chave nova. Com query strings inventadas, a zona de chaves do nginx (10 MB) enche, e ele responde `500` nas rotas cacheadas. O teste de carga achou isso. A saída é montar a chave só com os parâmetros conhecidos.
