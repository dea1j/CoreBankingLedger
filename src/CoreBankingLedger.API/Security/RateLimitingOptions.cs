namespace CoreBankingLedger.API.Security;

public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";
    public const string WritePolicyName = "ledger-write";

    public bool Enabled { get; set; } = true;

    public int PermitLimit { get; set; } = 100;

    public int WindowSeconds { get; set; } = 60;

    public int QueueLimit { get; set; }
}
