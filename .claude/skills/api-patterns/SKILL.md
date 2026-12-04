---
name: api-patterns
description: Conventions of the ticketing-platform API (ASP.NET Core 10). Load before adding or changing an endpoint, controller, service, repository, DTO, model, error code, migration or test, so new code matches the existing layers, Swagger docs, status codes and error format without searching the codebase.
---

# ticketing-platform API patterns

Follow these rules for every new or changed endpoint. The reference implementation is the
users CRUD (`Controllers/UsersController.cs`) and auth (`Controllers/AuthController.cs`).

## Layout and request flow

```
Controller  ->  Service  ->  Repository  ->  AppDbContext (EF Core, PostgreSQL)
   HTTP         rules,        queries,
   only         ServiceResult SaveChanges
```

| Folder | Holds |
|---|---|
| `Controllers/` | One controller per resource, all inherit `ApiControllerBase`. |
| `Services/` | `IXService` + `XService` business rules. `Services/Security/` holds hashing, cookie events, claims, auth settings. |
| `Repositories/` | `IXRepository` + `XRepository` data access. |
| `Models/` | EF entities. |
| `DTOs/` | Request/response classes, one file per feature (`UserDtos.cs`, `AuthDtos.cs`). Also `ErrorResponse`, `PagedResponse<T>`. |
| `Common/` | `ErrorCode`, `ErrorCatalog`, `ServiceResult`, `GlobalExceptionHandler`, small helpers (`EmailNormalizer`). |
| `Data/` | `AppDbContext`, settings, `Migrations/`. |
| `Docs/` | Design notes in Portuguese (`autenticacao.md`, `roles-e-autorizacao.md`, `eventos-e-reservas.md`). |
| `tests/TicketingPlatform.Tests/` | xUnit + Moq, mirrors the folders above. |

Namespaces follow folders under the root `ticketing_platform` (e.g. `ticketing_platform.Services.Security`).
Every new service/repository is registered in `Program.cs` as **scoped** (`AddScoped<IX, X>()`).

## Controllers

```csharp
/// <summary>
/// Create, read, update and delete events.
/// </summary>
[Route("api/events")]
[Tags("Events")]
public sealed class EventsController(IEventService eventService) : ApiControllerBase
{
    /// <summary>
    /// Gets an event by id.
    /// </summary>
    /// <param name="id">Event id.</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The event.</response>
    /// <response code="404">No event with this id (<c>EventNotFound</c>).</response>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<EventResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<EventResponse>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var result = await eventService.GetByIdAsync(id, cancellationToken);
        return FromResult(result, ev => Ok(ev));
    }
}
```

Rules:
- `sealed`, primary constructor, inherit `ApiControllerBase` (it adds `[ApiController]` and `[Produces("application/json")]`).
- Explicit route `api/<plural-resource>` and a `[Tags("...")]` for Swagger grouping. Use route constraints (`{id:guid}`).
- Actions are thin: call one service method, then `FromResult(result, onSuccess)`. No business logic, no try/catch.
- Use `Error(ErrorCode.X)` (from `ApiControllerBase`) to answer an error directly.
- Always take a `CancellationToken` and pass it down.
- Bodies use `[FromBody]`, query strings use a `[FromQuery] XQuery` DTO.
- Success results: `Ok(x)` 200, `CreatedAtAction(nameof(GetById), new { id }, x)` 201, `NoContent()` 204. When the GET route of the new resource is one the caller can't read, answer `StatusCode(StatusCodes.Status201Created, x)` without `Location` (e.g. `POST /api/auth/register`).
- Auth: a fallback policy in `Program.cs` makes **every route require login by default**.
  - Public routes need `[AllowAnonymous]`, and `AuthorizationAttributesTests` lists the allowed ones: update it when you open a route on purpose.
  - Admin-only routes use `[Authorize(Policy = AuthorizationPolicies.AdminOnly)]` (on the controller when all its routes are admin-only).
  - Routes for admins and organizers use `AuthorizationPolicies.AdminOrOrganizer`. Ownership ("an organizer only changes what they created") can't be an attribute: the controller builds the caller with `SessionClaims.GetCurrentUser(User)` (answer `Error(ErrorCode.Unauthorized)` when it's null), passes it to the service, and the service checks `caller.CanManage(ownerId)` and returns `ErrorCode.Forbidden` (403, not 404: the resource is public). See `VenuesController` / `VenueService`.
  - Keep `[Authorize]` on logged-in routes anyway, to make them explicit.
  - Read the caller with `SessionClaims.GetUserId(User)` / `GetSessionId(User)`.
  - Sensitive logged-in routes (reserve, joining the waiting queue) get `[UserRateLimit(RateLimitPolicies.X)]` (`Controllers/Filters/`), with the policy's limit in `RateLimitSettings`, and document `429` (`<c>TooManyRequests</c>`).
