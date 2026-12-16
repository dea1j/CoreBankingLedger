namespace CoreBankingLedger.Application.Common.Interfaces;

public interface IAuditContextAccessor
{
    string? ActorId { get; }
    string? CorrelationId { get; }
}

public sealed class NullAuditContextAccessor : IAuditContextAccessor
{
    public static NullAuditContextAccessor Instance { get; } = new();

    private NullAuditContextAccessor()
    {
    }

    public string? ActorId => null;

    public string? CorrelationId => null;
}
