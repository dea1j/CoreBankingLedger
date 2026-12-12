using CoreBankingLedger.Application.Common.Messaging;

namespace CoreBankingLedger.Application.Features.Accounts.ActivateAccount;

public sealed record ActivateAccountCommand(Guid AccountId) : ICommand<AccountDto>;
