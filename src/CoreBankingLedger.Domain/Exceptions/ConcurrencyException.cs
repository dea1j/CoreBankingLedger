namespace CoreBankingLedger.Domain.Exceptions;

public class ConcurrencyException : Exception
{
    public Guid EntityId { get; }

    public ConcurrencyException(Guid entityId)
        : base(BuildMessage(entityId))
    {
        EntityId = entityId;
    }

    public ConcurrencyException(Guid entityId, Exception innerException)
        : base(BuildMessage(entityId), innerException)
    {
        EntityId = entityId;
    }

    private static string BuildMessage(Guid entityId) =>
        $"Concurrency conflict detected for entity {entityId}. The record has been modified by another transaction.";
}