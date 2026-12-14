using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Domain.Enums;

namespace CoreBankingLedger.Application.Features.Transactions.ProcessDeposit;

public sealed record ProcessDepositCommand(
    Guid AccountId,
    decimal Amount,
    Currency Currency,
    string Reference,
    string? Description = null,
    string? Metadata = null) : ICommand<TransactionDto>;
