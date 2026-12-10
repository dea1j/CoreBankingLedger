using CoreBankingLedger.Domain.Entities;

namespace CoreBankingLedger.Domain.Interfaces;

public interface ITransactionRepository
{
    void Add(Transaction transaction);
    Task<Transaction?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<Transaction?> GetByReferenceAsync(string reference, CancellationToken cancellationToken = default);
}
