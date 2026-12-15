using System.Reflection;
using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Entities.Base;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Services;
using FluentAssertions;

namespace CoreBankingLedger.Domain.Tests.Entities;

public class LedgerEntryTests
{
    private static readonly MethodInfo CreateMethod =
        typeof(LedgerEntry).GetMethod("Create", BindingFlags.NonPublic | BindingFlags.Static)!;

    [Fact]
    public void LedgerEntry_ShouldInheritImmutableEntityDirectly_AndHaveNoMutationMembers()
    {
        typeof(LedgerEntry).BaseType.Should().Be(typeof(ImmutableEntity));
        typeof(LedgerEntry).IsAssignableTo(typeof(BaseEntity)).Should().BeFalse();

        typeof(LedgerEntry).GetProperty("UpdatedAtUtc", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Should().BeNull();
        typeof(LedgerEntry).GetMethod("MarkAsModified", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Should().BeNull();

        var sequenceProperty = typeof(LedgerEntry).GetProperty(nameof(LedgerEntry.SequenceNumber));
        sequenceProperty.Should().NotBeNull();
        sequenceProperty!.SetMethod.Should().NotBeNull();
        sequenceProperty.SetMethod!.IsPrivate.Should().BeTrue();
    }

    [Fact]
    public void PostedEntries_ShouldRecordSignedAmountsMatchingPostOperationBalancesAndShareExactInstances()
    {
        var customer = Account.Create(Guid.NewGuid(), "ACC-LE-001", Currency.USD);
        var recipient = Account.Create(Guid.NewGuid(), "ACC-LE-002", Currency.USD);
        var settlement = Account.CreateSystemAccount("SYS-LE-USD", Currency.USD, AccountType.SystemSettlement);

        var deposit = LedgerPostingService.PostDeposit("TX-LE-DEP", customer, settlement, 300.00m);

        var depositDebit = deposit.LedgerEntries.Single(e => e.Amount < 0);
        var depositCredit = deposit.LedgerEntries.Single(e => e.Amount > 0);

        depositDebit.Id.Should().NotBe(Guid.Empty);
        depositDebit.CreatedAtUtc.Kind.Should().Be(DateTimeKind.Utc);
        depositDebit.Amount.Should().Be(-300.00m);
        depositDebit.BalanceAfter.Should().Be(-300.00m);
        depositDebit.BalanceAfter.Should().Be(settlement.CurrentBalance);
        depositDebit.AccountId.Should().Be(settlement.Id);
        depositDebit.Account.Should().BeSameAs(settlement);
        depositDebit.TransactionId.Should().Be(deposit.Id);
        depositDebit.Transaction.Should().BeSameAs(deposit);
        depositDebit.SequenceNumber.Should().Be(0L);

        depositCredit.Id.Should().NotBe(Guid.Empty);
        depositCredit.CreatedAtUtc.Kind.Should().Be(DateTimeKind.Utc);
        depositCredit.Amount.Should().Be(300.00m);
        depositCredit.BalanceAfter.Should().Be(300.00m);
        depositCredit.BalanceAfter.Should().Be(customer.CurrentBalance);
        depositCredit.AccountId.Should().Be(customer.Id);
        depositCredit.Account.Should().BeSameAs(customer);
        depositCredit.TransactionId.Should().Be(deposit.Id);
        depositCredit.Transaction.Should().BeSameAs(deposit);
        depositCredit.SequenceNumber.Should().Be(0L);

        settlement.LedgerEntries.Should().ContainSingle().Which.Should().BeSameAs(depositDebit);
        customer.LedgerEntries.Should().ContainSingle().Which.Should().BeSameAs(depositCredit);

        var transfer = LedgerPostingService.PostTransfer("TX-LE-TRF", customer, recipient, 125.40m);
        var transferDebit = transfer.LedgerEntries.Single(e => e.AccountId == customer.Id);
        var transferCredit = transfer.LedgerEntries.Single(e => e.AccountId == recipient.Id);

        transferDebit.Amount.Should().Be(-125.40m);
        transferDebit.BalanceAfter.Should().Be(174.60m);
        transferDebit.BalanceAfter.Should().Be(customer.CurrentBalance);
        transferDebit.SequenceNumber.Should().Be(0L);

        transferCredit.Amount.Should().Be(125.40m);
        transferCredit.BalanceAfter.Should().Be(125.40m);
        transferCredit.BalanceAfter.Should().Be(recipient.CurrentBalance);
        transferCredit.SequenceNumber.Should().Be(0L);

        customer.LedgerEntries.Should().HaveCount(2);
        customer.LedgerEntries.Last().Should().BeSameAs(transferDebit);
        recipient.LedgerEntries.Should().ContainSingle().Which.Should().BeSameAs(transferCredit);

        var withdrawal = LedgerPostingService.PostWithdrawal("TX-LE-WDR", customer, settlement, 74.60m);
        var withdrawalDebit = withdrawal.LedgerEntries.Single(e => e.AccountId == customer.Id);
        var withdrawalCredit = withdrawal.LedgerEntries.Single(e => e.AccountId == settlement.Id);

        withdrawalDebit.Amount.Should().Be(-74.60m);
        withdrawalDebit.BalanceAfter.Should().Be(100.00m);
        withdrawalDebit.BalanceAfter.Should().Be(customer.CurrentBalance);

        withdrawalCredit.Amount.Should().Be(74.60m);
        withdrawalCredit.BalanceAfter.Should().Be(-225.40m);
        withdrawalCredit.BalanceAfter.Should().Be(settlement.CurrentBalance);

        customer.LedgerEntries.Should().HaveCount(3);
        customer.LedgerEntries.Sum(e => e.Amount).Should().Be(customer.CurrentBalance);
        settlement.LedgerEntries.Sum(e => e.Amount).Should().Be(settlement.CurrentBalance);
        recipient.LedgerEntries.Sum(e => e.Amount).Should().Be(recipient.CurrentBalance);
    }

    [Fact]
    public void Create_WithNullTransaction_ShouldThrowArgumentNullException()
    {
        var account = Account.Create(Guid.NewGuid(), "ACC-LE-NULL-TX", Currency.USD);

        var act = () => InvokeCreate(null!, account, 50m, 50m);

        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("transaction");
    }

    [Fact]
    public void Create_WithNullAccount_ShouldThrowArgumentNullException()
    {
        var transaction = Transaction.CreateDeposit("TX-LE-NULL-ACC", 50m, Currency.USD);

        var act = () => InvokeCreate(transaction, null!, 50m, 50m);

        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("account");
    }

    [Fact]
    public void Create_WithZeroAmount_ShouldThrowArgumentException()
    {
        var transaction = Transaction.CreateDeposit("TX-LE-ZERO", 50m, Currency.USD);
        var account = Account.Create(Guid.NewGuid(), "ACC-LE-ZERO", Currency.USD);

        var act = () => InvokeCreate(transaction, account, 0m, 0m);

        act.Should().Throw<ArgumentException>()
            .WithParameterName("amount")
            .WithMessage("*Ledger entry amount cannot be zero.*");
    }

    private static LedgerEntry InvokeCreate(Transaction? transaction, Account? account, decimal amount, decimal balanceAfter)
    {
        try
        {
            return (LedgerEntry)CreateMethod.Invoke(null, [transaction, account, amount, balanceAfter])!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            throw ex.InnerException;
        }
    }
}
