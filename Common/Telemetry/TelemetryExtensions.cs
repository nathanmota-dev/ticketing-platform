using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using ticketing_platform.Services.HoldExpiry;
using ticketing_platform.Services.SeatChanges;

namespace ticketing_platform.Common.Telemetry;

public static class TelemetryExtensions
{
    /// <summary>Default service name; the <c>OTEL_SERVICE_NAME</c> environment variable overrides it.</summary>
    public const string ServiceName = "ticketing-api";

    /// <summary>
    /// Traces, metrics and logs through the OpenTelemetry SDK, sent by OTLP to the Collector in docker-compose
    /// (<c>OTEL_EXPORTER_OTLP_ENDPOINT</c>, default <c>http://localhost:4317</c>). When the Collector is down the
    /// exporter drops the data and the API keeps working.
    /// </summary>
    public static WebApplicationBuilder AddTelemetry(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<TicketingMetrics>();

        builder.Services
            .AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(ServiceName))
            .WithTracing(tracing => tracing
                // Headers and bodies are never recorded, so the session cookie stays out of the traces.
                .AddAspNetCoreInstrumentation(options =>
                    options.Filter = context => !context.Request.Path.StartsWithSegments("/api/health"))
                .AddHttpClientInstrumentation()
                // One span per query, with the SQL text (parameters as $1, never their values).
                .AddNpgsql()
                // One span per Redis command (the ticket lock scripts), using the IConnectionMultiplexer from DI.
                .AddRedisInstrumentation()
                // RabbitMQ.Client's own spans (publish and receive), with the trace context carried in the message
                // headers. The forwarders' spans link the publish to the request that made the seat change or the reserve.
                .AddSource(SeatChangeForwarder.ActivitySourceName)
                .AddSource(HoldExpiryForwarder.ActivitySourceName)
                .AddSource("RabbitMQ.Client.*"))
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter("Npgsql")
                .AddMeter(TicketingMetrics.MeterName))
            .WithLogging(_ => { }, (OpenTelemetryLoggerOptions options) =>
            {
                options.IncludeFormattedMessage = true;
                options.IncludeScopes = true;
            })
            .UseOtlpExporter();

        return builder;
    }
}
