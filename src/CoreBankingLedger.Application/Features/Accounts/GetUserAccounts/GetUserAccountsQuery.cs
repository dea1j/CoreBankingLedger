using CoreBankingLedger.Application.Common.Messaging;

namespace CoreBankingLedger.Application.Features.Accounts.GetUserAccounts;

public sealed record GetUserAccountsQuery(Guid UserId) : IQuery<IReadOnlyList<AccountDto>>;
