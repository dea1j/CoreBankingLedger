using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CoreBankingLedger.Infrastructure.Persistence.Repositories;

public class LedgerEntryRepository : ILedgerEntryRepository
{
    private const int MaxPageSize = 200;

    private readonly BankingDbContext _dbContext;

    public LedgerEntryRepository(BankingDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyList<LedgerEntry>> GetByTransactionIdAsync(Guid transactionId, CancellationToken cancellationToken = default)
    {
        return await _dbContext.LedgerEntries
            .AsNoTracking()
            .Where(l => l.TransactionId == transactionId)
            .OrderBy(l => l.SequenceNumber)
            .ThenBy(l => l.CreatedAtUtc)
            .ThenBy(l => l.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<LedgerEntry>> GetByAccountIdAsync(
        Guid accountId,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        long? afterSequenceNumber = null,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        if (pageSize <= 0 || pageSize > MaxPageSize)
            throw new ArgumentOutOfRangeException(nameof(pageSize), pageSize, $"Page size must be between 1 and {MaxPageSize}.");

        if (fromUtc.HasValue && toUtc.HasValue && fromUtc.Value > toUtc.Value)
            throw new ArgumentException("fromUtc cannot be greater than toUtc.", nameof(fromUtc));

        var query = _dbContext.LedgerEntries
            .AsNoTracking()
            .Where(l => l.AccountId == accountId);

        if (fromUtc.HasValue)
            query = query.Where(l => l.CreatedAtUtc >= fromUtc.Value);

        if (toUtc.HasValue)
            query = query.Where(l => l.CreatedAtUtc <= toUtc.Value);

        if (afterSequenceNumber.HasValue)
            query = query.Where(l => l.SequenceNumber > afterSequenceNumber.Value);

        return await query
            .OrderBy(l => l.SequenceNumber)
            .ThenBy(l => l.CreatedAtUtc)
            .ThenBy(l => l.Id)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
    }
}