- Public reads that are the same for every anonymous caller (event and venue reads) get `[EdgeCache(EdgeCacheAttribute.XSeconds)]` (`Controllers/Filters/`), so the CDN caches them for that TTL (`Docs/borda.md`). Never on anything that changes in real time (seat map, stream) or depends on the caller; a new cached path also goes in the cached location of `infra/local/nginx/nginx.conf.template` and in `local.public_reads` of `infra/terraform/edge/main.tf`.
- The controller is the only layer that touches `HttpContext` (sign-in/out, IP, headers).

## Swagger documentation (required on every action)

Swagger reads the XML comments (`GenerateDocumentationFile` in the csproj; warnings 1591/1573 are muted).
Each action needs:
- `<summary>`: one or two sentences, what it does plus any side effect (e.g. "revokes every session").
- `<param>` for each parameter. `cancellationToken` gets an empty one.
- One `<response code="...">` per status code. For errors, name the error code in `<c>...</c>`: `Invalid fields (<c>InvalidParameters</c>).`
- One `[ProducesResponseType]` per status, matching the `<response>` list: `ProducesResponseType<TDto>(...)` for success bodies, `ProducesResponseType<ErrorResponse>(...)` for errors, plain `ProducesResponseType(204)` when there's no body.
- Every route that needs login documents `401` (`<c>Unauthorized</c>`). Routes behind a role policy also document `403` (`<c>Forbidden</c>`).
- List the `<response>` and `[ProducesResponseType]` entries in ascending status order.

The controller class gets a `<summary>` too. Comments are written in English.

## Status codes and errors

Error body (`DTOs/ErrorResponse.cs`), the same for every error:

```json
{ "code": "UserNotFound", "message": "User not found.", "errors": { "email": ["..."] } }
```

`errors` only appears for `InvalidParameters`. It's filled automatically from DataAnnotations
by the `InvalidModelStateResponseFactory` in `Program.cs` (camelCase field names).

