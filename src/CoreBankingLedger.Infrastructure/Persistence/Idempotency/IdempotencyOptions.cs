namespace CoreBankingLedger.Infrastructure.Persistence.Idempotency;

public sealed class IdempotencyOptions
{
    public TimeSpan DefaultTtl { get; set; } = TimeSpan.FromHours(24);

    public TimeSpan InFlightWaitTimeout { get; set; } = TimeSpan.FromMilliseconds(2000);

    public TimeSpan MinPollInterval { get; set; } = TimeSpan.FromMilliseconds(25);

    public TimeSpan MaxPollInterval { get; set; } = TimeSpan.FromMilliseconds(50);
}
