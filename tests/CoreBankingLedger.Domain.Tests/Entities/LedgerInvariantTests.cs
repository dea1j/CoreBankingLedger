using System.Reflection;
using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Entities.Base;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;
using CoreBankingLedger.Domain.Services;
using FluentAssertions;

namespace CoreBankingLedger.Domain.Tests.Entities;

public class LedgerInvariantTests
{
    [Fact]
    public void LedgerEntry_ShouldInheritImmutableEntity_AndNotExposeMutabilityMembers()
    {
        typeof(LedgerEntry).BaseType.Should().Be(typeof(ImmutableEntity));
        typeof(LedgerEntry).IsAssignableTo(typeof(BaseEntity)).Should().BeFalse();

        typeof(LedgerEntry).GetProperty("UpdatedAtUtc", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Should().BeNull();
        typeof(LedgerEntry).GetMethod("MarkAsModified", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Should().BeNull();

        typeof(LedgerEntry).GetProperty(nameof(ImmutableEntity.Id)).Should().NotBeNull();
        typeof(LedgerEntry).GetProperty(nameof(ImmutableEntity.CreatedAtUtc)).Should().NotBeNull();
    }

    [Fact]
    public void BaseEntity_ShouldInheritImmutableEntity_AndKeepUpdatedAtUtc()
    {
        typeof(BaseEntity).BaseType.Should().Be(typeof(ImmutableEntity));
        typeof(Account).IsAssignableTo(typeof(BaseEntity)).Should().BeTrue();
        typeof(Account).IsAssignableTo(typeof(ImmutableEntity)).Should().BeTrue();
        typeof(Transaction).IsAssignableTo(typeof(BaseEntity)).Should().BeTrue();

        var account = Account.Create(Guid.NewGuid(), "ACC-IMM-001", Currency.USD);
        account.Id.Should().NotBe(Guid.Empty);
        account.CreatedAtUtc.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
        account.UpdatedAtUtc.Should().BeNull();
    }

    [Fact]
    public void Account_Create_ShouldInitializeCustomerType_AndDisallowNegativeBalance()
    {
        var userId = Guid.NewGuid();
        var account = Account.Create(userId, "ACC-CUST-001", Currency.USD);

        account.UserId.Should().Be(userId);
        account.AccountNumber.Should().Be("ACC-CUST-001");
        account.Currency.Should().Be(Currency.USD);
        account.Type.Should().Be(AccountType.Customer);
        account.AllowNegativeBalance.Should().BeFalse();
        account.CurrentBalance.Should().Be(0m);
        account.IsActive.Should().BeTrue();
    }

    [Fact]
    public void Account_CustomerDebitExceedingBalance_ShouldThrowInsufficientFundsException()
    {
        var account = Account.Create(Guid.NewGuid(), "ACC-CUST-002", Currency.USD);
        account.Credit(50m);

        var act = () => account.Debit(50.01m);

        var assertion = act.Should().Throw<InsufficientFundsException>();
        assertion.Which.AccountId.Should().Be(account.Id);
        assertion.Which.RequestedAmount.Should().Be(50.01m);
        assertion.Which.AvailableBalance.Should().Be(50m);
        account.CurrentBalance.Should().Be(50m);
    }

    [Theory]
    [InlineData(AccountType.SystemSettlement)]
    [InlineData(AccountType.FeeRevenue)]
    [InlineData(AccountType.Suspense)]
    public void Account_CreateSystemAccount_ShouldInitializeNonCustomerAccountWithNegativeBalanceAllowedByDefault(
        AccountType accountType)
    {
        var account = Account.CreateSystemAccount($"SYS-{accountType}-USD", Currency.USD, accountType);

        account.UserId.Should().Be(Guid.Empty);
        account.AccountNumber.Should().Be($"SYS-{accountType}-USD");
        account.Currency.Should().Be(Currency.USD);
        account.Type.Should().Be(accountType);
        account.AllowNegativeBalance.Should().BeTrue();
        account.CurrentBalance.Should().Be(0m);
        account.IsActive.Should().BeTrue();
    }

    [Fact]
    public void Account_CreateSystemAccount_ShouldRejectCustomerType()
    {
        var act = () => Account.CreateSystemAccount("SYS-INVALID-001", Currency.USD, AccountType.Customer);

        act.Should().Throw<ArgumentException>()
            .WithParameterName("accountType");
    }

    [Fact]
    public void Account_CreateSystemAccount_ShouldRejectUndefinedAccountType()
    {
        var act = () => Account.CreateSystemAccount("SYS-INVALID-002", Currency.USD, (AccountType)999);

        act.Should().Throw<ArgumentException>()
            .WithParameterName("accountType");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Account_CreateSystemAccount_ShouldRejectBlankAccountNumber(string accountNumber)
    {
        var act = () => Account.CreateSystemAccount(accountNumber, Currency.USD, AccountType.SystemSettlement);

        act.Should().Throw<ArgumentException>()
            .WithParameterName("accountNumber");
    }

    [Fact]
    public void Account_SystemAccountWithAllowNegativeBalanceTrue_ShouldAllowNegativeBalanceOnDebit()
    {
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        settlement.Debit(250.75m);

        settlement.CurrentBalance.Should().Be(-250.75m);
        settlement.UpdatedAtUtc.Should().NotBeNull();
    }

    [Fact]
    public void Account_SystemAccountWithAllowNegativeBalanceFalse_ShouldRejectOverdraft()
    {
        var feeAccount = Account.CreateSystemAccount(
            "SYS-FEE-USD",
            Currency.USD,
            AccountType.FeeRevenue,
            allowNegativeBalance: false);

        feeAccount.AllowNegativeBalance.Should().BeFalse();

        var act = () => feeAccount.Debit(10m);

        act.Should().Throw<InsufficientFundsException>()
            .Where(ex => ex.AccountId == feeAccount.Id && ex.RequestedAmount == 10m && ex.AvailableBalance == 0m);
        feeAccount.CurrentBalance.Should().Be(0m);
    }

    [Fact]
    public void Transaction_ShouldNotExposeRawBalanceAfterEntryMethods_AndApplyMethodsShouldBeInternal()
    {
        typeof(Transaction).GetMethod("AddDebitEntry", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Should().BeNull();
        typeof(Transaction).GetMethod("AddCreditEntry", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Should().BeNull();

        var applyDebit = typeof(Transaction).GetMethod("ApplyDebit", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        applyDebit.Should().NotBeNull();
        applyDebit!.IsAssembly.Should().BeTrue();
        applyDebit.IsPublic.Should().BeFalse();

        var applyCredit = typeof(Transaction).GetMethod("ApplyCredit", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        applyCredit.Should().NotBeNull();
        applyCredit!.IsAssembly.Should().BeTrue();
        applyCredit.IsPublic.Should().BeFalse();
    }

    [Fact]
    public void Transaction_EnsureBalanced_ShouldThrowUnbalancedTransactionException_WhenEmpty()
    {
        var transaction = Transaction.CreateDeposit("TX-EMPTY-001", 100m, Currency.USD);

        var act = () => transaction.EnsureBalanced();

        var assertion = act.Should().Throw<UnbalancedTransactionException>();
        assertion.Which.TransactionId.Should().Be(transaction.Id);
        assertion.Which.NetAmount.Should().Be(0m);
        assertion.Which.EntryCount.Should().Be(0);
    }

    [Fact]
    public void Transaction_EnsureBalanced_ShouldThrowUnbalancedTransactionException_WhenSingleLegApplied()
    {
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var transaction = Transaction.CreateDeposit("TX-SINGLE-001", 75m, Currency.USD);

        var applyDebit = typeof(Transaction).GetMethod("ApplyDebit", BindingFlags.NonPublic | BindingFlags.Instance)!;
        applyDebit.Invoke(transaction, [settlement, 75m]);

        var act = () => transaction.EnsureBalanced();

        var assertion = act.Should().Throw<UnbalancedTransactionException>();
        assertion.Which.TransactionId.Should().Be(transaction.Id);
        assertion.Which.NetAmount.Should().Be(-75m);
        assertion.Which.EntryCount.Should().Be(1);
    }

    [Fact]
    public void Transaction_EnsureBalanced_ShouldNotThrow_WhenPostedThroughLedgerPostingService()
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-BAL-001", Currency.USD);
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        var transaction = LedgerPostingService.PostDeposit("TX-BAL-001", customer, settlement, 100m);

        var act = () => transaction.EnsureBalanced();
        act.Should().NotThrow();
    }
}
