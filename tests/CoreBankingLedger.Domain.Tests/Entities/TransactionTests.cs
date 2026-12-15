using System.Collections.ObjectModel;
using System.Reflection;
using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;
using CoreBankingLedger.Domain.Services;
using FluentAssertions;

namespace CoreBankingLedger.Domain.Tests.Entities;

public class TransactionTests
{
    private static readonly MethodInfo ApplyDebitMethod =
        typeof(Transaction).GetMethod("ApplyDebit", BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static readonly MethodInfo ApplyCreditMethod =
        typeof(Transaction).GetMethod("ApplyCredit", BindingFlags.NonPublic | BindingFlags.Instance)!;

    [Theory]
    [InlineData(Currency.USD)]
    [InlineData(Currency.EUR)]
    [InlineData(Currency.GBP)]
    [InlineData(Currency.NGN)]
    public void CreateDeposit_WithValidInputs_ShouldInitializePropertiesCorrectly(Currency currency)
    {
        var transaction = Transaction.CreateDeposit(
            "TX-DEP-VALID",
            250.75m,
            currency,
            description: "Wire deposit",
            metadata: "{\"source\":\"swift\"}");

        transaction.Id.Should().NotBe(Guid.Empty);
        transaction.Reference.Should().Be("TX-DEP-VALID");
        transaction.Type.Should().Be(TransactionType.Deposit);
        transaction.Amount.Should().Be(250.75m);
        transaction.Currency.Should().Be(currency);
        transaction.Description.Should().Be("Wire deposit");
        transaction.Metadata.Should().Be("{\"source\":\"swift\"}");
        transaction.ProcessedAtUtc.Kind.Should().Be(DateTimeKind.Utc);
        transaction.ProcessedAtUtc.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
        transaction.CreatedAtUtc.Kind.Should().Be(DateTimeKind.Utc);
        transaction.CreatedAtUtc.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
        transaction.UpdatedAtUtc.Should().BeNull();
        transaction.LedgerEntries.Should().BeEmpty();
        transaction.LedgerEntries.Should().BeOfType<ReadOnlyCollection<LedgerEntry>>();
    }

    [Fact]
    public void CreateDeposit_WithOmittedOptionalFields_ShouldDefaultDescriptionAndMetadataToNull()
    {
        var transaction = Transaction.CreateDeposit("TX-DEP-OPT", 10m, Currency.USD);

        transaction.Description.Should().BeNull();
        transaction.Metadata.Should().BeNull();
        transaction.Type.Should().Be(TransactionType.Deposit);
    }

    [Theory]
    [InlineData(Currency.USD)]
    [InlineData(Currency.EUR)]
    [InlineData(Currency.GBP)]
    [InlineData(Currency.NGN)]
    public void CreateWithdrawal_WithValidInputs_ShouldInitializePropertiesCorrectly(Currency currency)
    {
        var transaction = Transaction.CreateWithdrawal(
            "TX-WDR-VALID",
            95.50m,
            currency,
            description: "ATM cash out",
            metadata: "{\"atmId\":\"ATM-42\"}");

        transaction.Id.Should().NotBe(Guid.Empty);
        transaction.Reference.Should().Be("TX-WDR-VALID");
        transaction.Type.Should().Be(TransactionType.Withdrawal);
        transaction.Amount.Should().Be(95.50m);
        transaction.Currency.Should().Be(currency);
        transaction.Description.Should().Be("ATM cash out");
        transaction.Metadata.Should().Be("{\"atmId\":\"ATM-42\"}");
        transaction.ProcessedAtUtc.Kind.Should().Be(DateTimeKind.Utc);
        transaction.CreatedAtUtc.Kind.Should().Be(DateTimeKind.Utc);
        transaction.UpdatedAtUtc.Should().BeNull();
        transaction.LedgerEntries.Should().BeEmpty();
    }

    [Fact]
    public void CreateWithdrawal_WithOmittedOptionalFields_ShouldDefaultDescriptionAndMetadataToNull()
    {
        var transaction = Transaction.CreateWithdrawal("TX-WDR-OPT", 25m, Currency.EUR);

        transaction.Description.Should().BeNull();
        transaction.Metadata.Should().BeNull();
        transaction.Type.Should().Be(TransactionType.Withdrawal);
    }

    [Theory]
    [InlineData(Currency.USD)]
    [InlineData(Currency.EUR)]
    [InlineData(Currency.GBP)]
    [InlineData(Currency.NGN)]
    public void CreateTransfer_WithValidInputs_ShouldInitializePropertiesCorrectly(Currency currency)
    {
        var transaction = Transaction.CreateTransfer(
            "TX-TRF-VALID",
            500.00m,
            currency,
            description: "Invoice payment",
            metadata: "{\"invoice\":\"INV-100\"}");

        transaction.Id.Should().NotBe(Guid.Empty);
        transaction.Reference.Should().Be("TX-TRF-VALID");
        transaction.Type.Should().Be(TransactionType.Transfer);
        transaction.Amount.Should().Be(500.00m);
        transaction.Currency.Should().Be(currency);
        transaction.Description.Should().Be("Invoice payment");
        transaction.Metadata.Should().Be("{\"invoice\":\"INV-100\"}");
        transaction.ProcessedAtUtc.Kind.Should().Be(DateTimeKind.Utc);
        transaction.CreatedAtUtc.Kind.Should().Be(DateTimeKind.Utc);
        transaction.UpdatedAtUtc.Should().BeNull();
        transaction.LedgerEntries.Should().BeEmpty();
    }

    [Fact]
    public void CreateTransfer_WithOmittedOptionalFields_ShouldDefaultDescriptionAndMetadataToNull()
    {
        var transaction = Transaction.CreateTransfer("TX-TRF-OPT", 15m, Currency.GBP);

        transaction.Description.Should().BeNull();
        transaction.Metadata.Should().BeNull();
        transaction.Type.Should().Be(TransactionType.Transfer);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void FactoryMethods_WithBlankOrNullReference_ShouldThrowArgumentException(string? invalidReference)
    {
        ((Action)(() => Transaction.CreateDeposit(invalidReference!, 10m, Currency.USD)))
            .Should().Throw<ArgumentException>()
            .WithParameterName("reference");

        ((Action)(() => Transaction.CreateWithdrawal(invalidReference!, 10m, Currency.USD)))
            .Should().Throw<ArgumentException>()
            .WithParameterName("reference");

        ((Action)(() => Transaction.CreateTransfer(invalidReference!, 10m, Currency.USD)))
            .Should().Throw<ArgumentException>()
            .WithParameterName("reference");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-0.01)]
    [InlineData(-100)]
    public void FactoryMethods_WithZeroOrNegativeAmount_ShouldThrowArgumentException(decimal invalidAmount)
    {
        ((Action)(() => Transaction.CreateDeposit("TX-REF-1", invalidAmount, Currency.USD)))
            .Should().Throw<ArgumentException>()
            .WithParameterName("amount");

        ((Action)(() => Transaction.CreateWithdrawal("TX-REF-2", invalidAmount, Currency.USD)))
            .Should().Throw<ArgumentException>()
            .WithParameterName("amount");

        ((Action)(() => Transaction.CreateTransfer("TX-REF-3", invalidAmount, Currency.USD)))
            .Should().Throw<ArgumentException>()
            .WithParameterName("amount");
    }

    [Fact]
    public void EnsureBalanced_WhenEmpty_ShouldThrowUnbalancedTransactionExceptionWithZeroNetAndZeroEntries()
    {
        var transaction = Transaction.CreateTransfer("TX-EMPTY", 50m, Currency.USD);

        var act = () => transaction.EnsureBalanced();

        var assertion = act.Should().Throw<UnbalancedTransactionException>();
        assertion.Which.TransactionId.Should().Be(transaction.Id);
        assertion.Which.NetAmount.Should().Be(0m);
        assertion.Which.EntryCount.Should().Be(0);
    }

    [Fact]
    public void EnsureBalanced_WhenSingleDebitLegOnly_ShouldThrowUnbalancedTransactionException()
    {
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-1", Currency.USD, AccountType.SystemSettlement);
        var transaction = Transaction.CreateDeposit("TX-ONE-DEBIT", 100m, Currency.USD);

        InvokeInternal(ApplyDebitMethod, transaction, settlement, 100m);

        var act = () => transaction.EnsureBalanced();

        var assertion = act.Should().Throw<UnbalancedTransactionException>();
        assertion.Which.TransactionId.Should().Be(transaction.Id);
        assertion.Which.NetAmount.Should().Be(-100m);
        assertion.Which.EntryCount.Should().Be(1);
    }

    [Fact]
    public void EnsureBalanced_WhenSingleCreditLegOnly_ShouldThrowUnbalancedTransactionException()
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-ONE-CREDIT", Currency.USD);
        var transaction = Transaction.CreateDeposit("TX-ONE-CREDIT", 100m, Currency.USD);

        InvokeInternal(ApplyCreditMethod, transaction, customer, 100m);

        var act = () => transaction.EnsureBalanced();

        var assertion = act.Should().Throw<UnbalancedTransactionException>();
        assertion.Which.TransactionId.Should().Be(transaction.Id);
        assertion.Which.NetAmount.Should().Be(100m);
        assertion.Which.EntryCount.Should().Be(1);
    }

