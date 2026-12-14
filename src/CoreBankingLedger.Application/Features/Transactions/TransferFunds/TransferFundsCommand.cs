using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Domain.Enums;

namespace CoreBankingLedger.Application.Features.Transactions.TransferFunds;

public sealed record TransferFundsCommand(
    Guid SourceAccountId,
    Guid DestinationAccountId,
    decimal Amount,
    Currency Currency,
    string Reference,
    string? Description = null,
    string? Metadata = null) : ICommand<TransactionDto>;
