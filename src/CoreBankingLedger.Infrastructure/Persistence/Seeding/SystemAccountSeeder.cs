using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Interfaces;

namespace CoreBankingLedger.Infrastructure.Persistence.Seeding;

public class SystemAccountSeeder
{
    private static readonly (AccountType AccountType, bool AllowNegativeBalance)[] RequiredSystemAccounts =
    [
        (AccountType.SystemSettlement, AllowNegativeBalance: true),
        (AccountType.FeeRevenue, AllowNegativeBalance: false)
    ];

    private readonly IAccountRepository _accountRepository;
    private readonly BankingDbContext _dbContext;

    public SystemAccountSeeder(IAccountRepository accountRepository, BankingDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(accountRepository);
        ArgumentNullException.ThrowIfNull(dbContext);

        _accountRepository = accountRepository;
        _dbContext = dbContext;
    }

    public static string GetSystemAccountNumber(AccountType accountType, Currency currency)
    {
        if (!Enum.IsDefined(currency))
            throw new ArgumentException($"Unsupported currency '{currency}'.", nameof(currency));

        var prefix = accountType switch
        {
            AccountType.SystemSettlement => "SYS-SETTLEMENT",
            AccountType.FeeRevenue => "SYS-FEEREVENUE",
            AccountType.Suspense => "SYS-SUSPENSE",
            _ => throw new ArgumentException(
                "System account must use a valid non-customer AccountType.",
                nameof(accountType))
        };

        return $"{prefix}-{currency}";
    }

    public async Task<int> SeedAsync(CancellationToken cancellationToken = default)
    {
        var createdCount = 0;

        foreach (var currency in Enum.GetValues<Currency>())
        {
            foreach (var (accountType, allowNegativeBalance) in RequiredSystemAccounts)
            {
                var existingAccount = await _accountRepository.GetSystemAccountAsync(
                    accountType,
                    currency,
                    cancellationToken);

                if (existingAccount is not null)
                    continue;

                var accountNumber = GetSystemAccountNumber(accountType, currency);
                var systemAccount = Account.CreateSystemAccount(
                    accountNumber,
                    currency,
                    accountType,
                    allowNegativeBalance);

                _accountRepository.Add(systemAccount);
                createdCount++;
            }
        }

        if (createdCount > 0)
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        return createdCount;
    }
}
