using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;

namespace CoreBankingLedger.Domain.Services;

public static class LedgerPostingService
{
    public static Transaction PostDeposit(
        string reference,
        Account customerAccount,
        Account systemSettlementAccount,
        decimal amount,
        string? description = null,
        string? metadata = null,
        string? actorId = null,
        string? correlationId = null)
    {
        ArgumentNullException.ThrowIfNull(customerAccount);
        ArgumentNullException.ThrowIfNull(systemSettlementAccount);

        ValidateCommonInputs(reference, amount);
        ValidateDistinctAccounts(customerAccount, systemSettlementAccount);
        ValidateCustomerAndSettlementAccountTypes(customerAccount, systemSettlementAccount, "deposit");
        ValidateMatchingCurrencies(customerAccount.Currency, systemSettlementAccount.Currency);
        ValidatePostingEligibility(debitAccount: systemSettlementAccount, creditAccount: customerAccount, amount);

        var transaction = Transaction.CreateDeposit(
            reference,
            amount,
            customerAccount.Currency,
            description,
            metadata,
            actorId,
            correlationId);

        transaction.ApplyDebit(systemSettlementAccount, amount);
        transaction.ApplyCredit(customerAccount, amount);
        transaction.EnsureBalanced();

        return transaction;
    }

    public static Transaction PostWithdrawal(
        string reference,
        Account customerAccount,
        Account systemSettlementAccount,
        decimal amount,
        string? description = null,
        string? metadata = null,
        string? actorId = null,
        string? correlationId = null)
    {
        ArgumentNullException.ThrowIfNull(customerAccount);
        ArgumentNullException.ThrowIfNull(systemSettlementAccount);

        ValidateCommonInputs(reference, amount);
        ValidateDistinctAccounts(customerAccount, systemSettlementAccount);
        ValidateCustomerAndSettlementAccountTypes(customerAccount, systemSettlementAccount, "withdrawal");
        ValidateMatchingCurrencies(customerAccount.Currency, systemSettlementAccount.Currency);
        ValidatePostingEligibility(debitAccount: customerAccount, creditAccount: systemSettlementAccount, amount);

        var transaction = Transaction.CreateWithdrawal(
            reference,
            amount,
            customerAccount.Currency,
            description,
            metadata,
            actorId,
            correlationId);

        transaction.ApplyDebit(customerAccount, amount);
        transaction.ApplyCredit(systemSettlementAccount, amount);
        transaction.EnsureBalanced();

        return transaction;
    }


    public static Transaction PostFee(
        string reference,
        Account customerAccount,
        Account feeRevenueAccount,
        decimal amount,
        string? description = null,
        string? metadata = null,
        string? actorId = null,
        string? correlationId = null)
    {
        ArgumentNullException.ThrowIfNull(customerAccount);
        ArgumentNullException.ThrowIfNull(feeRevenueAccount);

        ValidateCommonInputs(reference, amount);
        ValidateDistinctAccounts(customerAccount, feeRevenueAccount);

        if (customerAccount.Type != AccountType.Customer)
            throw new InvalidTransferException(
                "Fee debit account must be a customer account.");

        if (feeRevenueAccount.Type != AccountType.FeeRevenue)
            throw new InvalidTransferException(
                "Fee credit account must be a fee revenue account.");

        ValidateMatchingCurrencies(
            customerAccount.Currency,
            feeRevenueAccount.Currency);

        ValidatePostingEligibility(
            debitAccount: customerAccount,
            creditAccount: feeRevenueAccount,
            amount);

        var transaction = Transaction.CreateFee(
            reference,
            amount,
            customerAccount.Currency,
            description,
            metadata,
            actorId,
            correlationId);

        transaction.ApplyDebit(customerAccount, amount);
        transaction.ApplyCredit(feeRevenueAccount, amount);
        transaction.EnsureBalanced();

        return transaction;
    }


    public static Transaction PostTransfer(
        string reference,
        Account sourceAccount,
        Account destinationAccount,
        decimal amount,
        string? description = null,
        string? metadata = null,
        string? actorId = null,
        string? correlationId = null)
    {
        ArgumentNullException.ThrowIfNull(sourceAccount);
        ArgumentNullException.ThrowIfNull(destinationAccount);

        ValidateCommonInputs(reference, amount);
        ValidateDistinctAccounts(sourceAccount, destinationAccount);
        ValidateMatchingCurrencies(sourceAccount.Currency, destinationAccount.Currency);
        ValidatePostingEligibility(debitAccount: sourceAccount, creditAccount: destinationAccount, amount);

        var transaction = Transaction.CreateTransfer(
            reference,
            amount,
            sourceAccount.Currency,
            description,
            metadata,
            actorId,
            correlationId);

        transaction.ApplyDebit(sourceAccount, amount);
        transaction.ApplyCredit(destinationAccount, amount);
        transaction.EnsureBalanced();

        return transaction;
    }

    private static void ValidateCommonInputs(string reference, decimal amount)
    {
        if (string.IsNullOrWhiteSpace(reference))
            throw new ArgumentException("Transaction reference is required.", nameof(reference));

        if (amount <= 0)
            throw new ArgumentException("Transaction amount must be positive.", nameof(amount));
    }

    private static void ValidateDistinctAccounts(Account firstAccount, Account secondAccount)
    {
        if (firstAccount.Id == secondAccount.Id)
            throw new InvalidTransferException($"Cannot post a transaction where source and destination are the same account ({firstAccount.Id}).");
    }

    private static void ValidateCustomerAndSettlementAccountTypes(
        Account customerAccount,
        Account systemSettlementAccount,
        string operationName)
    {
        if (customerAccount.Type != AccountType.Customer)
            throw new InvalidTransferException(
                $"Cannot post {operationName}: target account {customerAccount.AccountNumber} must be a {AccountType.Customer} account, but is {customerAccount.Type}.");

        if (systemSettlementAccount.Type != AccountType.SystemSettlement)
            throw new InvalidTransferException(
                $"Cannot post {operationName}: counterparty account {systemSettlementAccount.AccountNumber} must be a {AccountType.SystemSettlement} account, but is {systemSettlementAccount.Type}.");
    }

    private static void ValidateMatchingCurrencies(Currency expectedCurrency, Currency actualCurrency)
    {
        if (actualCurrency != expectedCurrency)
            throw new CurrencyMismatchException(expectedCurrency, actualCurrency);
    }

    private static void ValidatePostingEligibility(Account debitAccount, Account creditAccount, decimal amount)
    {
        if (!debitAccount.IsActive)
            throw new InvalidOperationException($"Account {debitAccount.AccountNumber} is not active.");

        if (!creditAccount.IsActive)
            throw new InvalidOperationException($"Account {creditAccount.AccountNumber} is not active.");

        if (!debitAccount.AllowNegativeBalance && debitAccount.CurrentBalance < amount)
            throw new InsufficientFundsException(debitAccount.Id, amount, debitAccount.CurrentBalance);
    }
}
