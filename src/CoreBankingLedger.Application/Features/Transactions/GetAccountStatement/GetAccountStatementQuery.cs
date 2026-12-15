using CoreBankingLedger.Application.Common.Messaging;

namespace CoreBankingLedger.Application.Features.Transactions.GetAccountStatement;

public sealed record GetAccountStatementQuery(
    Guid AccountId,
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    long? AfterSequenceNumber = null,
    int PageSize = 50) : IQuery<AccountStatementDto>;
