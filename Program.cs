using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ticketing_platform.Common;
using ticketing_platform.Data;
using ticketing_platform.DTOs;
using ticketing_platform.Repositories;
using ticketing_platform.Services;
using ticketing_platform.Services.Security;

var builder = WebApplication.CreateBuilder(args);

var databaseSettings = builder.Configuration
    .GetSection(DatabaseSettings.SectionName)
    .Get<DatabaseSettings>();

if (string.IsNullOrWhiteSpace(databaseSettings?.Host) ||
    string.IsNullOrWhiteSpace(databaseSettings.Name) ||
    string.IsNullOrWhiteSpace(databaseSettings.Username))
{
    throw new InvalidOperationException("Database settings are not configured.");
}

builder.Services.AddDbContext<AppDbContext>(options =>
    options
        .UseNpgsql(databaseSettings.ToConnectionString())
        .UseSnakeCaseNamingConvention());

builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IRoleRepository, RoleRepository>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddSingleton<IPasswordHasher, BCryptPasswordHasher>();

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

app.UseAuthorization();

app.MapControllers();

app.Run();

/// <summary>Exposed so integration tests can host the app with WebApplicationFactory.</summary>
public partial class Program;
