# Autenticação: login com cookie e sessão no banco

## Resumo

- O login usa a **autenticação por cookie do ASP.NET Core**, sem ASP.NET Identity e sem JWT.
- Cada login cria uma linha em **`user_sessions`**. O cookie leva o id dessa sessão.
- **Em todo request autenticado**, a API confere no banco se a sessão ainda vale. Por isso dá para derrubar uma sessão na hora: é só marcar `revoked_at`.

## Endpoints

| Rota | Precisa de login | O que faz |
|---|---|---|
| `POST /api/auth/register` | não | Cria a conta com a `role` escolhida: `customer` (default) ou `organizer`. Nunca `admin`. Não loga: chame o login em seguida. |
| `POST /api/auth/login` | não | Confere email e senha, cria a sessão e devolve o cookie `ticketing.session`. |
| `POST /api/auth/logout` | sim | Revoga a sessão no banco e apaga o cookie. |
| `GET /api/auth/me` | sim | Devolve o user logado. |
| `PUT /api/auth/me` | sim | O user muda o próprio nome, email e senha (sem roles). Para trocar a senha, precisa da senha atual. |

As outras rotas da API também exigem login, por causa da fallback policy, e as de `/api/users` são só para admin. Ver `Docs/roles-e-autorizacao.md`.

Login errado devolve sempre `401 InvalidCredentials`, seja o email inexistente ou a senha errada. Quando o email não existe, a API compara a senha com um hash BCrypt fixo mesmo assim, para o tempo de resposta não revelar quais emails estão cadastrados.

Uma rota com `[Authorize]` chamada sem sessão válida devolve `401 Unauthorized` com o `ErrorResponse` padrão, e nunca um redirect.

## Como funciona

```mermaid
sequenceDiagram
    participant C as Client
    participant A as API
    participant DB as Postgres

    C->>A: POST /api/auth/login
    A->>DB: busca user, confere BCrypt
    A->>DB: INSERT user_sessions (expires_at = agora + 3 dias)
    A-->>C: 200 + Set-Cookie ticketing.session (criptografado)

    C->>A: GET /api/auth/me (com cookie)
    A->>A: descriptografa o cookie, lê o sid
    A->>DB: sessão existe, não revogada, não expirada?
    alt sessão válida
        A-->>C: 200
    else revogada ou expirada
        A-->>C: 401 + apaga o cookie
    end
```

- **O cookie** é criptografado e assinado pelo Data Protection do ASP.NET. Ele guarda as claims `NameIdentifier` (id do user), `Sid` (id da sessão), nome, email e roles. O client não consegue ler nem alterar o conteúdo.
- **A checagem por request** fica em `Services/Security/SessionCookieEvents.cs` (`ValidatePrincipal`). É o mecanismo descrito na doc da Microsoft em "Reagir a alterações de backend".
- **As chaves do Data Protection** ficam na tabela `data_protection_keys`. Assim um restart ou uma segunda instância continuam lendo os cookies já emitidos.

## Configuração do cookie (`Program.cs`)

| Opção | Valor | Por quê |
|---|---|---|
| Nome | `ticketing.session` | |
| `HttpOnly` | sim | JavaScript da página não lê o cookie. |
| `SameSite` | `Lax` (default), `None` com o front em outro site | Configurável em `Auth:CookieSameSite`. Com o front no mesmo site da API, `Lax` basta e bloqueia o envio do cookie em POST vindo de outros sites (CSRF). Com o front em outro site, ver [Front em outro site](#front-em-outro-site-cors). |
| `Secure` | sempre, menos em Development | Em dev aceita http para o perfil `http` funcionar. |
| Expiração | **absoluta**, 3 dias | `SlidingExpiration = false`: usar a sessão não estende o prazo. Depois de 3 dias, precisa logar de novo. |

O tempo de sessão pode ser mudado em `Auth:SessionLifetime` no `appsettings.json` (formato `d.hh:mm:ss`, por exemplo `3.00:00:00`). O default é 3 dias.

## Front em outro site (CORS)

No deploy, o front fica em outro domínio (por exemplo, `*.vercel.app`), e a API no `*.herokuapp.com`. Os dois são sufixos públicos, então o navegador trata o front como **outro site**. Para o login funcionar a partir do front, três peças andam juntas:

| Peça | Config | O que faz |
|---|---|---|
| CORS com credenciais | `Cors:AllowedOrigins` (vazio por default) | Só as origens listadas recebem `Access-Control-Allow-Origin` e `Access-Control-Allow-Credentials`. O front chama com `credentials: 'include'`. Não aceita `*`: o navegador só manda o cookie para uma origem listada pelo nome. A resposta expõe `Location` e `Retry-After`. |
| Cookie `SameSite=None` | `Auth:CookieSameSite=None` | Com `Lax`, o navegador não manda o cookie nos fetch de outro site, e toda chamada depois do login volta `401`. `None` exige `Secure`, que já vale fora de Development (em http local não funciona). |
| `CrossSiteRequestGuard` | sempre ligado | Com `SameSite=None`, um form de qualquer site volta a mandar o cookie, e o CORS não impede o envio, só a leitura da resposta. O guard recusa com `403 Forbidden` um POST, PUT, PATCH ou DELETE cujo `Origin` não seja uma origem permitida nem a da própria API. Request sem `Origin` (curl, Postman, webhook da Stripe) passa, porque não vem de uma página de outro site. |

No Heroku, cada origem vira uma config var com índice: `Cors__AllowedOrigins__0=https://front.example.com`, `Cors__AllowedOrigins__1=...`. Uma origem inválida (com caminho, `*` ou sem esquema) impede a API de subir.

## Quando as sessões são revogadas

| Evento | Efeito |
|---|---|
| `POST /api/auth/logout` | Revoga a sessão atual. |
| `PUT /api/users/{id}` | Revoga **todas** as sessões do user, porque o cookie guarda nome e email antigos. |
| `PUT /api/users/{id}/roles` | Revoga **todas** as sessões do user, porque o cookie guarda as roles antigas. As roles novas valem no próximo login. |
| `PUT /api/auth/me` | Revoga as **outras** sessões do user. A sessão atual continua, e o cookie dela é reemitido com os dados novos e a mesma expiração. |
| `DELETE /api/users/{id}` | Revoga **todas** as sessões do user. |

A revogação e a alteração do user são gravadas no mesmo `SaveChanges`: ou as duas acontecem, ou nenhuma.

## Pendências

- [ ] **Limpeza:** apagar de vez as sessões expiradas ou revogadas há muito tempo (um job diário, por exemplo). Hoje elas ficam na tabela, mas não valem mais.
- [ ] **Endpoint para revogar sessões:** por exemplo, um admin derrubando as sessões de um user, ou o próprio user vendo e encerrando seus dispositivos. O `ISessionRepository.RevokeAllForUserAsync` já existe.
- [ ] **Cache:** se a consulta por request pesar, colocar o Redis na frente de `ISessionRepository.IsActiveAsync` e apagar a chave do cache ao revogar.
- [ ] **Chaves do Data Protection criptografadas em repouso:** hoje o XML das chaves fica em texto no banco.
