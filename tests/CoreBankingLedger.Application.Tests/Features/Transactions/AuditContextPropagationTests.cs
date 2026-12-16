using CoreBankingLedger.Application.Common.Interfaces;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Application.Features.Transactions;
using CoreBankingLedger.Application.Features.Transactions.ProcessDeposit;
using CoreBankingLedger.Application.Features.Transactions.ProcessWithdrawal;
using CoreBankingLedger.Application.Features.Transactions.TransferFunds;
using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Interfaces;
using FluentAssertions;
using Moq;

namespace CoreBankingLedger.Application.Tests.Features.Transactions;

public class AuditContextPropagationTests
{
    [Fact]
    public void NullAuditContextAccessor_ShouldExposeSingletonWithNullProperties()
    {
        NullAuditContextAccessor.Instance.ActorId.Should().BeNull();
        NullAuditContextAccessor.Instance.CorrelationId.Should().BeNull();
    }

    [Fact]
    public async Task ProcessDepositCommandHandler_ShouldPersistAndReturnAuditContextFromAccessor()
    {
        var customer = Account.Create(Guid.NewGuid(), "CBL-USD-AUD-DEP", Currency.USD);
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        var accountRepo = new Mock<IAccountRepository>();
        var txRepo = new Mock<ITransactionRepository>();
        var unitOfWork = CreatePassthroughUnitOfWork();

        accountRepo.Setup(r => r.GetByIdAsync(customer.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(customer);
        accountRepo.Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, It.IsAny<CancellationToken>()))
            .ReturnsAsync(settlement);
        txRepo.Setup(r => r.GetByReferenceAsync("DEP-AUDIT-01", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Transaction?)null);

        Transaction? persisted = null;
        txRepo.Setup(r => r.Add(It.IsAny<Transaction>())).Callback<Transaction>(t => persisted = t);

        var auditAccessor = new StubAuditContextAccessor("actor-deposit-1", "corr-deposit-1");
        var handler = new ProcessDepositCommandHandler(
            accountRepo.Object,
            txRepo.Object,
            unitOfWork.Object,
            auditContextAccessor: auditAccessor);

        var result = await handler.Handle(
            new ProcessDepositCommand(customer.Id, 150.00m, Currency.USD, "DEP-AUDIT-01"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ActorId.Should().Be("actor-deposit-1");
        result.Value.CorrelationId.Should().Be("corr-deposit-1");
        persisted!.ActorId.Should().Be("actor-deposit-1");
        persisted.CorrelationId.Should().Be("corr-deposit-1");
    }

    [Fact]
    public async Task ProcessWithdrawalCommandHandler_ShouldPersistAndReturnAuditContextFromAccessor()
    {
        var customer = Account.Create(Guid.NewGuid(), "CBL-USD-AUD-WDR", Currency.USD);
        customer.Credit(200.00m);
        var settlement = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        var accountRepo = new Mock<IAccountRepository>();
        var txRepo = new Mock<ITransactionRepository>();
        var unitOfWork = CreatePassthroughUnitOfWork();

        accountRepo.Setup(r => r.GetByIdAsync(customer.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(customer);
        accountRepo.Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, It.IsAny<CancellationToken>()))
            .ReturnsAsync(settlement);
        txRepo.Setup(r => r.GetByReferenceAsync("WDR-AUDIT-01", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Transaction?)null);

        Transaction? persisted = null;
        txRepo.Setup(r => r.Add(It.IsAny<Transaction>())).Callback<Transaction>(t => persisted = t);

        var auditAccessor = new StubAuditContextAccessor("actor-withdraw-2", "corr-withdraw-2");
        var handler = new ProcessWithdrawalCommandHandler(
            accountRepo.Object,
            txRepo.Object,
            unitOfWork.Object,
            auditContextAccessor: auditAccessor);

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(customer.Id, 75.00m, Currency.USD, "WDR-AUDIT-01"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ActorId.Should().Be("actor-withdraw-2");
        result.Value.CorrelationId.Should().Be("corr-withdraw-2");
        persisted!.ActorId.Should().Be("actor-withdraw-2");
        persisted.CorrelationId.Should().Be("corr-withdraw-2");
    }

    [Fact]
    public async Task TransferFundsCommandHandler_ShouldPersistAndReturnAuditContextFromAccessor()
    {
        var source = Account.Create(Guid.NewGuid(), "CBL-USD-AUD-SRC", Currency.USD);
        source.Credit(500.00m);
        var destination = Account.Create(Guid.NewGuid(), "CBL-USD-AUD-DST", Currency.USD);

        var accountRepo = new Mock<IAccountRepository>();
        var txRepo = new Mock<ITransactionRepository>();
        var unitOfWork = CreatePassthroughUnitOfWork();

        accountRepo.Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([source, destination]);
        txRepo.Setup(r => r.GetByReferenceAsync("TRF-AUDIT-01", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Transaction?)null);

        Transaction? persisted = null;
        txRepo.Setup(r => r.Add(It.IsAny<Transaction>())).Callback<Transaction>(t => persisted = t);

        var auditAccessor = new StubAuditContextAccessor("actor-transfer-3", "corr-transfer-3");
        var handler = new TransferFundsCommandHandler(
            accountRepo.Object,
            txRepo.Object,
            unitOfWork.Object,
            auditContextAccessor: auditAccessor);

        var result = await handler.Handle(
            new TransferFundsCommand(source.Id, destination.Id, 125.00m, Currency.USD, "TRF-AUDIT-01"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ActorId.Should().Be("actor-transfer-3");
        result.Value.CorrelationId.Should().Be("corr-transfer-3");
        persisted!.ActorId.Should().Be("actor-transfer-3");
        persisted.CorrelationId.Should().Be("corr-transfer-3");
    }

    private static Mock<IUnitOfWork> CreatePassthroughUnitOfWork()
    {
        var mock = new Mock<IUnitOfWork>();
        mock.Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                It.IsAny<CancellationToken>()))
            .Returns<Func<CancellationToken, Task<Result<TransactionDto>>>, CancellationToken>(
                (operation, ct) => operation(ct));
        mock.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(3);
        return mock;
    }

    private sealed class StubAuditContextAccessor(string? actorId, string? correlationId) : IAuditContextAccessor
    {
        public string? ActorId { get; } = actorId;
        public string? CorrelationId { get; } = correlationId;
    }
}
