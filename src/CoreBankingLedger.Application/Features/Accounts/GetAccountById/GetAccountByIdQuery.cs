using CoreBankingLedger.Application.Common.Messaging;

namespace CoreBankingLedger.Application.Features.Accounts.GetAccountById;

public sealed record GetAccountByIdQuery(Guid AccountId) : IQuery<AccountDto>;
