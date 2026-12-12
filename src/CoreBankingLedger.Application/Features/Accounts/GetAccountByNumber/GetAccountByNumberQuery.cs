using CoreBankingLedger.Application.Common.Messaging;

namespace CoreBankingLedger.Application.Features.Accounts.GetAccountByNumber;

public sealed record GetAccountByNumberQuery(string AccountNumber) : IQuery<AccountDto>;
