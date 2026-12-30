using CoreBankingLedger.Application.Common.Messaging;

namespace CoreBankingLedger.Application.Features.Transactions.ReverseTransaction;

public sealed record ReverseTransactionCommand(
    Guid TransactionId,
    string Reference,
    string? Description = null) : ICommand<TransactionDto>;
