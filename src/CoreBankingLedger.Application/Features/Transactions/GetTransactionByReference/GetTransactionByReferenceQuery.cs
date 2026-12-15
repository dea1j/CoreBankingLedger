using CoreBankingLedger.Application.Common.Messaging;

namespace CoreBankingLedger.Application.Features.Transactions.GetTransactionByReference;

public sealed record GetTransactionByReferenceQuery(string Reference) : IQuery<TransactionDto>;
