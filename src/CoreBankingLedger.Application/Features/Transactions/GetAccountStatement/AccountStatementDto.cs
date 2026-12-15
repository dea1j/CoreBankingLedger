using CoreBankingLedger.Domain.Enums;

namespace CoreBankingLedger.Application.Features.Transactions.GetAccountStatement;

public sealed record AccountStatementDto(
    Guid AccountId,
    string AccountNumber,
    Currency Currency,
    decimal CurrentBalance,
    decimal OpeningBalance,
    decimal ClosingBalance,
    long? NextSequenceNumber,
    int PageSize,
    IReadOnlyList<LedgerEntryDto> Entries);
