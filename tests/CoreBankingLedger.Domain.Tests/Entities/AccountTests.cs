using System.Collections.ObjectModel;
using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;
using CoreBankingLedger.Domain.Services;
using FluentAssertions;

namespace CoreBankingLedger.Domain.Tests.Entities;

public class AccountTests
{
    [Theory]
    [InlineData(Currency.USD)]
    [InlineData(Currency.EUR)]
    [InlineData(Currency.GBP)]
    [InlineData(Currency.NGN)]
    public void Create_WithValidInputs_ShouldInitializeCustomerAccountForAllSupportedCurrencies(Currency currency)
    {
        var userId = Guid.NewGuid();
        var accountNumber = $"ACC-{currency}-001";

        var account = Account.Create(userId, accountNumber, currency);

        account.Id.Should().NotBe(Guid.Empty);
        account.UserId.Should().Be(userId);
        account.AccountNumber.Should().Be(accountNumber);
        account.Currency.Should().Be(currency);
        account.Type.Should().Be(AccountType.Customer);
        account.AllowNegativeBalance.Should().BeFalse();
        account.CurrentBalance.Should().Be(0m);
        account.IsActive.Should().BeTrue();
        account.Version.Should().Be(0u);
        account.CreatedAtUtc.Kind.Should().Be(DateTimeKind.Utc);
        account.CreatedAtUtc.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
        account.UpdatedAtUtc.Should().BeNull();
        account.LedgerEntries.Should().BeEmpty();
    }

