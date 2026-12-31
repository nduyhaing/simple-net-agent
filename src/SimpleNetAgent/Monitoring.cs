using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace SimpleNetAgent;

/// <summary>
/// Sends traces, metrics and logs to an OpenTelemetry collector, such as the dashboard in compose.yaml. Off unless
/// OTEL_EXPORTER_OTLP_ENDPOINT is set. What people write and what models answer is never part of it.
/// </summary>
public static class Monitoring
{
    /// <summary>The name under which model calls and tool calls are reported.</summary>
    public const string Models = "SimpleNetAgent.Models";

    private const string Database = "Npgsql";

    public static void AddMonitoring(this WebApplicationBuilder builder)
    {
        if (string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"])) return;

        builder.Logging.AddOpenTelemetry(logs => logs.IncludeFormattedMessage = true);
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("simple-net-agent"))
            .WithTracing(traces => traces
                .AddSource(Models, Database)
                .AddAspNetCoreInstrumentation(options => options.Filter = http => http.Request.Path != "/healthz")
                .AddHttpClientInstrumentation())
            .WithMetrics(metrics => metrics
                .AddMeter(Models, Database)
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation())
            .UseOtlpExporter();
    }
}
