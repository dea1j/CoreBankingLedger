using System.Globalization;
using CoreBankingLedger.Application.Common.Results;

namespace CoreBankingLedger.Application.Features.Accounts;

public static class AccountErrors
{
    public static Error NotFoundById(Guid accountId) =>
        Error.NotFound(
            "Account.NotFound",
            $"Account with ID '{accountId}' was not found.");

    public static Error NotFoundByNumber(string accountNumber) =>
        Error.NotFound(
            "Account.NotFound",
            $"Account with number '{accountNumber}' was not found.");

    public static Error DuplicateAccountNumber(string accountNumber) =>
        Error.Conflict(
            "Account.DuplicateAccountNumber",
            $"An account with number '{accountNumber}' already exists.");

    public static Error AccountNumberGenerationFailed() =>
        Error.Conflict(
            "Account.NumberGenerationFailed",
            "Unable to generate a unique account number after multiple attempts.");

    public static Error NonZeroBalanceCannotDeactivate(Guid accountId, decimal currentBalance) =>
        Error.BusinessRule(
            "Account.NonZeroBalance",
            string.Create(
                CultureInfo.InvariantCulture,
                $"Account '{accountId}' cannot be deactivated while it has a non-zero balance of {currentBalance:0.00}."));

    public static Error SystemAccountLifecycleNotAllowed(Guid accountId) =>
        Error.BusinessRule(
            "Account.SystemAccountNotModifiable",
            $"System account '{accountId}' cannot be activated or deactivated through customer account lifecycle operations.");

    public static Error ConcurrencyConflict(Guid accountId) =>
        Error.Conflict(
            "Account.ConcurrencyConflict",
            $"Account '{accountId}' was modified concurrently by another operation. Please retry.");
}
