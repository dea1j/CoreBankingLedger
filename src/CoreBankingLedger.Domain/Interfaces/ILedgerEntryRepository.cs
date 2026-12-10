using CoreBankingLedger.Domain.Entities;

namespace CoreBankingLedger.Domain.Interfaces;

public interface ILedgerEntryRepository
{
    Task<IReadOnlyList<LedgerEntry>> GetByTransactionIdAsync(Guid transactionId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LedgerEntry>> GetByAccountIdAsync(
        Guid accountId,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        long? afterSequenceNumber = null,
        int pageSize = 50,
        CancellationToken cancellationToken = default);
}
