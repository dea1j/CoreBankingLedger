using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;
using CoreBankingLedger.Domain.Services;
using FluentAssertions;

namespace CoreBankingLedger.Domain.Tests.Services;

public class LedgerPostingServiceTests
{
    [Fact]
    public void PostDeposit_ShouldProduceBalancedTwoLegEntries_AndSynchronizeAccountBalances()
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-DEP-001", Currency.USD);
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        var transaction = LedgerPostingService.PostDeposit(
            "TX-DEP-001",
            customer,
            settlement,
            250.50m,
            description: "Initial deposit",
            metadata: "{\"channel\":\"wire\"}");

        transaction.Reference.Should().Be("TX-DEP-001");
        transaction.Type.Should().Be(TransactionType.Deposit);
        transaction.Amount.Should().Be(250.50m);
        transaction.Currency.Should().Be(Currency.USD);
        transaction.Description.Should().Be("Initial deposit");
        transaction.Metadata.Should().Be("{\"channel\":\"wire\"}");
        transaction.LedgerEntries.Should().HaveCount(2);
        transaction.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);

        customer.CurrentBalance.Should().Be(250.50m);
        settlement.CurrentBalance.Should().Be(-250.50m);

        var debitEntry = transaction.LedgerEntries.Single(e => e.AccountId == settlement.Id);
        debitEntry.Amount.Should().Be(-250.50m);
        debitEntry.BalanceAfter.Should().Be(settlement.CurrentBalance);
        debitEntry.TransactionId.Should().Be(transaction.Id);

        var creditEntry = transaction.LedgerEntries.Single(e => e.AccountId == customer.Id);
        creditEntry.Amount.Should().Be(250.50m);
        creditEntry.BalanceAfter.Should().Be(customer.CurrentBalance);
        creditEntry.TransactionId.Should().Be(transaction.Id);

        customer.LedgerEntries.Should().ContainSingle().Which.Should().BeSameAs(creditEntry);
        settlement.LedgerEntries.Should().ContainSingle().Which.Should().BeSameAs(debitEntry);
    }

    [Fact]
    public void PostWithdrawal_ShouldProduceBalancedTwoLegEntries_AndSynchronizeAccountBalances()
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-WDR-001", Currency.EUR);
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-EUR", Currency.EUR, AccountType.SystemSettlement);

        LedgerPostingService.PostDeposit("TX-WDR-SEED", customer, settlement, 500.00m);

        var withdrawal = LedgerPostingService.PostWithdrawal(
            "TX-WDR-001",
            customer,
            settlement,
            175.25m,
            description: "ATM withdrawal");

        withdrawal.Type.Should().Be(TransactionType.Withdrawal);
        withdrawal.Amount.Should().Be(175.25m);
        withdrawal.Currency.Should().Be(Currency.EUR);
        withdrawal.LedgerEntries.Should().HaveCount(2);
        withdrawal.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);

        customer.CurrentBalance.Should().Be(324.75m);
        settlement.CurrentBalance.Should().Be(-324.75m);

        var debitEntry = withdrawal.LedgerEntries.Single(e => e.AccountId == customer.Id);
        debitEntry.Amount.Should().Be(-175.25m);
        debitEntry.BalanceAfter.Should().Be(324.75m);

        var creditEntry = withdrawal.LedgerEntries.Single(e => e.AccountId == settlement.Id);
        creditEntry.Amount.Should().Be(175.25m);
        creditEntry.BalanceAfter.Should().Be(-324.75m);

        customer.LedgerEntries.Should().HaveCount(2);
        settlement.LedgerEntries.Should().HaveCount(2);
    }

    [Fact]
    public void PostTransfer_ShouldProduceBalancedTwoLegEntries_AndSynchronizeAccountBalances()
    {
        var source = Account.Create(Guid.NewGuid(), "ACC-TRF-SRC", Currency.GBP);
        var destination = Account.Create(Guid.NewGuid(), "ACC-TRF-DST", Currency.GBP);
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-GBP", Currency.GBP, AccountType.SystemSettlement);

        LedgerPostingService.PostDeposit("TX-TRF-SEED", source, settlement, 400.00m);

        var transfer = LedgerPostingService.PostTransfer(
            "TX-TRF-001",
            source,
            destination,
            125.00m,
            description: "Peer transfer");

        transfer.Type.Should().Be(TransactionType.Transfer);
        transfer.Amount.Should().Be(125.00m);
        transfer.Currency.Should().Be(Currency.GBP);
        transfer.LedgerEntries.Should().HaveCount(2);
        transfer.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);

        source.CurrentBalance.Should().Be(275.00m);
        destination.CurrentBalance.Should().Be(125.00m);

        var debitEntry = transfer.LedgerEntries.Single(e => e.AccountId == source.Id);
        debitEntry.Amount.Should().Be(-125.00m);
        debitEntry.BalanceAfter.Should().Be(source.CurrentBalance);

        var creditEntry = transfer.LedgerEntries.Single(e => e.AccountId == destination.Id);
        creditEntry.Amount.Should().Be(125.00m);
        creditEntry.BalanceAfter.Should().Be(destination.CurrentBalance);

        source.LedgerEntries.Should().HaveCount(2);
        destination.LedgerEntries.Should().ContainSingle().Which.Should().BeSameAs(creditEntry);
    }

    [Fact]
    public void PostTransfer_SelfTransfer_ShouldThrowInvalidTransferException_WithZeroMutation()
    {
        var account = Account.Create(Guid.NewGuid(), "ACC-SELF-001", Currency.USD);
        account.Credit(200m);
        var balanceBefore = account.CurrentBalance;
        var updatedAtBefore = account.UpdatedAtUtc;
        var entriesBefore = account.LedgerEntries.Count;

        var act = () => LedgerPostingService.PostTransfer("TX-SELF-001", account, account, 50m);

        act.Should().Throw<InvalidTransferException>();
        account.CurrentBalance.Should().Be(balanceBefore);
        account.UpdatedAtUtc.Should().Be(updatedAtBefore);
        account.LedgerEntries.Should().HaveCount(entriesBefore);
    }

    [Fact]
    public void PostTransfer_CurrencyMismatch_ShouldThrowCurrencyMismatchException_WithZeroMutation()
    {
        var source = Account.Create(Guid.NewGuid(), "ACC-CURR-USD", Currency.USD);
        var destination = Account.Create(Guid.NewGuid(), "ACC-CURR-EUR", Currency.EUR);
        source.Credit(300m);

        var sourceSnapshot = Snapshot(source);
        var destSnapshot = Snapshot(destination);

        var act = () => LedgerPostingService.PostTransfer("TX-CURR-001", source, destination, 100m);

        var assertion = act.Should().Throw<CurrencyMismatchException>();
        assertion.Which.ExpectedCurrency.Should().Be(Currency.USD);
        assertion.Which.ActualCurrency.Should().Be(Currency.EUR);

        AssertUnchanged(source, sourceSnapshot);
        AssertUnchanged(destination, destSnapshot);
    }

    [Fact]
    public void PostDeposit_CurrencyMismatch_ShouldThrowCurrencyMismatchException_WithZeroMutation()
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-DEP-NGN", Currency.NGN);
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        var customerSnapshot = Snapshot(customer);
        var settlementSnapshot = Snapshot(settlement);

        var act = () => LedgerPostingService.PostDeposit("TX-DEP-CURR", customer, settlement, 100m);

        var assertion = act.Should().Throw<CurrencyMismatchException>();
        assertion.Which.ExpectedCurrency.Should().Be(Currency.NGN);
        assertion.Which.ActualCurrency.Should().Be(Currency.USD);

        AssertUnchanged(customer, customerSnapshot);
        AssertUnchanged(settlement, settlementSnapshot);
    }

    [Fact]
    public void PostWithdrawal_CurrencyMismatch_ShouldThrowCurrencyMismatchException_WithZeroMutation()
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-WDR-USD", Currency.USD);
        customer.Credit(200m);
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-GBP", Currency.GBP, AccountType.SystemSettlement);

        var customerSnapshot = Snapshot(customer);
        var settlementSnapshot = Snapshot(settlement);

        var act = () => LedgerPostingService.PostWithdrawal("TX-WDR-CURR", customer, settlement, 50m);

        var assertion = act.Should().Throw<CurrencyMismatchException>();
        assertion.Which.ExpectedCurrency.Should().Be(Currency.USD);
        assertion.Which.ActualCurrency.Should().Be(Currency.GBP);

        AssertUnchanged(customer, customerSnapshot);
        AssertUnchanged(settlement, settlementSnapshot);
    }

    [Theory]
    [InlineData(AccountType.FeeRevenue)]
    [InlineData(AccountType.Suspense)]
    public void PostDeposit_NonSettlementSystemAccount_ShouldThrowInvalidTransferException_WithZeroMutation(
        AccountType invalidSystemType)
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-DEP-TYPE", Currency.USD);
        var wrongSystemAccount = Account.CreateSystemAccount($"SYS-{invalidSystemType}-USD", Currency.USD, invalidSystemType);

        var customerSnapshot = Snapshot(customer);
        var systemSnapshot = Snapshot(wrongSystemAccount);

        var act = () => LedgerPostingService.PostDeposit("TX-DEP-TYPE", customer, wrongSystemAccount, 100m);

        act.Should().Throw<InvalidTransferException>();
        AssertUnchanged(customer, customerSnapshot);
        AssertUnchanged(wrongSystemAccount, systemSnapshot);
    }

    [Fact]
    public void PostDeposit_CustomerAccountAsSettlementCounterparty_ShouldThrowInvalidTransferException_WithZeroMutation()
    {
        var customer1 = Account.Create(Guid.NewGuid(), "ACC-DEP-C1", Currency.USD);
        var customer2 = Account.Create(Guid.NewGuid(), "ACC-DEP-C2", Currency.USD);
        customer2.Credit(500m);

        var c1Snapshot = Snapshot(customer1);
        var c2Snapshot = Snapshot(customer2);

        var act = () => LedgerPostingService.PostDeposit("TX-DEP-CUST", customer1, customer2, 100m);

        act.Should().Throw<InvalidTransferException>();
        AssertUnchanged(customer1, c1Snapshot);
        AssertUnchanged(customer2, c2Snapshot);
    }

    [Theory]
    [InlineData(AccountType.FeeRevenue)]
    [InlineData(AccountType.Suspense)]
    public void PostWithdrawal_NonSettlementSystemAccount_ShouldThrowInvalidTransferException_WithZeroMutation(
        AccountType invalidSystemType)
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-WDR-TYPE", Currency.USD);
        customer.Credit(200m);
        var wrongSystemAccount = Account.CreateSystemAccount($"SYS-{invalidSystemType}-USD", Currency.USD, invalidSystemType);

        var customerSnapshot = Snapshot(customer);
        var systemSnapshot = Snapshot(wrongSystemAccount);

        var act = () => LedgerPostingService.PostWithdrawal("TX-WDR-TYPE", customer, wrongSystemAccount, 50m);

        act.Should().Throw<InvalidTransferException>();
        AssertUnchanged(customer, customerSnapshot);
        AssertUnchanged(wrongSystemAccount, systemSnapshot);
    }

    [Fact]
    public void PostDeposit_NonCustomerTargetAccount_ShouldThrowInvalidTransferException_WithZeroMutation()
    {
        var feeAccount = Account.CreateSystemAccount("SYS-FEE-USD", Currency.USD, AccountType.FeeRevenue);
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        var feeSnapshot = Snapshot(feeAccount);
        var settlementSnapshot = Snapshot(settlement);

        var act = () => LedgerPostingService.PostDeposit("TX-DEP-SYS", feeAccount, settlement, 100m);

        act.Should().Throw<InvalidTransferException>();
        AssertUnchanged(feeAccount, feeSnapshot);
        AssertUnchanged(settlement, settlementSnapshot);
    }

    [Fact]
    public void PostWithdrawal_NonCustomerSourceAccount_ShouldThrowInvalidTransferException_WithZeroMutation()
    {
        var suspenseAccount = Account.CreateSystemAccount("SYS-SUSP-USD", Currency.USD, AccountType.Suspense);
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        var suspenseSnapshot = Snapshot(suspenseAccount);
        var settlementSnapshot = Snapshot(settlement);

        var act = () => LedgerPostingService.PostWithdrawal("TX-WDR-SYS", suspenseAccount, settlement, 100m);

        act.Should().Throw<InvalidTransferException>();
        AssertUnchanged(suspenseAccount, suspenseSnapshot);
        AssertUnchanged(settlement, settlementSnapshot);
    }

    [Fact]
    public void PostTransfer_InactiveDestinationAccount_ShouldThrowInvalidOperationException_WithoutMutatingSourceAccount()
    {
        var source = Account.Create(Guid.NewGuid(), "ACC-ACT-SRC", Currency.USD);
        source.Credit(500m);
        var destination = Account.Create(Guid.NewGuid(), "ACC-INACT-DST", Currency.USD);
        destination.Deactivate();

        var sourceSnapshot = Snapshot(source);
        var destSnapshot = Snapshot(destination);

        var act = () => LedgerPostingService.PostTransfer("TX-INACT-DST", source, destination, 100m);

        act.Should().Throw<InvalidOperationException>();
        AssertUnchanged(source, sourceSnapshot);
        AssertUnchanged(destination, destSnapshot);
    }

    [Fact]
    public void PostTransfer_InactiveSourceAccount_ShouldThrowInvalidOperationException_WithoutMutatingDestinationAccount()
    {
        var source = Account.Create(Guid.NewGuid(), "ACC-INACT-SRC", Currency.USD);
        source.Deactivate();
        var destination = Account.Create(Guid.NewGuid(), "ACC-ACT-DST", Currency.USD);

        var sourceSnapshot = Snapshot(source);
        var destSnapshot = Snapshot(destination);

        var act = () => LedgerPostingService.PostTransfer("TX-INACT-SRC", source, destination, 100m);

        act.Should().Throw<InvalidOperationException>();
        AssertUnchanged(source, sourceSnapshot);
        AssertUnchanged(destination, destSnapshot);
    }

    [Fact]
    public void PostDeposit_InactiveCustomerAccount_ShouldThrowInvalidOperationException_WithoutMutatingSettlementAccount()
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-INACT-DEP", Currency.USD);
        customer.Deactivate();
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        var customerSnapshot = Snapshot(customer);
        var settlementSnapshot = Snapshot(settlement);

        var act = () => LedgerPostingService.PostDeposit("TX-INACT-DEP", customer, settlement, 100m);

        act.Should().Throw<InvalidOperationException>();
        AssertUnchanged(customer, customerSnapshot);
        AssertUnchanged(settlement, settlementSnapshot);
    }

    [Fact]
    public void PostWithdrawal_InactiveSettlementAccount_ShouldThrowInvalidOperationException_WithoutMutatingCustomerAccount()
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-ACT-WDR", Currency.USD);
        customer.Credit(200m);
        var settlement = Account.CreateSystemAccount("SYS-INACT-SETTLE", Currency.USD, AccountType.SystemSettlement);
        settlement.Deactivate();

        var customerSnapshot = Snapshot(customer);
        var settlementSnapshot = Snapshot(settlement);

        var act = () => LedgerPostingService.PostWithdrawal("TX-INACT-WDR", customer, settlement, 50m);

        act.Should().Throw<InvalidOperationException>();
        AssertUnchanged(customer, customerSnapshot);
        AssertUnchanged(settlement, settlementSnapshot);
    }

    [Fact]
    public void PostWithdrawal_InsufficientFunds_ShouldThrowInsufficientFundsException_WithZeroMutation()
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-NSF-WDR", Currency.USD);
        customer.Credit(40m);
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        var customerSnapshot = Snapshot(customer);
        var settlementSnapshot = Snapshot(settlement);

        var act = () => LedgerPostingService.PostWithdrawal("TX-NSF-WDR", customer, settlement, 50m);

        var assertion = act.Should().Throw<InsufficientFundsException>();
        assertion.Which.AccountId.Should().Be(customer.Id);
        assertion.Which.RequestedAmount.Should().Be(50m);
        assertion.Which.AvailableBalance.Should().Be(40m);

        AssertUnchanged(customer, customerSnapshot);
        AssertUnchanged(settlement, settlementSnapshot);
    }

    [Fact]
    public void PostTransfer_InsufficientFunds_ShouldThrowInsufficientFundsException_WithZeroMutation()
    {
        var source = Account.Create(Guid.NewGuid(), "ACC-NSF-SRC", Currency.USD);
        source.Credit(25m);
        var destination = Account.Create(Guid.NewGuid(), "ACC-NSF-DST", Currency.USD);

        var sourceSnapshot = Snapshot(source);
        var destSnapshot = Snapshot(destination);

        var act = () => LedgerPostingService.PostTransfer("TX-NSF-TRF", source, destination, 100m);

        var assertion = act.Should().Throw<InsufficientFundsException>();
        assertion.Which.AccountId.Should().Be(source.Id);
        assertion.Which.RequestedAmount.Should().Be(100m);
        assertion.Which.AvailableBalance.Should().Be(25m);

        AssertUnchanged(source, sourceSnapshot);
        AssertUnchanged(destination, destSnapshot);
    }

    [Fact]
    public void PostDeposit_SettlementAccountDisallowingNegativeBalance_ShouldThrowInsufficientFundsException_WithZeroMutation()
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-NSF-DEP", Currency.USD);
        var cappedSettlement = Account.CreateSystemAccount(
            "SYS-SETTLE-CAP",
            Currency.USD,
            AccountType.SystemSettlement,
            allowNegativeBalance: false);

        var customerSnapshot = Snapshot(customer);
        var settlementSnapshot = Snapshot(cappedSettlement);

        var act = () => LedgerPostingService.PostDeposit("TX-NSF-DEP", customer, cappedSettlement, 100m);

        act.Should().Throw<InsufficientFundsException>()
            .Where(ex => ex.AccountId == cappedSettlement.Id && ex.RequestedAmount == 100m && ex.AvailableBalance == 0m);

        AssertUnchanged(customer, customerSnapshot);
        AssertUnchanged(cappedSettlement, settlementSnapshot);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public void PostOperations_NonPositiveAmount_ShouldThrowArgumentException_WithZeroMutation(decimal invalidAmount)
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-AMT-001", Currency.USD);
        customer.Credit(100m);
        var otherCustomer = Account.Create(Guid.NewGuid(), "ACC-AMT-002", Currency.USD);
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        var customerSnapshot = Snapshot(customer);
        var otherSnapshot = Snapshot(otherCustomer);
        var settlementSnapshot = Snapshot(settlement);

        var depositAct = () => LedgerPostingService.PostDeposit("TX-AMT-1", customer, settlement, invalidAmount);
        var withdrawalAct = () => LedgerPostingService.PostWithdrawal("TX-AMT-2", customer, settlement, invalidAmount);
        var transferAct = () => LedgerPostingService.PostTransfer("TX-AMT-3", customer, otherCustomer, invalidAmount);

        depositAct.Should().Throw<ArgumentException>().WithParameterName("amount");
        withdrawalAct.Should().Throw<ArgumentException>().WithParameterName("amount");
        transferAct.Should().Throw<ArgumentException>().WithParameterName("amount");

        AssertUnchanged(customer, customerSnapshot);
        AssertUnchanged(otherCustomer, otherSnapshot);
        AssertUnchanged(settlement, settlementSnapshot);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void PostOperations_BlankReference_ShouldThrowArgumentException_WithZeroMutation(string invalidReference)
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-REF-001", Currency.USD);
        customer.Credit(100m);
        var otherCustomer = Account.Create(Guid.NewGuid(), "ACC-REF-002", Currency.USD);
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        var customerSnapshot = Snapshot(customer);
        var otherSnapshot = Snapshot(otherCustomer);
        var settlementSnapshot = Snapshot(settlement);

        var depositAct = () => LedgerPostingService.PostDeposit(invalidReference, customer, settlement, 10m);
        var withdrawalAct = () => LedgerPostingService.PostWithdrawal(invalidReference, customer, settlement, 10m);
        var transferAct = () => LedgerPostingService.PostTransfer(invalidReference, customer, otherCustomer, 10m);

        depositAct.Should().Throw<ArgumentException>().WithParameterName("reference");
        withdrawalAct.Should().Throw<ArgumentException>().WithParameterName("reference");
        transferAct.Should().Throw<ArgumentException>().WithParameterName("reference");

        AssertUnchanged(customer, customerSnapshot);
        AssertUnchanged(otherCustomer, otherSnapshot);
        AssertUnchanged(settlement, settlementSnapshot);
    }

    [Fact]
    public void PostOperations_NullAccounts_ShouldThrowArgumentNullException()
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-NULL-001", Currency.USD);
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        ((Action)(() => LedgerPostingService.PostDeposit("TX-N1", null!, settlement, 10m)))
            .Should().Throw<ArgumentNullException>().WithParameterName("customerAccount");
        ((Action)(() => LedgerPostingService.PostDeposit("TX-N2", customer, null!, 10m)))
            .Should().Throw<ArgumentNullException>().WithParameterName("systemSettlementAccount");
        ((Action)(() => LedgerPostingService.PostWithdrawal("TX-N3", null!, settlement, 10m)))
            .Should().Throw<ArgumentNullException>().WithParameterName("customerAccount");
        ((Action)(() => LedgerPostingService.PostWithdrawal("TX-N4", customer, null!, 10m)))
            .Should().Throw<ArgumentNullException>().WithParameterName("systemSettlementAccount");
        ((Action)(() => LedgerPostingService.PostTransfer("TX-N5", null!, customer, 10m)))
            .Should().Throw<ArgumentNullException>().WithParameterName("sourceAccount");
        ((Action)(() => LedgerPostingService.PostTransfer("TX-N6", customer, null!, 10m)))
            .Should().Throw<ArgumentNullException>().WithParameterName("destinationAccount");
    }

    private sealed record AccountSnapshot(decimal Balance, DateTime? UpdatedAtUtc, int EntryCount);

    private static AccountSnapshot Snapshot(Account account) =>
        new(account.CurrentBalance, account.UpdatedAtUtc, account.LedgerEntries.Count);

    private static void AssertUnchanged(Account account, AccountSnapshot expected)
    {
        account.CurrentBalance.Should().Be(expected.Balance);
        account.UpdatedAtUtc.Should().Be(expected.UpdatedAtUtc);
        account.LedgerEntries.Should().HaveCount(expected.EntryCount);
    }
}
