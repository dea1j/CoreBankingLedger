using System.Globalization;
using System.Text.Json;
using CoreBankingLedger.API.Health;
using CoreBankingLedger.Application.Common.Telemetry;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Events;

namespace CoreBankingLedger.API.Observability;

public static class ObservabilityExtensions
{
    public const string ServiceName = "CoreBankingLedger.API";
    public const string LivenessEndpointPath = "/health/live";
    public const string ReadinessEndpointPath = "/health/ready";
    public const string ReadinessTag = "ready";

    private const string HealthJsonContentType = "application/json; charset=utf-8";
    private const string ConsoleOutputTemplate =
        "[{Timestamp:HH:mm:ss} {Level:u3}] [{CorrelationId}] {Message:lj}{NewLine}{Exception}";

    private static readonly string[] ReadinessTags = [ReadinessTag];
    private static readonly JsonSerializerOptions HealthJsonSerializerOptions = new(JsonSerializerDefaults.Web);

    public static WebApplicationBuilder AddObservability(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Host.UseSerilog(
            (context, services, loggerConfig) =>
            {
                loggerConfig
                    .MinimumLevel.Information()
                    .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
                    .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", LogEventLevel.Warning)
                    .ReadFrom.Configuration(context.Configuration)
                    .ReadFrom.Services(services)
                    .Enrich.FromLogContext()
                    .Enrich.WithProperty("Application", ServiceName)
                    .Enrich.With<SensitiveDataRedactionEnricher>()
                    .Destructure.With<SensitiveDataDestructuringPolicy>()
                    .WriteTo.Console(
                        formatProvider: CultureInfo.InvariantCulture,
                        outputTemplate: ConsoleOutputTemplate);
            },
            preserveStaticLogger: true);

        builder.Services
            .AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(
                serviceName: ServiceName,
                serviceVersion: typeof(ObservabilityExtensions).Assembly.GetName().Version?.ToString() ?? "1.0.0"))
            .WithTracing(tracing => tracing
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddSource(LedgerMetrics.ActivitySourceName))
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddMeter(LedgerMetrics.MeterName));

        builder.Services
            .AddHealthChecks()
            .AddCheck<PostgresReadinessHealthCheck>(
                PostgresReadinessHealthCheck.CheckName,
                tags: ReadinessTags);

        return builder;
    }

    public static WebApplication UseObservability(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseMiddleware<CorrelationIdMiddleware>();

        app.UseSerilogRequestLogging(options =>
        {
            options.Logger = app.Services.GetService<Serilog.ILogger>();
            options.MessageTemplate =
                "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms";

            options.GetLevel = (httpContext, _, ex) =>
            {
                if (ex is not null || httpContext.Response.StatusCode >= StatusCodes.Status500InternalServerError)
                {
                    return IsHealthEndpoint(httpContext.Request.Path) && ex is null
                        ? LogEventLevel.Debug
                        : LogEventLevel.Error;
                }

                if (IsHealthEndpoint(httpContext.Request.Path))
                {
                    return LogEventLevel.Debug;
                }

                return httpContext.Response.StatusCode >= StatusCodes.Status400BadRequest
                    ? LogEventLevel.Warning
                    : LogEventLevel.Information;
            };

            options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
            {
                diagnosticContext.Set("RequestHost", httpContext.Request.Host.Value ?? string.Empty);

                if (httpContext.Items.TryGetValue(CorrelationIdMiddleware.HeaderName, out var correlationId)
                    && correlationId is string correlationIdValue
                    && !string.IsNullOrWhiteSpace(correlationIdValue))
                {
                    diagnosticContext.Set(CorrelationIdMiddleware.LogPropertyName, correlationIdValue);
                }
            };
        });

        return app;
    }

    public static WebApplication MapHealthCheckEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapHealthChecks(LivenessEndpointPath, new HealthCheckOptions
        {
            Predicate = _ => false,
            ResponseWriter = WriteHealthCheckResponseAsync
        }).AllowAnonymous();

        app.MapHealthChecks(ReadinessEndpointPath, new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains(ReadinessTag, StringComparer.OrdinalIgnoreCase),
            ResponseWriter = WriteHealthCheckResponseAsync
        }).AllowAnonymous();

        return app;
    }

    private static bool IsHealthEndpoint(PathString path) =>
        path.StartsWithSegments(LivenessEndpointPath, StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments(ReadinessEndpointPath, StringComparison.OrdinalIgnoreCase);

    private static Task WriteHealthCheckResponseAsync(HttpContext httpContext, HealthReport report)
    {
        var payload = new HealthCheckResponse(
            Status: report.Status.ToString(),
            TotalDurationMs: Math.Round(report.TotalDuration.TotalMilliseconds, 2, MidpointRounding.AwayFromZero),
            Checks: report.Entries
                .Select(entry => new HealthCheckEntryResponse(
                    Name: entry.Key,
                    Status: entry.Value.Status.ToString(),
                    Description: entry.Value.Description ?? string.Empty,
                    DurationMs: Math.Round(entry.Value.Duration.TotalMilliseconds, 2, MidpointRounding.AwayFromZero)))
                .ToArray());

        httpContext.Response.ContentType = HealthJsonContentType;
        return httpContext.Response.WriteAsJsonAsync(
            payload,
            HealthJsonSerializerOptions,
            contentType: HealthJsonContentType,
            cancellationToken: httpContext.RequestAborted);
    }

    private sealed record HealthCheckResponse(
        string Status,
        double TotalDurationMs,
        IReadOnlyList<HealthCheckEntryResponse> Checks);

    private sealed record HealthCheckEntryResponse(
        string Name,
        string Status,
        string Description,
        double DurationMs);
}
