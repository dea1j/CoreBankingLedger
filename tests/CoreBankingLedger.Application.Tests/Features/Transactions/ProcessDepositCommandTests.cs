using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Application.Common.Validation;
using CoreBankingLedger.Application.Features.Transactions;
using CoreBankingLedger.Application.Features.Transactions.ProcessDeposit;
using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;
using CoreBankingLedger.Domain.Interfaces;
using CoreBankingLedger.Domain.Services;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace CoreBankingLedger.Application.Tests.Features.Transactions;

public class ProcessDepositCommandTests
{
    private readonly Mock<IAccountRepository> _accountRepositoryMock = new();
    private readonly Mock<ITransactionRepository> _transactionRepositoryMock = new();
    private readonly Mock<IUnitOfWork> _unitOfWorkMock = new();
    private readonly ProcessDepositCommandValidator _validator = new();

    private ProcessDepositCommandHandler CreateHandler() =>
        new(_accountRepositoryMock.Object, _transactionRepositoryMock.Object, _unitOfWorkMock.Object);

    private void SetupUnitOfWorkExecution(CancellationToken expectedToken)
    {
        _unitOfWorkMock
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                expectedToken))
            .Returns<Func<CancellationToken, Task<Result<TransactionDto>>>, CancellationToken>(
                (operation, ct) => operation(ct));
    }

    #region Happy Path Tests

    [Fact]
    public async Task Handle_WhenDepositIsValid_ShouldPostBalancedDoubleEntryPersistAndReturnTransactionDto()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000001", Currency.USD);
        customerAccount.Credit(100.00m);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-2026-0001", cts.Token))
            .ReturnsAsync((Transaction?)null);

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);

        _accountRepositoryMock
            .Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, cts.Token))
            .ReturnsAsync(settlementAccount);

        Transaction? persistedTransaction = null;
        _transactionRepositoryMock
            .Setup(r => r.Add(It.IsAny<Transaction>()))
            .Callback<Transaction>(tx => persistedTransaction = tx);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ReturnsAsync(3);

        var command = new ProcessDepositCommand(
            AccountId: customerAccount.Id,
            Amount: 250.75m,
            Currency: Currency.USD,
            Reference: "  DEP-2026-0001  ",
            Description: "Payroll deposit",
            Metadata: "{\"channel\":\"wire\",\"batch\":42}");

        var handler = CreateHandler();

        var result = await handler.Handle(command, cts.Token);

        result.IsSuccess.Should().BeTrue();
        persistedTransaction.Should().NotBeNull();

        var dto = result.Value;
        dto.Id.Should().Be(persistedTransaction!.Id);
        dto.Reference.Should().Be("DEP-2026-0001");
        dto.Type.Should().Be(TransactionType.Deposit);
        dto.Amount.Should().Be(250.75m);
        dto.Currency.Should().Be(Currency.USD);
        dto.Description.Should().Be("Payroll deposit");
        dto.Metadata.Should().Be("{\"channel\":\"wire\",\"batch\":42}");
        dto.ProcessedAtUtc.Should().Be(persistedTransaction.ProcessedAtUtc);
        dto.CreatedAtUtc.Should().Be(persistedTransaction.CreatedAtUtc);

        dto.LedgerEntries.Should().HaveCount(2);
        dto.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);

        var customerLeg = dto.LedgerEntries.Should().ContainSingle(e => e.AccountId == customerAccount.Id).Subject;
        customerLeg.Amount.Should().Be(250.75m);
        customerLeg.BalanceAfter.Should().Be(350.75m);
        customerLeg.TransactionId.Should().Be(persistedTransaction.Id);

        var settlementLeg = dto.LedgerEntries.Should().ContainSingle(e => e.AccountId == settlementAccount.Id).Subject;
        settlementLeg.Amount.Should().Be(-250.75m);
        settlementLeg.BalanceAfter.Should().Be(-250.75m);
        settlementLeg.TransactionId.Should().Be(persistedTransaction.Id);

        customerAccount.CurrentBalance.Should().Be(350.75m);
        settlementAccount.CurrentBalance.Should().Be(-250.75m);

        _transactionRepositoryMock.Verify(r => r.GetByReferenceAsync("DEP-2026-0001", cts.Token), Times.Once);
        _unitOfWorkMock.Verify(
            u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                cts.Token),
            Times.Once);
        _accountRepositoryMock.Verify(r => r.GetByIdAsync(customerAccount.Id, cts.Token), Times.Once);
        _accountRepositoryMock.Verify(
            r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, cts.Token),
            Times.Once);
        _transactionRepositoryMock.Verify(r => r.Add(persistedTransaction), Times.Once);
        _accountRepositoryMock.Verify(r => r.Update(customerAccount), Times.Once);
        _accountRepositoryMock.Verify(r => r.Update(settlementAccount), Times.Once);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(cts.Token), Times.Once);
    }

    #endregion

    #region Idempotency & Race Recovery Tests

    [Fact]
    public async Task Handle_WhenExistingDepositMatchesRequest_ShouldReplayIdempotentlyWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000002", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var existingTransaction = LedgerPostingService.PostDeposit(
            "DEP-IDEM-001",
            customerAccount,
            settlementAccount,
            500.00m,
            "Initial deposit",
            "{\"source\":\"ach\"}");

        using var cts = new CancellationTokenSource();

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-IDEM-001", cts.Token))
            .ReturnsAsync(existingTransaction);

        var command = new ProcessDepositCommand(
            AccountId: customerAccount.Id,
            Amount: 500.00m,
            Currency: Currency.USD,
            Reference: "  DEP-IDEM-001  ");

        var handler = CreateHandler();

        var result = await handler.Handle(command, cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(existingTransaction.Id);
        result.Value.Reference.Should().Be("DEP-IDEM-001");
        result.Value.Amount.Should().Be(500.00m);
        result.Value.LedgerEntries.Should().HaveCount(2);
        result.Value.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);

        _unitOfWorkMock.Verify(
            u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        _accountRepositoryMock.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _transactionRepositoryMock.Verify(r => r.Add(It.IsAny<Transaction>()), Times.Never);
        _accountRepositoryMock.Verify(r => r.Update(It.IsAny<Account>()), Times.Never);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenExistingReferenceHasDifferentAmount_ShouldReturnIdempotencyConflictWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000003", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var existingTransaction = LedgerPostingService.PostDeposit("DEP-CONFLICT-AMT", customerAccount, settlementAccount, 100.00m);

        using var cts = new CancellationTokenSource();
        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-CONFLICT-AMT", cts.Token))
            .ReturnsAsync(existingTransaction);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(customerAccount.Id, 200.00m, Currency.USD, "DEP-CONFLICT-AMT"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.IdempotencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Message.Should().Contain("DEP-CONFLICT-AMT");

        VerifyNoTransactionStartedOrPersisted();
    }

    [Fact]
    public async Task Handle_WhenExistingReferenceHasDifferentCurrency_ShouldReturnIdempotencyConflictWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000004", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var existingTransaction = LedgerPostingService.PostDeposit("DEP-CONFLICT-CUR", customerAccount, settlementAccount, 100.00m);

        using var cts = new CancellationTokenSource();
        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-CONFLICT-CUR", cts.Token))
            .ReturnsAsync(existingTransaction);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(customerAccount.Id, 100.00m, Currency.EUR, "DEP-CONFLICT-CUR"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.IdempotencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);

        VerifyNoTransactionStartedOrPersisted();
    }

    [Fact]
    public async Task Handle_WhenExistingReferenceHasDifferentAccount_ShouldReturnIdempotencyConflictWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000005", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var existingTransaction = LedgerPostingService.PostDeposit("DEP-CONFLICT-ACC", customerAccount, settlementAccount, 100.00m);

        using var cts = new CancellationTokenSource();
        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-CONFLICT-ACC", cts.Token))
            .ReturnsAsync(existingTransaction);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(Guid.NewGuid(), 100.00m, Currency.USD, "DEP-CONFLICT-ACC"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.IdempotencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);

        VerifyNoTransactionStartedOrPersisted();
    }

    [Fact]
    public async Task Handle_WhenExistingReferenceIsDifferentTransactionType_ShouldReturnIdempotencyConflictWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000006", Currency.USD);
        customerAccount.Credit(500.00m);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var existingWithdrawal = LedgerPostingService.PostWithdrawal("TXN-CONFLICT-TYPE", customerAccount, settlementAccount, 100.00m);

        using var cts = new CancellationTokenSource();
        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TXN-CONFLICT-TYPE", cts.Token))
            .ReturnsAsync(existingWithdrawal);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(customerAccount.Id, 100.00m, Currency.USD, "TXN-CONFLICT-TYPE"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.IdempotencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);

        VerifyNoTransactionStartedOrPersisted();
    }

    [Fact]
    public async Task Handle_WhenDuplicateResourceRaceOccursAndRacedTransactionMatches_ShouldRecoverIdempotently()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000007", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var racedTransaction = LedgerPostingService.PostDeposit("DEP-RACE-MATCH", customerAccount, settlementAccount, 75.00m);

        using var cts = new CancellationTokenSource();

        _transactionRepositoryMock
            .SetupSequence(r => r.GetByReferenceAsync("DEP-RACE-MATCH", cts.Token))
            .ReturnsAsync((Transaction?)null)
            .ReturnsAsync(racedTransaction);

        _unitOfWorkMock
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                cts.Token))
            .ThrowsAsync(new DuplicateResourceException("Unique violation", "IX_Transactions_Reference"));

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(customerAccount.Id, 75.00m, Currency.USD, "DEP-RACE-MATCH"),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(racedTransaction.Id);
        result.Value.Reference.Should().Be("DEP-RACE-MATCH");
        result.Value.Amount.Should().Be(75.00m);

        _transactionRepositoryMock.Verify(r => r.GetByReferenceAsync("DEP-RACE-MATCH", cts.Token), Times.Exactly(2));
    }

    [Fact]
    public async Task Handle_WhenDuplicateResourceRaceOccursAndRacedTransactionMismatches_ShouldReturnIdempotencyConflict()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000008", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var racedTransaction = LedgerPostingService.PostDeposit("DEP-RACE-MISMATCH", customerAccount, settlementAccount, 99.00m);

        using var cts = new CancellationTokenSource();

        _transactionRepositoryMock
            .SetupSequence(r => r.GetByReferenceAsync("DEP-RACE-MISMATCH", cts.Token))
            .ReturnsAsync((Transaction?)null)
            .ReturnsAsync(racedTransaction);

        _unitOfWorkMock
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                cts.Token))
            .ThrowsAsync(new DuplicateResourceException("Unique violation", "IX_Transactions_Reference"));

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(customerAccount.Id, 75.00m, Currency.USD, "DEP-RACE-MISMATCH"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.IdempotencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Message.Should().Contain("DEP-RACE-MISMATCH");
    }

    [Fact]
    public async Task Handle_WhenDuplicateResourceRaceOccursAndRequeryReturnsNull_ShouldReturnDuplicateReferenceConflict()
    {
        using var cts = new CancellationTokenSource();

        _transactionRepositoryMock
            .SetupSequence(r => r.GetByReferenceAsync("DEP-RACE-NULL", cts.Token))
            .ReturnsAsync((Transaction?)null)
            .ReturnsAsync((Transaction?)null);

        _unitOfWorkMock
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                cts.Token))
            .ThrowsAsync(new DuplicateResourceException("Unique violation"));

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(Guid.NewGuid(), 75.00m, Currency.USD, "DEP-RACE-NULL"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.DuplicateReference");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Message.Should().Contain("DEP-RACE-NULL");
    }

    #endregion

    #region Domain & Error Handling Tests

    [Fact]
    public async Task Handle_WhenCustomerAccountNotFound_ShouldReturnAccountNotFoundWithoutWrites()
    {
        var missingAccountId = Guid.NewGuid();
        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-NO-ACC", cts.Token))
            .ReturnsAsync((Transaction?)null);

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(missingAccountId, cts.Token))
            .ReturnsAsync((Account?)null);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(missingAccountId, 50.00m, Currency.USD, "DEP-NO-ACC"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.AccountNotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);
        result.Error.Message.Should().Contain(missingAccountId.ToString());

        VerifyNoPersistenceCalls();
    }

    [Theory]
    [InlineData(AccountType.SystemSettlement)]
    [InlineData(AccountType.FeeRevenue)]
    [InlineData(AccountType.Suspense)]
    public async Task Handle_WhenTargetAccountIsNotCustomerAccount_ShouldReturnInvalidAccountTypeWithoutWrites(AccountType systemType)
    {
        var nonCustomerAccount = Account.CreateSystemAccount($"SYS-{systemType}-USD", Currency.USD, systemType);
        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-BAD-TYPE", cts.Token))
            .ReturnsAsync((Transaction?)null);

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(nonCustomerAccount.Id, cts.Token))
            .ReturnsAsync(nonCustomerAccount);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(nonCustomerAccount.Id, 50.00m, Currency.USD, "DEP-BAD-TYPE"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.InvalidAccountType");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        nonCustomerAccount.CurrentBalance.Should().Be(0m);

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenCurrencyDoesNotMatchAccountCurrency_ShouldReturnCurrencyMismatchWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-EUR-1000000001", Currency.EUR);
        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-CUR-MISMATCH", cts.Token))
            .ReturnsAsync((Transaction?)null);

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(customerAccount.Id, 50.00m, Currency.USD, "DEP-CUR-MISMATCH"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.CurrencyMismatch");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        customerAccount.CurrentBalance.Should().Be(0m);

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenCustomerAccountIsInactive_ShouldReturnAccountInactiveWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000009", Currency.USD);
        customerAccount.Deactivate();
        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-INACTIVE-CUST", cts.Token))
            .ReturnsAsync((Transaction?)null);

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(customerAccount.Id, 50.00m, Currency.USD, "DEP-INACTIVE-CUST"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.AccountInactive");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        result.Error.Message.Should().Contain(customerAccount.Id.ToString());

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenSystemSettlementAccountNotFound_ShouldReturnSystemAccountNotFoundWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-GBP-1000000001", Currency.GBP);
        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-NO-SETTLE", cts.Token))
            .ReturnsAsync((Transaction?)null);

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);

        _accountRepositoryMock
            .Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.GBP, cts.Token))
            .ReturnsAsync((Account?)null);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(customerAccount.Id, 50.00m, Currency.GBP, "DEP-NO-SETTLE"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.SystemAccountNotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);
        result.Error.Message.Should().Contain("GBP");
        customerAccount.CurrentBalance.Should().Be(0m);

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenSystemSettlementAccountIsInactive_ShouldReturnAccountInactiveWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000010", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        settlementAccount.Deactivate();

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-INACTIVE-SYS", cts.Token))
            .ReturnsAsync((Transaction?)null);

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);

        _accountRepositoryMock
            .Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, cts.Token))
            .ReturnsAsync(settlementAccount);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(customerAccount.Id, 50.00m, Currency.USD, "DEP-INACTIVE-SYS"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.AccountInactive");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        result.Error.Message.Should().Contain(settlementAccount.Id.ToString());
        customerAccount.CurrentBalance.Should().Be(0m);

        VerifyNoPersistenceCalls();
    }

    [Theory]
    [InlineData(AccountType.FeeRevenue)]
    [InlineData(AccountType.Suspense)]
    public async Task Handle_WhenSystemSettlementAccountHasUnexpectedType_ShouldReturnInvalidAccountTypeWithoutWrites(AccountType wrongType)
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000020", Currency.USD);
        var misconfiguredAccount = Account.CreateSystemAccount($"SYS-{wrongType}-USD", Currency.USD, wrongType);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-SYS-WRONG-TYPE", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);
        _accountRepositoryMock
            .Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, cts.Token))
            .ReturnsAsync(misconfiguredAccount);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(customerAccount.Id, 50.00m, Currency.USD, "DEP-SYS-WRONG-TYPE"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.InvalidAccountType");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        result.Error.Message.Should().Contain(misconfiguredAccount.Id.ToString());
        customerAccount.CurrentBalance.Should().Be(0m);

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenSystemSettlementAccountHasMismatchedCurrency_ShouldReturnCurrencyMismatchWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000021", Currency.USD);
        var eurSettlementAccount = Account.CreateSystemAccount("SYS-SETTLE-EUR", Currency.EUR, AccountType.SystemSettlement);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-SYS-CUR-MISMATCH", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);
        _accountRepositoryMock
            .Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, cts.Token))
            .ReturnsAsync(eurSettlementAccount);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(customerAccount.Id, 50.00m, Currency.USD, "DEP-SYS-CUR-MISMATCH"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.CurrencyMismatch");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        result.Error.Message.Should().Contain("USD").And.Contain("EUR");
        customerAccount.CurrentBalance.Should().Be(0m);

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenSystemSettlementDisallowsNegativeBalanceAndHasInsufficientFunds_ShouldReturnInsufficientFundsWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000022", Currency.USD);
        var restrictedSettlement = Account.CreateSystemAccount(
            "SYS-SETTLE-USD-RESTRICTED",
            Currency.USD,
            AccountType.SystemSettlement,
            allowNegativeBalance: false);
        restrictedSettlement.Credit(25.00m);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-SYS-NSF", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);
        _accountRepositoryMock
            .Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, cts.Token))
            .ReturnsAsync(restrictedSettlement);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(customerAccount.Id, 50.00m, Currency.USD, "DEP-SYS-NSF"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.InsufficientFunds");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        result.Error.Message.Should().Contain(restrictedSettlement.Id.ToString());
        result.Error.Message.Should().Contain("50.00");
        result.Error.Message.Should().Contain("25.00");
        customerAccount.CurrentBalance.Should().Be(0m);
        restrictedSettlement.CurrentBalance.Should().Be(25.00m);

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenSystemSettlementDisallowsNegativeBalanceButHasSufficientFunds_ShouldSucceed()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000023", Currency.USD);
        var restrictedSettlement = Account.CreateSystemAccount(
            "SYS-SETTLE-USD-FUNDED",
            Currency.USD,
            AccountType.SystemSettlement,
            allowNegativeBalance: false);
        restrictedSettlement.Credit(100.00m);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-SYS-FUNDED", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);
        _accountRepositoryMock
            .Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, cts.Token))
            .ReturnsAsync(restrictedSettlement);
        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ReturnsAsync(3);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(customerAccount.Id, 75.00m, Currency.USD, "DEP-SYS-FUNDED"),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        customerAccount.CurrentBalance.Should().Be(75.00m);
        restrictedSettlement.CurrentBalance.Should().Be(25.00m);
        result.Value.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);
    }

    [Fact]
    public async Task Handle_WhenConcurrencyExceptionOccurs_ShouldReturnConcurrencyConflict()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000011", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-CONC-001", cts.Token))
            .ReturnsAsync((Transaction?)null);

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);

        _accountRepositoryMock
            .Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, cts.Token))
            .ReturnsAsync(settlementAccount);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ThrowsAsync(new ConcurrencyException(customerAccount.Id));

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessDepositCommand(customerAccount.Id, 100.00m, Currency.USD, "DEP-CONC-001"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.ConcurrencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Message.Should().Contain(customerAccount.Id.ToString());
    }

    #endregion

    #region Validation & MediatR Pipeline Tests

    [Theory]
    [InlineData(10, null, null)]
    [InlineData(10.5, "Short description", "{\"key\":\"value\"}")]
    [InlineData(999999.99, "", "[1, 2, 3]")]
    [InlineData(0.01, "Valid", "\"plain-json-string\"")]
    [InlineData(1.23, "Valid", "123")]
    [InlineData(1.23, "Valid", "true")]
    public void Validator_WhenCommandIsValid_ShouldPass(decimal amount, string? description, string? metadata)
    {
        var command = new ProcessDepositCommand(
            Guid.NewGuid(),
            amount,
            Currency.USD,
            "DEP-VALID-001",
            description,
            metadata);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validator_WhenTrimmedReferenceAndDescriptionAreAtExactMaxLengths_ShouldPass()
    {
        var paddedReference = "  " + new string('R', BankingValidationExtensions.MaxReferenceLength) + "  ";
        var maxDescription = new string('D', 500);

        var command = new ProcessDepositCommand(
            Guid.NewGuid(),
            100.00m,
            Currency.EUR,
            paddedReference,
            maxDescription,
            "{\"ok\":true}");

        var result = _validator.Validate(command);

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validator_WhenAccountIdIsEmpty_ShouldFail()
    {
        var command = new ProcessDepositCommand(Guid.Empty, 100.00m, Currency.USD, "DEP-001");

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(ProcessDepositCommand.AccountId));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-0.01)]
    [InlineData(10.001)]
    [InlineData(1.999)]
    public void Validator_WhenAmountIsInvalid_ShouldFail(decimal invalidAmount)
    {
        var command = new ProcessDepositCommand(Guid.NewGuid(), invalidAmount, Currency.USD, "DEP-001");

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == nameof(ProcessDepositCommand.Amount));
    }

    [Theory]
    [InlineData((Currency)0)]
    [InlineData((Currency)(-1))]
    [InlineData((Currency)999)]
    public void Validator_WhenCurrencyIsInvalid_ShouldFail(Currency invalidCurrency)
    {
        var command = new ProcessDepositCommand(Guid.NewGuid(), 100.00m, invalidCurrency, "DEP-001");

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(ProcessDepositCommand.Currency));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validator_WhenReferenceIsMissingOrWhitespace_ShouldFail(string? invalidReference)
    {
        var command = new ProcessDepositCommand(Guid.NewGuid(), 100.00m, Currency.USD, invalidReference!);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(ProcessDepositCommand.Reference));
    }

    [Fact]
    public void Validator_WhenTrimmedReferenceExceedsMaxLength_ShouldFail()
    {
        var tooLongReference = new string('R', BankingValidationExtensions.MaxReferenceLength + 1);
        var command = new ProcessDepositCommand(Guid.NewGuid(), 100.00m, Currency.USD, tooLongReference);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(ProcessDepositCommand.Reference));
    }

    [Fact]
    public void Validator_WhenDescriptionExceeds500Characters_ShouldFail()
    {
        var tooLongDescription = new string('D', 501);
        var command = new ProcessDepositCommand(Guid.NewGuid(), 100.00m, Currency.USD, "DEP-001", tooLongDescription);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(ProcessDepositCommand.Description));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{invalid")]
    [InlineData("not json")]
    [InlineData("{\"a\":}")]
    public void Validator_WhenMetadataIsInvalidJson_ShouldFail(string invalidMetadata)
    {
        var command = new ProcessDepositCommand(
            Guid.NewGuid(),
            100.00m,
            Currency.USD,
            "DEP-001",
            Metadata: invalidMetadata);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(ProcessDepositCommand.Metadata));
    }

    [Fact]
    public async Task MediatRPipeline_WhenDepositCommandIsInvalid_ShouldShortCircuitWithoutCallingRepositories()
    {
        var services = new ServiceCollection();
        services.AddApplication();
        services.AddScoped(_ => _accountRepositoryMock.Object);
        services.AddScoped(_ => _transactionRepositoryMock.Object);
        services.AddScoped(_ => Mock.Of<ILedgerEntryRepository>());
        services.AddScoped(_ => _unitOfWorkMock.Object);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var result = await sender.Send(new ProcessDepositCommand(
            AccountId: Guid.Empty,
            Amount: 10.123m,
            Currency: (Currency)999,
            Reference: "   ",
            Description: new string('X', 501),
            Metadata: "{bad-json"));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Validation.Failed");
        result.Error.Type.Should().Be(ErrorType.Validation);
        result.Error.ValidationErrors.Should().ContainKeys(
            nameof(ProcessDepositCommand.AccountId),
            nameof(ProcessDepositCommand.Amount),
            nameof(ProcessDepositCommand.Currency),
            nameof(ProcessDepositCommand.Reference),
            nameof(ProcessDepositCommand.Description),
            nameof(ProcessDepositCommand.Metadata));

        _transactionRepositoryMock.Verify(
            r => r.GetByReferenceAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        VerifyNoTransactionStartedOrPersisted();
    }

    [Fact]
    public async Task MediatRPipeline_WhenDepositCommandIsValid_ShouldInvokeHandlerAndReturnTransactionDto()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000012", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-PIPE-001", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(customerAccount);
        _accountRepositoryMock
            .Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, It.IsAny<CancellationToken>()))
            .ReturnsAsync(settlementAccount);
        _unitOfWorkMock
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                It.IsAny<CancellationToken>()))
            .Returns<Func<CancellationToken, Task<Result<TransactionDto>>>, CancellationToken>(
                (op, ct) => op(ct));
        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(3);

        var services = new ServiceCollection();
        services.AddApplication();
        services.AddScoped(_ => _accountRepositoryMock.Object);
        services.AddScoped(_ => _transactionRepositoryMock.Object);
        services.AddScoped(_ => Mock.Of<ILedgerEntryRepository>());
        services.AddScoped(_ => _unitOfWorkMock.Object);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var result = await sender.Send(new ProcessDepositCommand(
            customerAccount.Id,
            150.00m,
            Currency.USD,
            "DEP-PIPE-001",
            "Pipeline deposit",
            "{\"via\":\"mediatr\"}"));

        result.IsSuccess.Should().BeTrue();
        result.Value.Type.Should().Be(TransactionType.Deposit);
        result.Value.Amount.Should().Be(150.00m);
        result.Value.LedgerEntries.Should().HaveCount(2);
        result.Value.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);
    }

    #endregion

    #region DTO & Guard Clause Tests

    [Fact]
    public void Dtos_FromEntity_WhenEntityIsNull_ShouldThrowArgumentNullException()
    {
        var actEntry = () => LedgerEntryDto.FromEntity(null!);
        var actTransaction = () => TransactionDto.FromEntity(null!);

        actEntry.Should().Throw<ArgumentNullException>();
        actTransaction.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void TransactionDto_FromEntity_ShouldOrderLedgerEntriesDeterministically()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000013", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var transaction = LedgerPostingService.PostDeposit("DEP-ORDER-001", customerAccount, settlementAccount, 100.00m);

        var dto = TransactionDto.FromEntity(transaction);

        var expectedOrder = transaction.LedgerEntries
            .OrderBy(e => e.SequenceNumber)
            .ThenBy(e => e.CreatedAtUtc)
            .ThenBy(e => e.Id)
            .Select(e => e.Id)
            .ToList();

        dto.LedgerEntries.Select(e => e.Id).Should().ContainInOrder(expectedOrder);
    }

    [Fact]
    public void TransactionDto_FromEntity_WhenSequenceNumberAndCreatedAtUtcMatch_ShouldTieBreakByEntryIdAscending()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000014", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var transaction = LedgerPostingService.PostDeposit("DEP-TIEBREAK-001", customerAccount, settlementAccount, 100.00m);

        var entries = transaction.LedgerEntries.ToList();
        var sharedTimestamp = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var seqProp = typeof(LedgerEntry).GetProperty(nameof(LedgerEntry.SequenceNumber))!;
        var createdProp = typeof(LedgerEntry).BaseType!.GetProperty(nameof(LedgerEntry.CreatedAtUtc))!;
        var idProp = typeof(LedgerEntry).BaseType!.GetProperty(nameof(LedgerEntry.Id))!;

        var smallerId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var largerId = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");

        // Assign larger Id to index 0 and smaller Id to index 1 so sorting must reorder them.
        seqProp.SetValue(entries[0], 10L);
        createdProp.SetValue(entries[0], sharedTimestamp);
        idProp.SetValue(entries[0], largerId);

        seqProp.SetValue(entries[1], 10L);
        createdProp.SetValue(entries[1], sharedTimestamp);
        idProp.SetValue(entries[1], smallerId);

        var dto = TransactionDto.FromEntity(transaction);

        dto.LedgerEntries.Select(e => e.Id).Should().Equal(smallerId, largerId);
    }

    [Fact]
    public void TransactionDto_FromEntity_WhenSequenceNumberMatches_ShouldOrderByCreatedAtUtcBeforeId()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000015", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var transaction = LedgerPostingService.PostDeposit("DEP-TIEBREAK-002", customerAccount, settlementAccount, 100.00m);

        var entries = transaction.LedgerEntries.ToList();
        var earlier = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var later = earlier.AddSeconds(5);
        var seqProp = typeof(LedgerEntry).GetProperty(nameof(LedgerEntry.SequenceNumber))!;
        var createdProp = typeof(LedgerEntry).BaseType!.GetProperty(nameof(LedgerEntry.CreatedAtUtc))!;
        var idProp = typeof(LedgerEntry).BaseType!.GetProperty(nameof(LedgerEntry.Id))!;

        var smallerId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var largerId = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");

        // Entry 0 has smaller Id but LATER timestamp; Entry 1 has larger Id but EARLIER timestamp.
        seqProp.SetValue(entries[0], 20L);
        createdProp.SetValue(entries[0], later);
        idProp.SetValue(entries[0], smallerId);

        seqProp.SetValue(entries[1], 20L);
        createdProp.SetValue(entries[1], earlier);
        idProp.SetValue(entries[1], largerId);

        var dto = TransactionDto.FromEntity(transaction);

        dto.LedgerEntries.Select(e => e.Id).Should().Equal(largerId, smallerId);
    }

    [Fact]
    public async Task HandlerConstructorAndHandle_WhenArgumentsAreNull_ShouldThrowArgumentNullException()
    {
        var actAccRepo = () => new ProcessDepositCommandHandler(null!, _transactionRepositoryMock.Object, _unitOfWorkMock.Object);
        var actTxRepo = () => new ProcessDepositCommandHandler(_accountRepositoryMock.Object, null!, _unitOfWorkMock.Object);
        var actUow = () => new ProcessDepositCommandHandler(_accountRepositoryMock.Object, _transactionRepositoryMock.Object, null!);

        actAccRepo.Should().Throw<ArgumentNullException>();
        actTxRepo.Should().Throw<ArgumentNullException>();
        actUow.Should().Throw<ArgumentNullException>();

        var handler = CreateHandler();
        var actHandle = () => handler.Handle(null!, CancellationToken.None);

        await actHandle.Should().ThrowAsync<ArgumentNullException>();
    }

    #endregion

    private void VerifyNoTransactionStartedOrPersisted()
    {
        _unitOfWorkMock.Verify(
            u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        VerifyNoPersistenceCalls();
    }

    private void VerifyNoPersistenceCalls()
    {
        _transactionRepositoryMock.Verify(r => r.Add(It.IsAny<Transaction>()), Times.Never);
        _accountRepositoryMock.Verify(r => r.Update(It.IsAny<Account>()), Times.Never);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