    [Fact]
    public void EnsureBalanced_WhenTwoLegsHaveNonZeroNetAmount_ShouldThrowUnbalancedTransactionException()
    {
        var settlement = Account.CreateSystemAccount("SYS-UNBAL-2", Currency.USD, AccountType.SystemSettlement);
        var customer = Account.Create(Guid.NewGuid(), "ACC-UNBAL-2", Currency.USD);
        var transaction = Transaction.CreateDeposit("TX-TWO-UNBAL", 100m, Currency.USD);

        InvokeInternal(ApplyDebitMethod, transaction, settlement, 100m);
        InvokeInternal(ApplyCreditMethod, transaction, customer, 60m);

        var act = () => transaction.EnsureBalanced();

        var assertion = act.Should().Throw<UnbalancedTransactionException>();
        assertion.Which.TransactionId.Should().Be(transaction.Id);
        assertion.Which.NetAmount.Should().Be(-40m);
        assertion.Which.EntryCount.Should().Be(2);
    }

    [Fact]
    public void EnsureBalanced_WhenBalancedTwoLegTransactionsPosted_ShouldNotThrow()
    {
        var source = Account.Create(Guid.NewGuid(), "ACC-BAL-SRC", Currency.USD);
        var destination = Account.Create(Guid.NewGuid(), "ACC-BAL-DST", Currency.USD);
        var settlement = Account.CreateSystemAccount("SYS-BAL-USD", Currency.USD, AccountType.SystemSettlement);

        var deposit = LedgerPostingService.PostDeposit("TX-BAL-DEP", source, settlement, 200m);
        var transfer = LedgerPostingService.PostTransfer("TX-BAL-TRF", source, destination, 75m);
        var withdrawal = LedgerPostingService.PostWithdrawal("TX-BAL-WDR", source, settlement, 50m);

        ((Action)(() => deposit.EnsureBalanced())).Should().NotThrow();
        ((Action)(() => transfer.EnsureBalanced())).Should().NotThrow();
        ((Action)(() => withdrawal.EnsureBalanced())).Should().NotThrow();
    }