| Status | When | Error codes |
|---|---|---|
| 200 | GET, PUT, login | |
| 201 | POST that creates, with `Location` (without it when the caller can't read the resource) | |
| 204 | DELETE, logout | |
| 400 | Validation or bad references | `InvalidParameters`, `InvalidRoles`, `InvalidCurrentPassword`, `InvalidVenue`, `InvalidSection`, `InvalidTicketBatch`, `InvalidTickets`, `InvalidWebhookSignature` |
| 401 | No valid session, wrong credentials | `Unauthorized`, `InvalidCredentials` |
| 403 | Logged in but not allowed | `Forbidden` |
| 403 | Not the owner of the resource (checked in the service) | `Forbidden` |
| 404 | Resource missing (soft-deleted counts as missing; so does a draft event the caller can't see) | `UserNotFound`, `VenueNotFound`, `VenueSectionNotFound`, `EventNotFound`, `BookingNotFound` (also for another user's booking: it's private) |
| 409 | Conflicts with existing data or the resource's status | `EmailAlreadyInUse`, `Conflict`, `LastAdmin`, `SectionNameInUse`, `LastVenueSection`, `VenueHasUpcomingEvents`, `InvalidEventStatus`, `EventAlreadyStarted`, `EventHasNoTickets`, `SectionCapacityExceeded`, `EventHasTickets`, `SectionHasTickets`, `TicketsUnavailable`, `InvalidBookingStatus`, `BookingExpired`, `BookingBelowMinimumCharge`, `HoldTooShort`, `PaymentInProgress` |
| 429 | Over the per-user rate limit (`[UserRateLimit]`), with `Retry-After` | `TooManyRequests` |
| 500 | Unexpected exception | `InternalError` |
| 502 | The payment provider failed (nothing charged or cancelled; retry). On the webhook, Stripe retries | `PaymentProviderUnavailable` |

Adding an error:
1. Add it to `Common/ErrorCode.cs` with a `<summary>`, in the right range: `1xxx` generic, `2xxx` users, `3xxx` auth, `4xxx` venues, `5xxx` events, `6xxx` tickets, `7xxx` bookings, `8xxx` payments. Start a new thousand for a new domain.
2. Map it in `Common/ErrorCatalog.cs` to a status and a short English message. The catalog is the only place that knows the HTTP status.
3. `ErrorCatalogTests` checks every code has an entry.

Other sources of errors (no code needed in controllers):
- `GlobalExceptionHandler`: unique-constraint race or `DbUpdateConcurrencyException` (a `xmin` row version changed) → `409 Conflict`; anything else → `500 InternalError` (logged, message never sent).
- `SessionCookieEvents`: missing/revoked session → `401 Unauthorized`; access denied → `403 Forbidden`. Never a redirect.

## Services

```csharp
public sealed class EventService(IEventRepository eventRepository, ILogger<EventService> logger) : IEventService
{
    public async Task<ServiceResult<EventResponse>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var ev = await eventRepository.GetByIdAsync(id, cancellationToken);
        return ev is null
            ? ServiceResult<EventResponse>.Failure(ErrorCode.EventNotFound)
            : ServiceResult<EventResponse>.Success(EventResponse.From(ev));
    }
}
```

- Expected failures return `ServiceResult.Failure(ErrorCode.X)` / `ServiceResult<T>.Failure(...)`; never throw for them. Exceptions are only for bugs and infrastructure errors.
- Services return DTOs, never entities, and never reference HTTP types.
- The interface documents each method with `<summary>` listing the error codes it can fail with: `Fails with <see cref="ErrorCode.UserNotFound"/>.`
- Normalize input before use (`EmailNormalizer.Normalize`, `Trim()`).
- Log state changes with structured ids: `logger.LogInformation("User {UserId} created", user.Id);`. Never log passwords, hashes, cookies or emails of failed logins.
- Logs, HTTP and database calls already reach OpenTelemetry (`Common/Telemetry/TelemetryExtensions.cs`). Count business events in `Common/Telemetry/TicketingMetrics.cs` (inject it, add a method per event) and never tag a metric with ids: every distinct value is a new time series. Assert counters with `MetricCollector<long>` and `TestMeterFactory` (see `BookingServiceTests`).
- A change that frees or takes a seat ticket announces it after the commit with `ISeatChangePublisher.Publish(SeatChange.ForSeats(...))` (`Services/SeatChanges/`), never before: it's best effort, never throws or waits, and the SSE clients apply it to the seat map (see `BookingService.ReserveAsync`, `BookingHolds.ReleaseAsync`). RabbitMQ is only the transport between instances, behind `Features:RabbitMq`.
- Reuse other services instead of duplicating rules (e.g. `AuthService.RegisterAsync` calls `IUserService.CreateAsync`).
- Changes that affect who the user is (roles, email, password, delete) must revoke sessions with `ISessionRepository.RevokeAllForUserAsync` before the `SaveChangesAsync`. When the user changes their own data, use `RevokeOthersForUserAsync` to keep the current session, and have the controller re-issue its cookie.

## Repositories

- Interface with a `<summary>` per method; the class is `sealed` and takes `AppDbContext` in the primary constructor.
- Reads return entities or null; list reads use `AsNoTracking()`, stable ordering (`OrderBy(...).ThenBy(u => u.Id)`) and return `(Items, Total)` for pagination.
- `Include` the navigations the DTO needs (e.g. `Include(u => u.Roles)`).
- Writes (`Add`, field changes, `MarkUpdated`) are only persisted by `SaveChangesAsync`. Several repositories share the scoped DbContext, so one `SaveChangesAsync` commits all of them together.
- Text search uses `EF.Functions.ILike` with `LikePattern.Contains(term)` (partial) or `LikePattern.Escape(term)` (exact, case-insensitive) from `Common/LikePattern.cs`.
- Bulk inserts (thousands of rows) skip the change tracker: `Database.ExecuteSqlAsync` with an interpolated `INSERT ... SELECT` (`uuidv7()`, `generate_series`), inside a transaction from the repository (`BeginTransactionAsync`). They run right away, not on `SaveChangesAsync` (see `TicketRepository`).
- Updates that must not race (e.g. holding a ticket) are one conditional SQL `UPDATE ... WHERE <still free>`; the service compares the affected rows with what it asked for and returns before the commit when they differ, so disposing the transaction rolls back (see `BookingRepository`). Rows many requests fight over take `FOR UPDATE SKIP LOCKED`, so a loser gives up at once instead of waiting on the row lock.
- Redis (`Services/Locking/`) only filters in front of PostgreSQL, never replaces it: the database keeps the final say, Redis errors are caught and the call fails open (`TicketLockResult.Unavailable`), and new Redis code uses no Lua: plain atomic commands (`INCR`, `SET NX`) or a `MULTI`/`EXEC` transaction from StackExchange.Redis (see `RedisUserRateLimiter`). The ticket lock's Lua scripts (`RedisTicketLockService`) predate this rule.
- Caches of public reads are a decorator of the service interface, chosen at startup by a `Features:*` flag (see `Services/Caching/CachedEventService` and `AddEventService`): cache only DTOs that are the same for every caller (never drafts or private data), invalidate after a successful change (DEL the item, INCR a version that is part of the list keys), bound what isn't invalidated with a TTL, use plain commands (no scripts), and fail open on `RedisException` and `RedisTimeoutException` (a timeout is not a `RedisException`; the load test found it, see `Docs/teste-de-carga.md`). Test it against `RedisFixture` with the inner service mocked (see `CachedEventServiceTests`).
- EF can't translate an `OrderBy` over a projection into a record/class constructor: project to an anonymous type, order, `ToListAsync`, then map (see `VenueRepository.GetRowSummariesAsync`).

## Models and database

- Entities that need audit and soft delete inherit `BaseEntity` (`CreatedAt`, `UpdatedAt`, `IsDeleted`, `DeletedAt`). `AppDbContext.SaveChangesAsync` fills the timestamps; don't set them by hand.
- Ids: `Guid Id { get; set; } = Guid.CreateVersion7();` (lookup tables like `Role` use fixed `int` ids seeded with `HasData`).
- Soft delete: `HasQueryFilter(e => !e.IsDeleted)` and set `IsDeleted = true` instead of removing. Unique indexes on soft-deleted tables use `.HasFilter("is_deleted = false")`. Children of a filtered entity get a matching filter (see `UserSession`).
- Configure each entity in `AppDbContext.OnModelCreating` (keys, max lengths, indexes, relationships). Tables and columns are snake_case automatically (`UseSnakeCaseNamingConvention`).
- Strings have explicit max lengths that match the DTO validation.
- Enums are stored as strings (`HasConversion<string>()`) and exposed in JSON as snake_case strings: put `[JsonConverter(typeof(JsonStringEnumConverter<T>))]` on the enum and `[JsonStringEnumMemberName("snake_case")]` on each member (see `VenueSectionType`).
- Row-level security: `bookings`, `booking_items` and `payments` only show the caller's rows (the API runs as the role `ticketing_app`, set by `Data/Security/RowLevelSecurityInterceptor`). A new table with a user's private data enables RLS and adds a policy in its migration (`Docs/rate-limit-e-rls.md`). A service that must touch every user's rows (like the payment webhook) calls `DbAccessContext.AsSystem()` only after authenticating the caller some other way, and before its first query. Public tables get no RLS.
- Migrations: `dotnet tool restore`, then `dotnet ef migrations add <PascalCaseName> --output-dir Data/Migrations`, review the `Up` method, `dotnet ef database update`.

## DTOs

```csharp
/// <summary>
/// Body of <c>POST /api/events</c>.
/// </summary>
public sealed class CreateEventRequest
{
    /// <example>Rock in Rio</example>
    [Required, StringLength(200)]
    public string Name { get; init; } = string.Empty;
}

/// <summary>
/// An event as returned by the API.
/// </summary>
public sealed class EventResponse
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }

    public static EventResponse From(Event ev) => new() { Id = ev.Id, Name = ev.Name };
}
```

- `sealed class`, `init` properties. Names: `CreateXRequest`, `UpdateXRequest`, `XQuery` (query string), `XResponse`.
- Rules that span fields (e.g. "required when type is X") go in `IValidatableObject.Validate` on the request, yielding `ValidationResult`s with the member name, so they come back as `InvalidParameters` like any other field error (see `VenueSectionRequest`).
- Requests: DataAnnotations for validation (`[Required]`, `[StringLength]`, `[EmailAddress]`, `[Range]`, `[MinLength]`), default `string.Empty` / `[]`, and an `<example>` tag on each property for Swagger. Use `<summary>` to explain non-obvious rules ("Between 8 and 72 characters (72 is the BCrypt limit).").
- Responses: `required` properties and a static `From(entity)` mapper. Never expose secrets (`PasswordHash`). Collections are sorted for stable output.
- Pagination: `XQuery` with `Page` (`[Range(1, int.MaxValue)]`, default 1) and `PageSize` (`[Range(1, 100)]`, default 20), answered with `PagedResponse<T>`.
- Unknown JSON fields are ignored, so a request DTO without a field is how you stop clients from setting it (e.g. `RegisterRequest` has no `Roles`).

## Tests

- `tests/TicketingPlatform.Tests/<Folder>/<Class>Tests.cs`, xUnit + Moq, no database.
- Exception: behavior that only a real PostgreSQL shows (conditional updates, races) goes in `Integration/` with `PostgresFixture` (Testcontainers, `postgres:18`, migrations applied) and `[DockerFact]`, which skips the test when Docker isn't available. Each simulated request gets its own `AppDbContext` (see `BookingConcurrencyTests`). Redis behavior (Lua scripts, TTL) uses `RedisFixture` (`redis:8`) the same way (see `RedisTicketLockServiceTests`). RabbitMQ behavior (fanout, queues, recovery) uses `RabbitMqFixture` (`rabbitmq:4-management`), whose management API shows queues, arguments and bindings (see `RabbitMqSeatChangesTests`).
- **Service tests** cover business rules: mock repositories, assert the result and `Verify` saves (`Times.Once` on success, `Times.Never` on failure).
- **Controller tests** only check the HTTP mapping: mock the service, assert the `ActionResult` type, status code and `ErrorResponse.Code`. For sign-in/out, put a mocked `IAuthenticationService` in `HttpContext.RequestServices`.
- Name tests `Method_Outcome_Condition` (`Create_FailsWithEmailAlreadyInUse_AndDoesNotSave`), group them with `// ---- Create ----` comments, and use `[Theory]` + `[InlineData]` for variations.
- Run `dotnet test` from the repository root.

## Checklist for a new endpoint

1. DTOs in `DTOs/<Feature>Dtos.cs` with validation and `<example>` tags.
2. Error codes in `ErrorCode` + `ErrorCatalog` if needed.
3. Entity + `AppDbContext` config + migration if the schema changes.
4. Repository interface/implementation; register it in `Program.cs`.
5. Service interface (documenting its error codes) and implementation returning `ServiceResult`; register it.
6. Controller action with full XML docs, one `ProducesResponseType` per status, and the right `[Authorize]` / policy / `[AllowAnonymous]` (routes need login by default).
7. Service and controller tests; `dotnet build` with no new warnings and `dotnet test` green.
8. Update `Docs/` when the behavior or a decision changes. Add manual test requests as a new folder in the Postman collection, not in `ticketing-platform.http`.
