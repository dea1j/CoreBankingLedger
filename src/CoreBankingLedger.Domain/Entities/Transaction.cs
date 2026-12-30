
using CoreBankingLedger.Domain.Entities.Base;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;

namespace CoreBankingLedger.Domain.Entities;

public class Transaction : BaseEntity
{
    public string Reference { get; private set; } = string.Empty;
    public TransactionType Type { get; private set; }
    public decimal Amount { get; private set; }
    public Currency Currency { get; private set; }
    public string? Description { get; private set; }
    public string? Metadata { get; private set; }
    public string? ActorId { get; private set; }
    public string? CorrelationId { get; private set; }
    public DateTime ProcessedAtUtc { get; private set; }

    // Identifies the original transaction being reversed.
    public Guid? OriginalTransactionId { get; private set; }

    private readonly List<LedgerEntry> _ledgerEntries = new();
    public IReadOnlyCollection<LedgerEntry> LedgerEntries => _ledgerEntries.AsReadOnly();

    private Transaction() { }

    public static Transaction CreateDeposit(
        string reference,
        decimal amount,
        Currency currency,
        string? description = null,
        string? metadata = null,
        string? actorId = null,
        string? correlationId = null)
    {
        ValidateTransactionCreation(reference, amount);

        return new Transaction
        {
            Reference = reference,
            Type = TransactionType.Deposit,
            Amount = amount,
            Currency = currency,
            Description = description,
            Metadata = metadata,
            ActorId = NormalizeAuditValue(actorId),
            CorrelationId = NormalizeAuditValue(correlationId),
            ProcessedAtUtc = DateTime.UtcNow
        };
    }

    public static Transaction CreateWithdrawal(
        string reference,
        decimal amount,
        Currency currency,
        string? description = null,
        string? metadata = null,
        string? actorId = null,
        string? correlationId = null)
    {
        ValidateTransactionCreation(reference, amount);

        return new Transaction
        {
            Reference = reference,
            Type = TransactionType.Withdrawal,
            Amount = amount,
            Currency = currency,
            Description = description,
            Metadata = metadata,
            ActorId = NormalizeAuditValue(actorId),
            CorrelationId = NormalizeAuditValue(correlationId),
            ProcessedAtUtc = DateTime.UtcNow
        };
    }

    public static Transaction CreateTransfer(
        string reference,
        decimal amount,
        Currency currency,
        string? description = null,
        string? metadata = null,
        string? actorId = null,
        string? correlationId = null)
    {
        ValidateTransactionCreation(reference, amount);

        return new Transaction
        {
            Reference = reference,
            Type = TransactionType.Transfer,
            Amount = amount,
            Currency = currency,
            Description = description,
            Metadata = metadata,
            ActorId = NormalizeAuditValue(actorId),
            CorrelationId = NormalizeAuditValue(correlationId),
            ProcessedAtUtc = DateTime.UtcNow
        };
    }

    public static Transaction CreateFee(
        string reference,
        decimal amount,
        Currency currency,
        string? description = null,
        string? metadata = null,
        string? actorId = null,
        string? correlationId = null)
    {
        ValidateTransactionCreation(reference, amount);

        return new Transaction
        {
            Reference = reference,
            Type = TransactionType.Fee,
            Amount = amount,
            Currency = currency,
            Description = description,
            Metadata = metadata,
            ActorId = NormalizeAuditValue(actorId),
            CorrelationId = NormalizeAuditValue(correlationId),
            ProcessedAtUtc = DateTime.UtcNow
        };
    }

    public static Transaction CreateReversal(
        string reference,
        Transaction originalTransaction,
        string? description = null,
        string? actorId = null,
        string? correlationId = null)
    {
        ArgumentNullException.ThrowIfNull(originalTransaction);

        if (string.IsNullOrWhiteSpace(reference))
            throw new ArgumentException(
                "Transaction reference is required.", nameof(reference));

        if (originalTransaction.Type == TransactionType.Reversal)
            throw new InvalidOperationException(
                "A reversal transaction cannot itself be reversed.");

        if (originalTransaction.LedgerEntries.Count < 2)
            throw new InvalidOperationException(
                "The original transaction has no complete ledger entries to reverse.");

        var reversal = new Transaction
        {
            Reference = reference,
            Type = TransactionType.Reversal,
            Amount = originalTransaction.Amount,
            Currency = originalTransaction.Currency,
            Description = description ?? $"Reversal of {originalTransaction.Reference}",
            ActorId = NormalizeAuditValue(actorId),
            CorrelationId = NormalizeAuditValue(correlationId),
            OriginalTransactionId = originalTransaction.Id,
            ProcessedAtUtc = DateTime.UtcNow
        };

        // Create new entries with the opposite amounts.
        // The original ledger entries are never modified or deleted.
        foreach (var originalEntry in originalTransaction.LedgerEntries)
        {
            var account = originalEntry.Account;

            if (account is null)
                throw new InvalidOperationException(
                    "The original ledger entry account must be loaded.");

            if (originalEntry.Amount < 0)
            {
                reversal.ApplyCredit(account, Math.Abs(originalEntry.Amount));
            }
            else
            {
                reversal.ApplyDebit(account, originalEntry.Amount);
            }
        }

        reversal.EnsureBalanced();

        return reversal;
    }

    internal void ApplyDebit(Account account, decimal amount)
    {
        ArgumentNullException.ThrowIfNull(account);

        if (amount <= 0)
            throw new ArgumentException("Debit amount must be positive.", nameof(amount));

        if (account.Currency != Currency)
            throw new CurrencyMismatchException(Currency, account.Currency);

        account.Debit(amount);

        var entry = LedgerEntry.Create(this, account, -amount, account.CurrentBalance);
        _ledgerEntries.Add(entry);
    }

    internal void ApplyCredit(Account account, decimal amount)
    {
        ArgumentNullException.ThrowIfNull(account);

        if (amount <= 0)
            throw new ArgumentException("Credit amount must be positive.", nameof(amount));

        if (account.Currency != Currency)
            throw new CurrencyMismatchException(Currency, account.Currency);

        account.Credit(amount);

        var entry = LedgerEntry.Create(this, account, amount, account.CurrentBalance);
        _ledgerEntries.Add(entry);
    }

    public void EnsureBalanced()
    {
        var netAmount = _ledgerEntries.Sum(e => e.Amount);

        if (_ledgerEntries.Count < 2 || netAmount != 0m)
            throw new UnbalancedTransactionException(
                Id, netAmount, _ledgerEntries.Count);
    }

    private static void ValidateTransactionCreation(
        string reference,
        decimal amount)
    {
        if (string.IsNullOrWhiteSpace(reference))
            throw new ArgumentException(
                "Transaction reference is required.", nameof(reference));

        if (amount <= 0)
            throw new ArgumentException(
                "Transaction amount must be positive.", nameof(amount));
    }

    private static string? NormalizeAuditValue(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
