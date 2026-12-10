namespace CoreBankingLedger.Domain.Entities.Base;

public abstract class ImmutableEntity
{
    public Guid Id { get; protected set; }
    public DateTime CreatedAtUtc { get; protected set; }

    protected ImmutableEntity()
    {
        Id = Guid.NewGuid();
        CreatedAtUtc = DateTime.UtcNow;
    }
}
