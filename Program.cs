using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ticketing_platform.Common;
using ticketing_platform.Common.Telemetry;
using ticketing_platform.Data;
using ticketing_platform.Data.Security;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services;
using ticketing_platform.Services.Caching;
using ticketing_platform.Services.HoldExpiry;
using ticketing_platform.Services.Locking;
using ticketing_platform.Services.Payments;
using ticketing_platform.Services.RateLimiting;
using ticketing_platform.Services.SeatChanges;
using ticketing_platform.Services.Security;
using ticketing_platform.Services.Storage;
using ticketing_platform.Services.WaitingQueue;

var builder = WebApplication.CreateBuilder(args);

// Traces, metrics and logs to the OpenTelemetry Collector (docker-compose). See Docs/observabilidade.md.
builder.AddTelemetry();

var databaseSettings = builder.Configuration
    .GetSection(DatabaseSettings.SectionName)
    .Get<DatabaseSettings>();

if (string.IsNullOrWhiteSpace(databaseSettings?.Host) ||
    string.IsNullOrWhiteSpace(databaseSettings.Name) ||
    string.IsNullOrWhiteSpace(databaseSettings.Username))
{
    throw new InvalidOperationException("Database settings are not configured.");
}

if (databaseSettings.MaxPoolSize < 1)
{
    throw new InvalidOperationException("Database:MaxPoolSize must be positive.");
}

// Row-level security on bookings, booking_items and payments: every connection of a request runs as the app role with
// the caller (RowLevelSecurityInterceptor). Not at design time, so `dotnet ef` migrates as the owner. See Docs/rate-limit-e-rls.md.
builder.Services.AddScoped<DbAccessContext>();
builder.Services.AddScoped<RowLevelSecurityInterceptor>();
builder.Services.AddDbContext<AppDbContext>((services, options) =>
{
    options
        .UseNpgsql(databaseSettings.ToConnectionString())
        .UseSnakeCaseNamingConvention();

    if (!EF.IsDesignTime)
    {
        options.AddInterceptors(services.GetRequiredService<RowLevelSecurityInterceptor>());
    }
});

builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IRoleRepository, RoleRepository>();
builder.Services.AddScoped<ISessionRepository, SessionRepository>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IVenueRepository, VenueRepository>();
builder.Services.AddScoped<IVenueService, VenueService>();
builder.Services.AddScoped<IEventRepository, EventRepository>();
builder.Services.AddScoped<ITicketRepository, TicketRepository>();
builder.Services.AddScoped<ITicketService, TicketService>();
builder.Services.AddOptions<TicketSettings>()
    .BindConfiguration(TicketSettings.SectionName)
    .Validate(
        settings => settings.MinPrice >= TicketSettings.ProviderMinimumCharge,
        $"Tickets:MinPrice must be at least {TicketSettings.ProviderMinimumCharge} (Stripe's minimum charge in BRL).")
    .ValidateOnStart();
builder.Services.AddOptions<BookingSettings>()
    .BindConfiguration(BookingSettings.SectionName)
    .Validate(
        settings => settings.HoldMinutes >= BookingSettings.MinHoldMinutes,
        $"Bookings:HoldMinutes must be at least {BookingSettings.MinHoldMinutes} (the checkout needs a minute left to pay).")
    .ValidateOnStart();
builder.Services.AddScoped<IBookingRepository, BookingRepository>();
builder.Services.AddScoped<IBookingService, BookingService>();

// Ticket lock in Redis, in front of the database; fails open to PostgreSQL. See Docs/eventos-e-reservas.md.
builder.Services.AddRedis(builder.Configuration);
builder.Services.AddTicketLock();

// Per-user rate limit on sensitive routes (the limit per IP is the load balancer's). Fails open. See Docs/rate-limit-e-rls.md.
builder.Services.AddOptions<RateLimitSettings>()
    .BindConfiguration(RateLimitSettings.SectionName)
    .Validate(settings => settings.IsValid(), "Every RateLimiting policy needs a positive PermitLimit and WindowSeconds.")
    .ValidateOnStart();
builder.Services.AddSingleton<IUserRateLimiter, RedisUserRateLimiter>();
builder.Services.AddScoped<BookingHolds>();

// Virtual waiting queue in front of the reserve: at most N buyers at once, the rest wait in line in Redis. Behind
// Features:WaitingQueue; fails open. See Docs/fila-virtual.md.
builder.Services.AddWaitingQueue(builder.Configuration);

// Seat changes streamed by SSE; through the RabbitMQ fanout exchange when Features:RabbitMq is on, in memory otherwise.
// See Docs/assentos-em-tempo-real.md.
builder.Services.AddSeatChanges(builder.Configuration);

// Proactive hold expiry: a waiting queue with a TTL and a dead-letter exchange in RabbitMQ when Features:RabbitMq is
// on; only the lazy expiration otherwise. See Docs/expiracao-do-hold.md.
builder.Services.AddHoldExpiry(builder.Configuration);

