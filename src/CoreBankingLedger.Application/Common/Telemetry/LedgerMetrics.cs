using System.Diagnostics;
using System.Diagnostics.Metrics;
using CoreBankingLedger.Domain.Enums;

namespace CoreBankingLedger.Application.Common.Telemetry;

public sealed class LedgerMetrics : ILedgerMetrics, IDisposable
{
    public const string MeterName = "CoreBankingLedger.Ledger";
    public const string ActivitySourceName = "CoreBankingLedger.Ledger";

    public const string TransactionsCountMetricName = "ledger.transactions.count";
    public const string ConcurrencyConflictsCountMetricName = "ledger.concurrency_conflicts.count";
    public const string TransferDurationMetricName = "ledger.transfer.duration_ms";

    public const string TransactionTypeDeposit = "deposit";
    public const string TransactionTypeWithdrawal = "withdrawal";
    public const string TransactionTypeTransfer = "transfer";

    public const string OperationDeposit = "deposit";
    public const string OperationWithdrawal = "withdrawal";
    public const string OperationTransfer = "transfer";
    public const string OperationAccountLifecycle = "account_lifecycle";

    public const string OutcomeSucceeded = "succeeded";
    public const string OutcomeIdempotentReplay = "idempotent_replay";
    public const string OutcomeFailed = "failed";

    private readonly Meter _meter;
    private readonly ActivitySource _activitySource;
    private readonly Counter<long> _transactionsCounter;
    private readonly Counter<long> _concurrencyConflictsCounter;
    private readonly Histogram<double> _transferDurationHistogram;

    public LedgerMetrics()
    {
        _meter = new Meter(MeterName, "1.0.0");
        _activitySource = new ActivitySource(ActivitySourceName, "1.0.0");

        _transactionsCounter = _meter.CreateCounter<long>(
            TransactionsCountMetricName,
            unit: "{transaction}",
            description: "Total number of ledger transactions processed.");

        _concurrencyConflictsCounter = _meter.CreateCounter<long>(
            ConcurrencyConflictsCountMetricName,
            unit: "{conflict}",
            description: "Total number of optimistic concurrency conflicts encountered during ledger operations.");

        _transferDurationHistogram = _meter.CreateHistogram<double>(
            TransferDurationMetricName,
            unit: "ms",
            description: "Duration of fund transfer operations in milliseconds.");
    }

    public void RecordTransaction(string transactionType, Currency currency, string outcome)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(transactionType);
        ArgumentException.ThrowIfNullOrWhiteSpace(outcome);

        var tags = new TagList
        {
            { "transaction.type", transactionType },
            { "currency", currency.ToString() },
            { "outcome", outcome }
        };

        _transactionsCounter.Add(1, tags);
    }

    public void RecordConcurrencyConflict(string operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);

        var tags = new TagList
        {
            { "operation", operation }
        };

        _concurrencyConflictsCounter.Add(1, tags);
    }

    public void RecordTransferDuration(double durationMs, Currency currency, string outcome)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outcome);

        var clampedDurationMs = double.IsNaN(durationMs) || durationMs < 0d
            ? 0d
            : durationMs;

        var tags = new TagList
        {
            { "currency", currency.ToString() },
            { "outcome", outcome }
        };

        _transferDurationHistogram.Record(clampedDurationMs, tags);
    }

    public Activity? StartActivity(string operationName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationName);

        return _activitySource.StartActivity(operationName, ActivityKind.Internal);
    }

    public void Dispose()
    {
        _meter.Dispose();
        _activitySource.Dispose();
    }
}

public sealed class NullLedgerMetrics : ILedgerMetrics
{
    public static NullLedgerMetrics Instance { get; } = new();

    private NullLedgerMetrics()
    {
    }

    public void RecordTransaction(string transactionType, Currency currency, string outcome)
    {
    }

    public void RecordConcurrencyConflict(string operation)
    {
    }

    public void RecordTransferDuration(double durationMs, Currency currency, string outcome)
    {
    }

    public Activity? StartActivity(string operationName) => null;
}
