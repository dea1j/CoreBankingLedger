using CoreBankingLedger.Domain.Entities;

namespace CoreBankingLedger.Application.Features.Transactions;

public sealed record LedgerEntryDto(
    Guid Id,
    Guid TransactionId,
    Guid AccountId,
    decimal Amount,
    decimal BalanceAfter,
    long SequenceNumber,
    DateTime CreatedAtUtc)
{
    public static LedgerEntryDto FromEntity(LedgerEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return new LedgerEntryDto(
            entry.Id,
            entry.TransactionId,
            entry.AccountId,
            entry.Amount,
            entry.BalanceAfter,
            entry.SequenceNumber,
            entry.CreatedAtUtc);
    }
}
