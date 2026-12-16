using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;

namespace CoreBankingLedger.Application.Features.Transactions;

public sealed record TransactionDto(
    Guid Id,
    string Reference,
    TransactionType Type,
    decimal Amount,
    Currency Currency,
    string? Description,
    string? Metadata,
    DateTime ProcessedAtUtc,
    DateTime CreatedAtUtc,
    IReadOnlyList<LedgerEntryDto> LedgerEntries,
    string? ActorId = null,
    string? CorrelationId = null)
{
    public static TransactionDto FromEntity(Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        var entries = transaction.LedgerEntries
            .OrderBy(e => e.SequenceNumber)
            .ThenBy(e => e.CreatedAtUtc)
            .ThenBy(e => e.Id)
            .Select(LedgerEntryDto.FromEntity)
            .ToList();

        return new TransactionDto(
            transaction.Id,
            transaction.Reference,
            transaction.Type,
            transaction.Amount,
            transaction.Currency,
            transaction.Description,
            transaction.Metadata,
            transaction.ProcessedAtUtc,
            transaction.CreatedAtUtc,
            entries,
            transaction.ActorId,
            transaction.CorrelationId);
    }
}