    [Fact]
    public void Create_WithEmptyUserId_ShouldThrowArgumentException()
    {
        var act = () => Account.Create(Guid.Empty, "ACC-EMPTY-USER", Currency.USD);

        act.Should().Throw<ArgumentException>()
            .WithParameterName("userId")
            .WithMessage("*UserId cannot be empty.*");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public void Create_WithBlankOrNullAccountNumber_ShouldThrowArgumentException(string? invalidAccountNumber)
    {
        var act = () => Account.Create(Guid.NewGuid(), invalidAccountNumber!, Currency.USD);

        act.Should().Throw<ArgumentException>()
            .WithParameterName("accountNumber")
            .WithMessage("*Account number is required.*");
    }

    [Theory]
    [InlineData(AccountType.SystemSettlement, Currency.USD)]
    [InlineData(AccountType.FeeRevenue, Currency.EUR)]
    [InlineData(AccountType.Suspense, Currency.GBP)]
    [InlineData(AccountType.SystemSettlement, Currency.NGN)]
    public void CreateSystemAccount_DefaultAllowNegativeBalance_ShouldInitializeSystemAccount(
        AccountType accountType,
        Currency currency)
    {
        var accountNumber = $"SYS-{accountType}-{currency}";

        var account = Account.CreateSystemAccount(accountNumber, currency, accountType);

        account.Id.Should().NotBe(Guid.Empty);
        account.UserId.Should().Be(Guid.Empty);
        account.AccountNumber.Should().Be(accountNumber);
        account.Currency.Should().Be(currency);
        account.Type.Should().Be(accountType);
        account.AllowNegativeBalance.Should().BeTrue();
        account.CurrentBalance.Should().Be(0m);
        account.IsActive.Should().BeTrue();
        account.Version.Should().Be(0u);
        account.CreatedAtUtc.Kind.Should().Be(DateTimeKind.Utc);
        account.UpdatedAtUtc.Should().BeNull();
        account.LedgerEntries.Should().BeEmpty();
    }

    [Theory]
    [InlineData(AccountType.SystemSettlement)]
    [InlineData(AccountType.FeeRevenue)]
    [InlineData(AccountType.Suspense)]
    public void CreateSystemAccount_WithAllowNegativeBalanceFalse_ShouldDisableOverdraft(AccountType accountType)
    {
        var account = Account.CreateSystemAccount(
            $"SYS-NO-OD-{accountType}",
            Currency.USD,
            accountType,
            allowNegativeBalance: false);

        account.UserId.Should().Be(Guid.Empty);
        account.Type.Should().Be(accountType);
        account.AllowNegativeBalance.Should().BeFalse();
    }

    [Theory]
    [InlineData(AccountType.Customer)]
    [InlineData((AccountType)0)]
    [InlineData((AccountType)(-1))]
    [InlineData((AccountType)99)]
    public void CreateSystemAccount_WithCustomerOrUndefinedType_ShouldThrowArgumentException(AccountType invalidType)
    {
        var act = () => Account.CreateSystemAccount("SYS-INVALID-TYPE", Currency.USD, invalidType);

        act.Should().Throw<ArgumentException>()
            .WithParameterName("accountType")
            .WithMessage("*non-customer AccountType*");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateSystemAccount_WithBlankOrNullAccountNumber_ShouldThrowArgumentException(string? invalidAccountNumber)
    {
        var act = () => Account.CreateSystemAccount(
            invalidAccountNumber!,
            Currency.USD,
            AccountType.SystemSettlement);

        act.Should().Throw<ArgumentException>()
            .WithParameterName("accountNumber")
            .WithMessage("*Account number is required.*");
    }

    [Fact]
    public void Credit_WithPositiveAmounts_ShouldAccumulateAccuratelyAndStampUpdatedAtUtc()
    {
        var account = Account.Create(Guid.NewGuid(), "ACC-CRED-001", Currency.USD);
        account.UpdatedAtUtc.Should().BeNull();

        account.Credit(100.25m);
        account.CurrentBalance.Should().Be(100.25m);
        account.UpdatedAtUtc.Should().NotBeNull();
        account.UpdatedAtUtc!.Value.Kind.Should().Be(DateTimeKind.Utc);
        account.UpdatedAtUtc.Value.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));

        account.Credit(49.75m);
        account.Credit(0.01m);

        account.CurrentBalance.Should().Be(150.01m);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-0.01)]
    [InlineData(-250)]
    public void Credit_WithZeroOrNegativeAmount_ShouldThrowArgumentExceptionWithoutMutatingAccount(decimal invalidAmount)
    {
        var account = Account.Create(Guid.NewGuid(), "ACC-CRED-INV", Currency.USD);

        var act = () => account.Credit(invalidAmount);

        act.Should().Throw<ArgumentException>()
            .WithParameterName("amount")
            .WithMessage("*Credit amount must be positive.*");
        account.CurrentBalance.Should().Be(0m);
        account.UpdatedAtUtc.Should().BeNull();
    }

    [Fact]
    public void Credit_OnInactiveAccount_ShouldThrowInvalidOperationExceptionWithoutMutatingBalance()
    {
        var account = Account.Create(Guid.NewGuid(), "ACC-CRED-INACT", Currency.USD);
        account.Deactivate();

        var act = () => account.Credit(50m);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"*Account {account.AccountNumber} is not active.*");
        account.CurrentBalance.Should().Be(0m);
    }

    [Fact]
    public void Debit_PartialAndExactFullBalance_ShouldReduceBalanceToZeroAndStampUpdatedAtUtc()
    {
        var account = Account.Create(Guid.NewGuid(), "ACC-DEB-001", Currency.GBP);
        account.Credit(200.50m);

        account.Debit(75.25m);
        account.CurrentBalance.Should().Be(125.25m);
        account.UpdatedAtUtc.Should().NotBeNull();
        account.UpdatedAtUtc!.Value.Kind.Should().Be(DateTimeKind.Utc);

        account.Debit(125.25m);
        account.CurrentBalance.Should().Be(0m);
        account.UpdatedAtUtc.Should().NotBeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-0.01)]
    [InlineData(-100)]
    public void Debit_WithZeroOrNegativeAmount_ShouldThrowArgumentExceptionWithoutMutatingBalance(decimal invalidAmount)
    {
        var account = Account.Create(Guid.NewGuid(), "ACC-DEB-INV", Currency.USD);
        account.Credit(100m);

        var act = () => account.Debit(invalidAmount);

        act.Should().Throw<ArgumentException>()
            .WithParameterName("amount")
            .WithMessage("*Debit amount must be positive.*");
        account.CurrentBalance.Should().Be(100m);
    }

    [Fact]
    public void Debit_OnInactiveAccount_ShouldThrowInvalidOperationExceptionWithoutMutatingBalance()
    {
        var account = Account.Create(Guid.NewGuid(), "ACC-DEB-INACT", Currency.USD);
        account.Deactivate();

        var act = () => account.Debit(10m);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"*Account {account.AccountNumber} is not active.*");
        account.CurrentBalance.Should().Be(0m);
    }

    [Fact]
    public void Debit_OverdraftOnCustomerAccount_ShouldThrowInsufficientFundsExceptionAndPreserveBalance()
    {
        var account = Account.Create(Guid.NewGuid(), "ACC-DEB-OD", Currency.EUR);
        account.Credit(80.00m);

        var act = () => account.Debit(80.01m);

        var assertion = act.Should().Throw<InsufficientFundsException>();
        assertion.Which.AccountId.Should().Be(account.Id);
        assertion.Which.RequestedAmount.Should().Be(80.01m);
        assertion.Which.AvailableBalance.Should().Be(80.00m);
        account.CurrentBalance.Should().Be(80.00m);
    }

    [Fact]
    public void Debit_OverdraftOnSystemAccountWithAllowNegativeBalanceTrue_ShouldSucceedIntoNegativeBalance()
    {
        var settlement = Account.CreateSystemAccount(
            "SYS-SETTLE-OD",
            Currency.USD,
            AccountType.SystemSettlement,
            allowNegativeBalance: true);
        settlement.Credit(25m);

        settlement.Debit(100.50m);

        settlement.CurrentBalance.Should().Be(-75.50m);
        settlement.UpdatedAtUtc.Should().NotBeNull();
    }

    [Fact]
    public void Debit_OverdraftOnSystemAccountWithAllowNegativeBalanceFalse_ShouldThrowInsufficientFundsException()
    {
        var suspense = Account.CreateSystemAccount(
            "SYS-SUSP-CAP",
            Currency.USD,
            AccountType.Suspense,
            allowNegativeBalance: false);
        suspense.Credit(30m);

        var act = () => suspense.Debit(35m);

        var assertion = act.Should().Throw<InsufficientFundsException>();
        assertion.Which.AccountId.Should().Be(suspense.Id);
        assertion.Which.RequestedAmount.Should().Be(35m);
        assertion.Which.AvailableBalance.Should().Be(30m);
        suspense.CurrentBalance.Should().Be(30m);
    }

    [Fact]
    public void Deactivate_ZeroBalanceActiveAccount_ShouldDeactivateAndStampUpdatedAtUtc()
    {
        var account = Account.Create(Guid.NewGuid(), "ACC-DEACT-001", Currency.USD);

        account.Deactivate();

        account.IsActive.Should().BeFalse();
        account.UpdatedAtUtc.Should().NotBeNull();
        account.UpdatedAtUtc!.Value.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void Deactivate_PositiveBalanceCustomerAccount_ShouldThrowInvalidOperationException()
    {
        var account = Account.Create(Guid.NewGuid(), "ACC-DEACT-POS", Currency.USD);
        account.Credit(0.01m);

        var act = () => account.Deactivate();

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Cannot deactivate account with non-zero balance.*");
        account.IsActive.Should().BeTrue();
    }

    [Fact]
    public void Deactivate_NegativeBalanceSystemAccount_ShouldThrowInvalidOperationException()
    {
        var settlement = Account.CreateSystemAccount("SYS-DEACT-NEG", Currency.USD, AccountType.SystemSettlement);
        settlement.Debit(10m);

        var act = () => settlement.Deactivate();

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Cannot deactivate account with non-zero balance.*");
        settlement.IsActive.Should().BeTrue();
    }

    [Fact]
    public void Activate_InactiveAccount_ShouldReactivateStampUpdatedAtUtcAndAllowCreditsAndDebits()
    {
        var account = Account.Create(Guid.NewGuid(), "ACC-REACT-001", Currency.USD);
        account.Deactivate();
        account.IsActive.Should().BeFalse();

        account.Activate();

        account.IsActive.Should().BeTrue();
        account.UpdatedAtUtc.Should().NotBeNull();
        account.UpdatedAtUtc!.Value.Kind.Should().Be(DateTimeKind.Utc);

        account.Credit(100m);
        account.Debit(40m);
        account.CurrentBalance.Should().Be(60m);
    }

    [Fact]
    public void LedgerEntries_ShouldExposeReadOnlyWrapperThatCannotBeCastOrMutatedAsList()
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-RO-001", Currency.USD);
        var settlement = Account.CreateSystemAccount("SYS-RO-USD", Currency.USD, AccountType.SystemSettlement);
        LedgerPostingService.PostDeposit("TX-RO-001", customer, settlement, 50m);

        customer.LedgerEntries.Should().BeOfType<ReadOnlyCollection<LedgerEntry>>();
        (customer.LedgerEntries is List<LedgerEntry>).Should().BeFalse();

        var asCollection = (ICollection<LedgerEntry>)customer.LedgerEntries;
        asCollection.IsReadOnly.Should().BeTrue();

        var clearAct = () => asCollection.Clear();
        clearAct.Should().Throw<NotSupportedException>();
        customer.LedgerEntries.Should().HaveCount(1);
    }
}
