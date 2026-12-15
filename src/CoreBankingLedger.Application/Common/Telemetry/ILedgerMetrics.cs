using System.Diagnostics;
using CoreBankingLedger.Domain.Enums;

namespace CoreBankingLedger.Application.Common.Telemetry;

public interface ILedgerMetrics
{
    void RecordTransaction(string transactionType, Currency currency, string outcome);

    void RecordConcurrencyConflict(string operation);

    void RecordTransferDuration(double durationMs, Currency currency, string outcome);

    Activity? StartActivity(string operationName);
}
