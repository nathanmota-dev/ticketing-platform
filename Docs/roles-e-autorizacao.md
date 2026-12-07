# Roles de user e autorização

## Roles

As roles ficam em `Models/Role.cs` (`Role.Defined` e `Role.Names`). A migration `CreateUsersAndRoles` cadastra as três no banco.

| Id | Role | Para quem é |
|---|---|---|
| 1 | `admin` | Quem gerencia a plataforma inteira |
| 2 | `organizer` | Quem cria e gerencia eventos e locais |
| 3 | `customer` | Quem busca eventos e compra ingresso |

- Um user pode ter mais de uma role (ex.: `["customer", "organizer"]`).
- No request, as roles vão por nome. A comparação ignora maiúsculas e minúsculas.
- A relação é N:N, pela tabela `user_roles`.

## Tudo exige login por padrão

O `Program.cs` registra uma **fallback policy** que exige user logado. Toda rota sem atributo de autorização precisa de login. Assim, um controller novo já nasce fechado.

- Rota pública precisa de `[AllowAnonymous]`. Hoje só cinco rotas têm esse atributo: `GET /api/health`, `POST /api/auth/register`, `POST /api/auth/login`, `GET /api/venues` e `GET /api/venues/{id}`.
- Rota de admin usa `[Authorize(Policy = AuthorizationPolicies.AdminOnly)]` (`Services/Security/AuthorizationPolicies.cs`).
- Rota de admin ou organizer usa `[Authorize(Policy = AuthorizationPolicies.AdminOrOrganizer)]`. Quando a rota mexe num recurso que tem dono, o service ainda confere se o organizer é o dono (`CurrentUser.CanManage`). Se não for, devolve `403 Forbidden`. O admin passa sempre.
- Sem sessão válida, a API devolve `401 Unauthorized`. Logado sem a role certa, devolve `403 Forbidden`. As duas respostas usam o `ErrorResponse` padrão (`SessionCookieEvents`).
- Uma rota que não existe também devolve 401 para quem não está logado, porque a fallback policy vale para qualquer request.
- O teste `AuthorizationAttributesTests` quebra se alguém abrir uma rota nova sem querer.

## Quem acessa cada rota

| Rota | Quem |
|---|---|
| `GET /api/health` | qualquer um |
| `POST /api/auth/register`, `POST /api/auth/login` | qualquer um |
| `POST /api/auth/logout`, `GET /api/auth/me`, `PUT /api/auth/me` | user logado |
| `GET/POST /api/users`, `GET/PUT/DELETE /api/users/{id}`, `PUT /api/users/{id}/roles` | só `admin` |
| `GET /api/venues`, `GET /api/venues/{id}` | qualquer um |
| `POST /api/venues` | `admin` ou `organizer` |
| `PUT/DELETE /api/venues/{id}`, `POST /api/venues/{id}/sections`, `PUT/DELETE /api/venues/{id}/sections/{sectionId}` | `admin`, ou o `organizer` que cadastrou o local |
| `GET /api/events`, `GET /api/events/{id}` | qualquer um (um `draft` só aparece para o dono e o `admin`) |
| `POST /api/events`, `GET /api/events/mine` | `admin` ou `organizer` |
| `PUT/DELETE /api/events/{id}`, `POST /api/events/{id}/publish`, `POST /api/events/{id}/cancel` | `admin`, ou o `organizer` que criou o evento |

## Quem pode dar cada role

- **Cadastro público** (`POST /api/auth/register`): a pessoa escolhe `customer` ou `organizer` no campo `role`, sem aprovação de admin. Sem o campo, a conta é `customer`. Qualquer outro valor, inclusive `admin`, devolve `400 InvalidParameters`.
- **Admin** (`POST /api/users`): cria users com qualquer role. Só um admin dá a role `admin`, aqui ou na rota abaixo.
- **Admin** (`PUT /api/users/{id}/roles`): troca as roles de qualquer user. É a **única rota que altera roles** de uma conta que já existe.
- **O próprio user** (`PUT /api/auth/me`): muda nome, email e senha, mas não as roles. Para trocar a senha, precisa mandar a senha atual (`currentPassword`). Sem ela, ou com ela errada, a API devolve `400 InvalidCurrentPassword`.
- **Admin** (`PUT /api/users/{id}`): muda nome, email e senha de qualquer user, sem pedir a senha atual. Também não mexe em roles.

Só admin chega às rotas que aceitam qualquer role, então o `UserService` não precisa checar quem está dando cada uma. No cadastro público, o `RegisterRequest` valida a role e o `AuthService` confere de novo antes de criar a conta. A ideia antiga de um `ErrorCode.RoleNotAllowed` foi descartada.

## Sempre existe pelo menos um admin

`PUT /api/users/{id}/roles` (tirando a role `admin`) e `DELETE /api/users/{id}` devolvem `409 LastAdmin` quando o user é o único admin. A checagem fica no `UserService` (`IsLastAdminAsync`).

Limite conhecido: dois admins tirando o admin um do outro ao mesmo tempo podem passar pela checagem. Isso é aceitável por enquanto.

## Primeiro admin

O cadastro público nunca cria admin, então o primeiro admin vai direto no banco.

- **Local (Docker):** o user `admin@admin.com`, com senha `admin`, é inserido na mão no Postgres. A senha é curta demais para a validação do cadastro, mas o login aceita.
- **Deploy:** um script (Python) vai criar o primeiro admin direto no banco. Ainda não existe.

## Pendências

- [ ] **Script do primeiro admin** para o deploy.
- [ ] **Auditoria:** preencher "quem criou/alterou" (`createdBy`/`updatedBy`) na `BaseEntity`.
- [ ] **Admin revogando sessões de um user:** ver `Docs/autenticacao.md`.
