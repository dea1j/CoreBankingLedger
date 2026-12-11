using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CoreBankingLedger.Infrastructure.Persistence.Repositories;

public class TransactionRepository : ITransactionRepository
{
    private readonly BankingDbContext _dbContext;

    public TransactionRepository(BankingDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        _dbContext = dbContext;
    }

    public void Add(Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        _dbContext.Transactions.Add(transaction);
    }

    public Task<Transaction?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return _dbContext.Transactions
            .AsNoTracking()
            .Include(t => t.LedgerEntries)
            .FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
    }

    public Task<Transaction?> GetByReferenceAsync(string reference, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);

        return _dbContext.Transactions
            .AsNoTracking()
            .Include(t => t.LedgerEntries)
            .FirstOrDefaultAsync(t => t.Reference == reference, cancellationToken);
    }
}
