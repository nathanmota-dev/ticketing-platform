using Microsoft.EntityFrameworkCore;
using ticketing_platform.Data;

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
    options.UseNpgsql(databaseSettings.ToConnectionString()));

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();

app.Run();
