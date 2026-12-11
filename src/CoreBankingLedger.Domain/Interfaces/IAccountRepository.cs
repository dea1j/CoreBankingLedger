using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;

namespace CoreBankingLedger.Domain.Interfaces;

public interface IAccountRepository
{
    Task<Account?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<Account?> GetByAccountNumberAsync(string accountNumber, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Account>> GetByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Account>> GetByIdsOrderedAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default);
    Task<Account?> GetSystemAccountAsync(AccountType accountType, Currency currency, CancellationToken cancellationToken = default);
    Task<bool> ExistsByAccountNumberAsync(string accountNumber, CancellationToken cancellationToken = default);
    void Add(Account account);
    void Update(Account account);
}
