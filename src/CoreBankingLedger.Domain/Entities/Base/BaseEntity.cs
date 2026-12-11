namespace CoreBankingLedger.Domain.Entities.Base;

public abstract class BaseEntity : ImmutableEntity
{
    public DateTime? UpdatedAtUtc { get; protected set; }

    protected BaseEntity()
    {
    }

    protected void MarkAsModified()
    {
        UpdatedAtUtc = DateTime.UtcNow;
    }
}