    [Fact]
    public void ApplyDebit_WithNullAccount_ShouldThrowArgumentNullException()
    {
        var transaction = Transaction.CreateDeposit("TX-AD-NULL", 50m, Currency.USD);

        var act = () => InvokeInternal(ApplyDebitMethod, transaction, null!, 50m);

        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("account");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-15)]
    public void ApplyDebit_WithNonPositiveAmount_ShouldThrowArgumentException(decimal invalidAmount)
    {
        var settlement = Account.CreateSystemAccount("SYS-AD-AMT", Currency.USD, AccountType.SystemSettlement);
        var transaction = Transaction.CreateDeposit("TX-AD-AMT", 50m, Currency.USD);

        var act = () => InvokeInternal(ApplyDebitMethod, transaction, settlement, invalidAmount);

        act.Should().Throw<ArgumentException>()
            .WithParameterName("amount");
    }

    [Fact]
    public void ApplyDebit_WithCurrencyMismatch_ShouldThrowCurrencyMismatchException()
    {
        var eurSettlement = Account.CreateSystemAccount("SYS-AD-EUR", Currency.EUR, AccountType.SystemSettlement);
        var usdTransaction = Transaction.CreateDeposit("TX-AD-CURR", 50m, Currency.USD);

        var act = () => InvokeInternal(ApplyDebitMethod, usdTransaction, eurSettlement, 50m);

        var assertion = act.Should().Throw<CurrencyMismatchException>();
        assertion.Which.ExpectedCurrency.Should().Be(Currency.USD);
        assertion.Which.ActualCurrency.Should().Be(Currency.EUR);
    }

    [Fact]
    public void ApplyCredit_WithNullAccount_ShouldThrowArgumentNullException()
    {
        var transaction = Transaction.CreateDeposit("TX-AC-NULL", 50m, Currency.USD);

        var act = () => InvokeInternal(ApplyCreditMethod, transaction, null!, 50m);

        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("account");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-15)]
    public void ApplyCredit_WithNonPositiveAmount_ShouldThrowArgumentException(decimal invalidAmount)
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-AC-AMT", Currency.USD);
        var transaction = Transaction.CreateDeposit("TX-AC-AMT", 50m, Currency.USD);

        var act = () => InvokeInternal(ApplyCreditMethod, transaction, customer, invalidAmount);

        act.Should().Throw<ArgumentException>()
            .WithParameterName("amount");
    }

    [Fact]
    public void ApplyCredit_WithCurrencyMismatch_ShouldThrowCurrencyMismatchException()
    {
        var gbpCustomer = Account.Create(Guid.NewGuid(), "ACC-AC-GBP", Currency.GBP);
        var usdTransaction = Transaction.CreateDeposit("TX-AC-CURR", 50m, Currency.USD);

        var act = () => InvokeInternal(ApplyCreditMethod, usdTransaction, gbpCustomer, 50m);

        var assertion = act.Should().Throw<CurrencyMismatchException>();
        assertion.Which.ExpectedCurrency.Should().Be(Currency.USD);
        assertion.Which.ActualCurrency.Should().Be(Currency.GBP);
    }

    [Fact]
    public void LedgerEntries_ShouldExposeReadOnlyWrapperThatCannotBeCastOrMutatedAsList()
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-TX-RO", Currency.USD);
        var settlement = Account.CreateSystemAccount("SYS-TX-RO", Currency.USD, AccountType.SystemSettlement);
        var transaction = LedgerPostingService.PostDeposit("TX-RO-WRAP", customer, settlement, 25m);

        transaction.LedgerEntries.Should().BeOfType<ReadOnlyCollection<LedgerEntry>>();
        (transaction.LedgerEntries is List<LedgerEntry>).Should().BeFalse();

        var asCollection = (ICollection<LedgerEntry>)transaction.LedgerEntries;
        asCollection.IsReadOnly.Should().BeTrue();
        ((Action)(() => asCollection.Clear())).Should().Throw<NotSupportedException>();
    }

    private static void InvokeInternal(MethodInfo method, Transaction target, params object?[] args)
    {
        try
        {
            method.Invoke(target, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            throw ex.InnerException;
        }
    }
}
