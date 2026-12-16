using System.Diagnostics;
using System.Security.Claims;
using CoreBankingLedger.API.Observability;
using CoreBankingLedger.Application.Common.Interfaces;

namespace CoreBankingLedger.API.Security;

public sealed class HttpAuditContextAccessor : IAuditContextAccessor
{
    public const int MaxAuditValueLength = 128;

    private static readonly string[] ActorClaimTypes =
    [
        "sub",
        ClaimTypes.NameIdentifier,
        "client_id",
        "azp"
    ];

    private readonly IHttpContextAccessor _httpContextAccessor;

    public HttpAuditContextAccessor(IHttpContextAccessor httpContextAccessor)
    {
        ArgumentNullException.ThrowIfNull(httpContextAccessor);
        _httpContextAccessor = httpContextAccessor;
    }

    public string? ActorId => ResolveActorId(_httpContextAccessor.HttpContext);

    public string? CorrelationId => ResolveCorrelationId(_httpContextAccessor.HttpContext);

    public static string? ResolveActorId(HttpContext? httpContext)
    {
        var user = httpContext?.User;
        if (user?.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        foreach (var claimType in ActorClaimTypes)
        {
            var value = user.FindFirst(claimType)?.Value;
            var normalized = NormalizeAndBound(value);
            if (normalized is not null)
            {
                return normalized;
            }
        }

        return null;
    }

    public static string? ResolveCorrelationId(HttpContext? httpContext)
    {
        if (httpContext is null)
        {
            return NormalizeAndBound(Activity.Current?.Id);
        }

        if (httpContext.Items.TryGetValue(CorrelationIdMiddleware.HeaderName, out var correlationItem)
            && correlationItem is string correlationId)
        {
            var normalizedItem = NormalizeAndBound(correlationId);
            if (normalizedItem is not null)
            {
                return normalizedItem;
            }
        }

        return NormalizeAndBound(Activity.Current?.Id ?? httpContext.TraceIdentifier);
    }

    private static string? NormalizeAndBound(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= MaxAuditValueLength
            ? trimmed
            : trimmed[..MaxAuditValueLength];
    }
}
