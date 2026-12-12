using CoreBankingLedger.Application.Common.Messaging;

namespace CoreBankingLedger.Application.Features.Accounts.DeactivateAccount;

public sealed record DeactivateAccountCommand(Guid AccountId) : ICommand<AccountDto>;
