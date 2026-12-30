
using System.Globalization;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Domain.Enums;

namespace CoreBankingLedger.Application.Features.Transactions;

public static class TransactionErrors
{
    public static Error NotFoundById(Guid transactionId) =>
        Error.NotFound(
            "Transaction.NotFound",
            $"Transaction with ID '{transactionId}' was not found.");

    public static Error NotFoundByReference(string reference) =>
        Error.NotFound(
            "Transaction.NotFound",
            $"Transaction with reference '{reference}' was not found.");

    public static Error AccountNotFound(Guid accountId) =>
        Error.NotFound(
            "Transaction.AccountNotFound",
            $"Account with ID '{accountId}' was not found.");

    public static Error SystemSettlementAccountNotFound(Currency currency) =>
        Error.NotFound(
            "Transaction.SystemAccountNotFound",
            $"System settlement account for currency '{currency}' was not found.");

    public static Error FeeRevenueAccountNotFound(Currency currency) =>
        Error.NotFound(
            "Transaction.FeeRevenueAccountNotFound",
            $"Fee revenue account for currency '{currency}' was not found.");

    public static Error CurrencyMismatch(Currency expected, Currency actual) =>
        Error.BusinessRule(
            "Transaction.CurrencyMismatch",
            $"Currency mismatch: expected '{expected}', but received '{actual}'.");

    public static Error AccountInactive(Guid accountId) =>
        Error.BusinessRule(
            "Transaction.AccountInactive",
            $"Account '{accountId}' is inactive and cannot participate in transactions.");

    public static Error InvalidAccountType(Guid accountId, AccountType actualType) =>
        Error.BusinessRule(
            "Transaction.InvalidAccountType",
            $"Account '{accountId}' has type '{actualType}', which is not permitted for this operation.");

    public static Error InsufficientFunds(
        Guid accountId,
        decimal requestedAmount,
        decimal availableBalance) =>
        Error.BusinessRule(
            "Transaction.InsufficientFunds",
            string.Create(
                CultureInfo.InvariantCulture,
                $"Account '{accountId}' has insufficient funds. Requested: {requestedAmount:0.00}, Available: {availableBalance:0.00}."));

    public static Error SameAccountTransfer(Guid accountId) =>
        Error.BusinessRule(
            "Transaction.SameAccountTransfer",
            $"Cannot transfer funds from account '{accountId}' to the same account.");

    public static Error IdempotencyConflict(string reference) =>
        Error.Conflict(
            "Transaction.IdempotencyConflict",
            $"Transaction reference '{reference}' has already been used with different request parameters.");

    public static Error DuplicateReference(string reference) =>
        Error.Conflict(
            "Transaction.DuplicateReference",
            $"A transaction with reference '{reference}' already exists.");

    public static Error ConcurrencyConflict(Guid entityId) =>
        Error.Conflict(
            "Transaction.ConcurrencyConflict",
            $"Entity '{entityId}' was modified concurrently by another operation. Please retry.");

    public static Error AlreadyReversed(Guid transactionId) =>
        Error.Conflict(
            "Transaction.AlreadyReversed",
            $"Transaction '{transactionId}' has already been reversed.");

    public static Error CannotReverseReversal(Guid transactionId) =>
        Error.BusinessRule(
            "Transaction.CannotReverseReversal",
            $"Reversal transaction '{transactionId}' cannot be reversed.");

    public static Error InvalidReversal(Guid transactionId, string reason) =>
        Error.BusinessRule(
            "Transaction.InvalidReversal",
            $"Transaction '{transactionId}' cannot be reversed: {reason}");
}
