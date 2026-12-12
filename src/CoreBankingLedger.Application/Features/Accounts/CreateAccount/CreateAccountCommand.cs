using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Domain.Enums;

namespace CoreBankingLedger.Application.Features.Accounts.CreateAccount;

public sealed record CreateAccountCommand(
    Guid UserId,
    Currency Currency,
    string? AccountNumber = null) : ICommand<AccountDto>;
