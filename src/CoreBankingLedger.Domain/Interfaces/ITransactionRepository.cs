namespace CoreBankingLedger.Domain;

public interface ITransactionRepository
{
    void Add(Entities.Transaction transaction);
    Task<Entities.Transaction?> GetByReferenceAsync(string reference, CancellationToken cancellationToken = default);
}