using CoreBankingLedger.Application.Common.Messaging;

namespace CoreBankingLedger.Application.Features.Transactions.GetTransactionById;

public sealed record GetTransactionByIdQuery(Guid TransactionId) : IQuery<TransactionDto>;
