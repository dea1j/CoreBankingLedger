using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;

namespace CoreBankingLedger.Application.Features.Accounts;

public sealed record AccountDto(
    Guid Id,
    Guid UserId,
    string AccountNumber,
    Currency Currency,
    AccountType Type,
    decimal CurrentBalance,
    bool IsActive,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc)
{
    public static AccountDto FromEntity(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);

        return new AccountDto(
            account.Id,
            account.UserId,
            account.AccountNumber,
            account.Currency,
            account.Type,
            account.CurrentBalance,
            account.IsActive,
            account.CreatedAtUtc,
            account.UpdatedAtUtc);
    }
}
