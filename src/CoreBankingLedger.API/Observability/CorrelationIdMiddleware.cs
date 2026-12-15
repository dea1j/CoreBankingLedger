using System.Diagnostics;
using Serilog.Context;

namespace CoreBankingLedger.API.Observability;

public sealed class CorrelationIdMiddleware
{
    public const string HeaderName = "X-Correlation-Id";
    public const string LogPropertyName = "CorrelationId";
    public const int MaxLength = 128;

    private readonly RequestDelegate _next;

    public CorrelationIdMiddleware(RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(next);
        _next = next;
    }

    public async Task InvokeAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var correlationId = ResolveCorrelationId(httpContext);

        httpContext.Items[HeaderName] = correlationId;
        httpContext.Response.Headers[HeaderName] = correlationId;
        httpContext.Response.OnStarting(() =>
        {
            httpContext.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        Activity.Current?.SetTag("correlation.id", correlationId);

        using (LogContext.PushProperty(LogPropertyName, correlationId))
        {
            await _next(httpContext);
        }
    }

    public static bool IsValidCorrelationId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxLength)
        {
            return false;
        }

        foreach (var ch in value)
        {
            // Restrict to printable ASCII (0x20..0x7E) to prevent CR/LF log forging and control character injection.
            if (ch < 0x20 || ch > 0x7E)
            {
                return false;
            }
        }

        var trimmed = value.Trim();
        return trimmed.Length is > 0 and <= MaxLength;
    }

    private static string ResolveCorrelationId(HttpContext httpContext)
    {
        if (httpContext.Request.Headers.TryGetValue(HeaderName, out var headerValues))
        {
            foreach (var rawValue in headerValues)
            {
                if (IsValidCorrelationId(rawValue))
                {
                    return rawValue!.Trim();
                }
            }
        }

        var fallback = Activity.Current?.Id ?? httpContext.TraceIdentifier;
        return IsValidCorrelationId(fallback)
            ? fallback.Trim()
            : Guid.NewGuid().ToString("N");
    }
}
