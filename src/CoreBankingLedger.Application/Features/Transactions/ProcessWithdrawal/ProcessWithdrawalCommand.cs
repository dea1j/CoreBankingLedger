using CoreBankingLedger.Application.Common.Messaging;
using CoreBankingLedger.Domain.Enums;

namespace CoreBankingLedger.Application.Features.Transactions.ProcessWithdrawal;

public sealed record ProcessWithdrawalCommand(
    Guid AccountId,
    decimal Amount,
    Currency Currency,
    string Reference,
    string? Description = null,
    string? Metadata = null) : ICommand<TransactionDto>;