// Uploads straight from the client to an S3-compatible bucket (Cloudflare R2; a dev bucket locally) with presigned URLs;
// the files are read publicly, without expiry. Without the Storage section only the uploads fail. See Docs/uploads.md.
builder.Services.AddFileStorage();

// Events, with the public reads cached in Redis when Features:Cache is on. See Docs/deploy.md.
builder.Services.AddEventService(builder.Configuration);

// Payments: the rules (PaymentService) only see IPaymentProvider; Stripe is the provider. See Docs/pagamentos.md.
builder.Services.AddOptions<StripeSettings>()
    .BindConfiguration(StripeSettings.SectionName)
    .Validate(settings => settings.IsValid(), "Stripe:PublishableKey (pk_), SecretKey (sk_) and WebhookSecret (whsec_) are required.")
    .ValidateOnStart();
builder.Services.AddSingleton<Stripe.IStripeClient>(sp =>
    new Stripe.StripeClient(sp.GetRequiredService<IOptions<StripeSettings>>().Value.SecretKey));
builder.Services.AddSingleton<IPaymentProvider, StripePaymentProvider>();
builder.Services.AddScoped<IPaymentRepository, PaymentRepository>();
builder.Services.AddScoped<IPaymentService, PaymentService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IPasswordHasher, BCryptPasswordHasher>();

var authSection = builder.Configuration.GetSection(AuthSettings.SectionName);
builder.Services.Configure<AuthSettings>(authSection);
var authSettings = authSection.Get<AuthSettings>() ?? new AuthSettings();

// A front-end on another site calls the API from the browser with the session cookie: only the origins listed in
// Cors:AllowedOrigins (none by default), and CrossSiteRequestGuard refuses writes from any other site. See Docs/autenticacao.md.
var corsSettings = builder.Configuration.GetSection(CorsSettings.SectionName).Get<CorsSettings>() ?? new CorsSettings();
builder.Services.AddOptions<CorsSettings>()
    .BindConfiguration(CorsSettings.SectionName)
    .Validate(settings => settings.IsValid(), "Every Cors:AllowedOrigins entry must be an origin like https://app.example.com (no path or wildcard).")
    .ValidateOnStart();
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .WithOrigins(corsSettings.NormalizedOrigins())
    .AllowCredentials()
    .AllowAnyHeader()
    .AllowAnyMethod()
    .WithExposedHeaders("Location", "Retry-After")
    .SetPreflightMaxAge(TimeSpan.FromMinutes(10))));

// The keys that encrypt the auth cookie live in the database. Otherwise a restart (or a second
// instance) would use new keys and every user would be logged out.
builder.Services
    .AddDataProtection()
    .SetApplicationName("ticketing-platform")
    .PersistKeysToDbContext<AppDbContext>();

builder.Services.AddScoped<SessionCookieEvents>();
builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "ticketing.session";
        options.Cookie.HttpOnly = true;
        // Lax by default; None when the front-end is on another site (Auth:CookieSameSite).
        options.Cookie.SameSite = authSettings.CookieSameSite;
        // Plain http is only allowed in development, so the "http" launch profile keeps working.
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;

        // Absolute expiration: the session ends SessionLifetime after login, however much it's used.
        options.ExpireTimeSpan = authSettings.SessionLifetime;
        options.SlidingExpiration = false;

        // Checks the session in the database on every request and answers 401/403 as ErrorResponse.
        options.EventsType = typeof(SessionCookieEvents);
    });

// Every route needs a logged-in user unless it has [AllowAnonymous], so a new controller is closed by default.
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
    .AddPolicy(AuthorizationPolicies.AdminOnly, policy => policy.RequireRole(Role.Names.Admin))
    .AddPolicy(AuthorizationPolicies.AdminOrOrganizer, policy => policy.RequireRole(Role.Names.Admin, Role.Names.Organizer));

builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
// Required by UseExceptionHandler(); GlobalExceptionHandler writes the actual response.
builder.Services.AddProblemDetails();

builder.Services
    .AddControllers()
    .ConfigureApiBehaviorOptions(options =>
    {
        // Validation errors use the same ErrorResponse body as every other error.
        options.InvalidModelStateResponseFactory = context =>
        {
            var errors = context.ModelState
                .Where(entry => entry.Value is { Errors.Count: > 0 })
                .ToDictionary(
                    entry => JsonNamingPolicy.CamelCase.ConvertName(entry.Key),
                    entry => entry.Value!.Errors.Select(e => e.ErrorMessage).ToArray());

            return new BadRequestObjectResult(ErrorResponse.From(ErrorCode.InvalidParameters, errors));
        };
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    options.IncludeXmlComments(Path.Combine(AppContext.BaseDirectory, xmlFile));
});

var app = builder.Build();

app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseCors();
app.UseCrossSiteRequestGuard();

app.UseAuthentication();
app.UseRowLevelSecurity();
app.UseAuthorization();

app.MapControllers();

app.Run();

/// <summary>Exposed so integration tests can host the app with WebApplicationFactory.</summary>
public partial class Program;
