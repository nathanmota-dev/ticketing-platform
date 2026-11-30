# AGENTS.md

## Project

Ticketing platform for events, in the style of Ticketmaster: search events, view their details, and reserve and buy tickets. The target architecture (API gateway, search, event and booking services, virtual waiting queue) is in `README.md` and grows step by step. Today the API has users with roles, cookie-based login with sessions stored in the database (so they can be revoked), and role-based authorization: every route needs login by default and `/api/users` is admin only.

## Stack

- .NET 10 (ASP.NET Core, controllers) with Swagger
- PostgreSQL via Entity Framework Core (Npgsql, snake_case naming)
- Cookie authentication with sessions in PostgreSQL; BCrypt for passwords
- xUnit + Moq for tests
- Docker Compose for local PostgreSQL
- Planned: Redis, RabbitMQ, Elasticsearch, Stripe

## Commands

```bash
docker compose up -d                 # PostgreSQL
dotnet tool restore                  # dotnet-ef
dotnet ef database update            # apply migrations
dotnet run --launch-profile http     # API + Swagger at http://localhost:5158/swagger
dotnet test                          # tests
```

`appsettings.json` is not committed; copy `appsettings.json.template`.

## Skills

Read the matching skill before starting the task:

- **`.claude/skills/api-patterns/SKILL.md`**: before adding or changing an endpoint, controller, service, repository, DTO, model, error code, migration or test. It holds the project's layers, Swagger documentation rules, status codes, error format, DTO conventions and test style.
- **`.claude/skills/git-pr-conventions/SKILL.md`**: before naming a branch, writing a commit, or drafting a pull-request title or description.

Design notes and pending decisions are in `Docs/` (Portuguese).
