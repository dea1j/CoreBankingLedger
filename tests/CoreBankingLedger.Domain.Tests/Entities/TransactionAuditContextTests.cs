using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Services;
using FluentAssertions;

namespace CoreBankingLedger.Domain.Tests.Entities;

public class TransactionAuditContextTests
{
    [Fact]
    public void TransactionFactories_ShouldTrimValidAuditContextAndNormalizeBlankValuesToNull()
    {
        var deposit = Transaction.CreateDeposit(
            "TX-AUDIT-DEP-1",
            100.00m,
            Currency.USD,
            actorId: "  actor-001  ",
            correlationId: "  corr-001  ");

        deposit.ActorId.Should().Be("actor-001");
        deposit.CorrelationId.Should().Be("corr-001");

        var withdrawal = Transaction.CreateWithdrawal(
            "TX-AUDIT-WDR-1",
            50.00m,
            Currency.USD,
            actorId: "   ",
            correlationId: "\t\n");

        withdrawal.ActorId.Should().BeNull();
        withdrawal.CorrelationId.Should().BeNull();

        var transfer = Transaction.CreateTransfer(
            "TX-AUDIT-TRF-1",
            25.00m,
            Currency.EUR,
            actorId: "svc-payments",
            correlationId: "corr-trf-99");

        transfer.ActorId.Should().Be("svc-payments");
        transfer.CorrelationId.Should().Be("corr-trf-99");
    }

    [Fact]
    public void LedgerPostingService_ShouldForwardActorIdAndCorrelationIdAcrossDepositWithdrawalAndTransfer()
    {
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var accountA = Account.Create(Guid.NewGuid(), "CBL-USD-AUDIT-A", Currency.USD);
        var accountB = Account.Create(Guid.NewGuid(), "CBL-USD-AUDIT-B", Currency.USD);

        var deposit = LedgerPostingService.PostDeposit(
            "TX-POST-AUDIT-DEP",
            accountA,
            settlement,
            300.00m,
            actorId: "  teller-7  ",
            correlationId: "  corr-dep-7  ");

        deposit.ActorId.Should().Be("teller-7");
        deposit.CorrelationId.Should().Be("corr-dep-7");

        var transfer = LedgerPostingService.PostTransfer(
            "TX-POST-AUDIT-TRF",
            accountA,
            accountB,
            120.00m,
            actorId: "svc-transfer",
            correlationId: "corr-trf-8");

        transfer.ActorId.Should().Be("svc-transfer");
        transfer.CorrelationId.Should().Be("corr-trf-8");

        var withdrawal = LedgerPostingService.PostWithdrawal(
            "TX-POST-AUDIT-WDR",
            accountB,
            settlement,
            40.00m,
            actorId: "atm-node-3",
            correlationId: "corr-wdr-9");

        withdrawal.ActorId.Should().Be("atm-node-3");
        withdrawal.CorrelationId.Should().Be("corr-wdr-9");
    }
}
