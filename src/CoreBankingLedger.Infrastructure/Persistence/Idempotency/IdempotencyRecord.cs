namespace CoreBankingLedger.Infrastructure.Persistence.Idempotency;

public sealed class IdempotencyRecord
{
    public string Key { get; set; } = string.Empty;

    public string RequestPath { get; set; } = string.Empty;

    public string RequestHash { get; set; } = string.Empty;

    public int? StatusCode { get; set; }

    public string? ContentType { get; set; }

    public string? ResponseBody { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime ExpiresAtUtc { get; set; }
}
