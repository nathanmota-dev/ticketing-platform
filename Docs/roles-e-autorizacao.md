# Roles de user e pendência de autorização

## Roles

As roles ficam em `Models/Role.cs` (`Role.Defined` e `Role.Names`). A migration `CreateUsersAndRoles` cadastra as três no banco.

| Id | Role | Para quem é |
|---|---|---|
| 1 | `admin` | Quem gerencia a plataforma inteira |
| 2 | `organizer` | Quem cria e gerencia eventos |
| 3 | `customer` | Quem busca eventos e compra ingresso |

- Um user pode ter mais de uma role (ex.: `["customer", "organizer"]`).
- No request, as roles vão por nome. A comparação ignora maiúsculas e minúsculas.
- A relação é N:N, pela tabela `user_roles`.

## Pendência: limitar quem pode dar cada role

**Hoje qualquer pessoa cria ou edita um user com qualquer role, inclusive `admin`.**

- `POST /api/users` e `PUT /api/users/{id}` só checam se o nome da role existe (`ResolveRolesAsync` em `Services/UserService.cs`).
- O login já existe (ver `Docs/autenticacao.md`), mas as rotas de `/api/users` ainda não exigem login nem checam a role de quem chama.
- Isso precisa estar fechado antes de a API ficar exposta.

### Onde mexer quando fizermos a autorização

1. **No controller:** `[Authorize]` e policies dizem quem pode chamar cada rota (ex.: só `admin` lista e apaga users).
2. **No service** (`CreateAsync` e `UpdateAsync`, onde as roles são resolvidas): receber quem está chamando e checar se essa pessoa pode dar as roles pedidas. Se não puder, devolver um erro novo no catálogo, algo como `ErrorCode.RoleNotAllowed`, com status 403.
   - A checagem tem que estar no service, não só no controller, porque depende do conteúdo do request (quais roles foram pedidas), não só da rota.

### Regras a decidir

- [ ] **Cadastro público:** só como `customer`, com a role fixa e o request sem poder escolher?
- [ ] **Admin:** pode criar users com qualquer role e alterar a role de qualquer um?
- [ ] **O próprio user editando o perfil:** pode mudar nome, email e senha, mas não as roles?
- [ ] **`organizer`:** dado só por admin, ou por um fluxo de "quero ser organizador" com aprovação?
- [ ] **Auditoria:** preencher "quem criou/alterou" (`createdBy`/`updatedBy`) na `BaseEntity` quando houver login.
