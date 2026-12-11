using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CoreBankingLedger.Infrastructure.Persistence.Repositories;

public class AccountRepository : IAccountRepository
{
    private readonly BankingDbContext _dbContext;

    public AccountRepository(BankingDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        _dbContext = dbContext;
    }

    public Task<Account?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return _dbContext.Accounts
            .FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
    }

    public Task<Account?> GetByAccountNumberAsync(string accountNumber, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountNumber);

        return _dbContext.Accounts
            .FirstOrDefaultAsync(a => a.AccountNumber == accountNumber, cancellationToken);
    }

    public async Task<IReadOnlyList<Account>> GetByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await _dbContext.Accounts
            .AsNoTracking()
            .Where(a => a.UserId == userId)
            .OrderBy(a => a.CreatedAtUtc)
            .ThenBy(a => a.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Account>> GetByIdsOrderedAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);

        var orderedIds = ids
            .Distinct()
            .OrderBy(id => id)
            .ToArray();

        if (orderedIds.Length == 0)
            return Array.Empty<Account>();

        return await _dbContext.Accounts
            .Where(a => orderedIds.Contains(a.Id))
            .OrderBy(a => a.Id)
            .ToListAsync(cancellationToken);
    }

    public Task<Account?> GetSystemAccountAsync(AccountType accountType, Currency currency, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(accountType) || accountType == AccountType.Customer)
            throw new ArgumentException("System account must use a valid non-customer AccountType.", nameof(accountType));

        return _dbContext.Accounts
            .FirstOrDefaultAsync(a => a.Type == accountType && a.Currency == currency, cancellationToken);
    }

    public Task<bool> ExistsByAccountNumberAsync(string accountNumber, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountNumber);

        return _dbContext.Accounts
            .AsNoTracking()
            .AnyAsync(a => a.AccountNumber == accountNumber, cancellationToken);
    }

    public void Add(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        _dbContext.Accounts.Add(account);
    }

    public void Update(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        _dbContext.Accounts.Update(account);
    }
}
