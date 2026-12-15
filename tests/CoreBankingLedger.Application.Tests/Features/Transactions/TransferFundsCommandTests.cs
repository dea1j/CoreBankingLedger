using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Application.Common.Validation;
using CoreBankingLedger.Application.Features.Transactions;
using CoreBankingLedger.Application.Features.Transactions.TransferFunds;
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

public class TransferFundsCommandTests
{
    private readonly Mock<IAccountRepository> _accountRepositoryMock = new();
    private readonly Mock<ITransactionRepository> _transactionRepositoryMock = new();
    private readonly Mock<IUnitOfWork> _unitOfWorkMock = new();
    private readonly TransferFundsCommandValidator _validator = new();
    private readonly List<int> _recordedRetryAttempts = [];
    private readonly List<CancellationToken> _recordedRetryTokens = [];

    private TransferFundsCommandHandler CreateHandler(Func<int, CancellationToken, Task>? retryDelayAsync = null) =>
        new(
            _accountRepositoryMock.Object,
            _transactionRepositoryMock.Object,
            _unitOfWorkMock.Object,
            retryDelayAsync ?? RecordRetryDelayAsync);

    private Task RecordRetryDelayAsync(int attempt, CancellationToken cancellationToken)
    {
        _recordedRetryAttempts.Add(attempt);
        _recordedRetryTokens.Add(cancellationToken);
        return Task.CompletedTask;
    }

    private void SetupUnitOfWorkExecution(CancellationToken expectedToken)
    {
        _unitOfWorkMock
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                expectedToken))
            .Returns<Func<CancellationToken, Task<Result<TransactionDto>>>, CancellationToken>(
                (operation, ct) => operation(ct));
    }

    private static (Account SmallerIdAccount, Account LargerIdAccount) CreateOrderedAccountPair(
        Currency firstCurrency = Currency.USD,
        Currency secondCurrency = Currency.USD,
        decimal firstBalance = 500.00m,
        decimal secondBalance = 200.00m)
    {
        var a = Account.Create(Guid.NewGuid(), "CBL-TRF-A-0001", firstCurrency);
        var b = Account.Create(Guid.NewGuid(), "CBL-TRF-B-0002", secondCurrency);

        var (smaller, larger) = a.Id.CompareTo(b.Id) <= 0 ? (a, b) : (b, a);

        if (firstBalance > 0m)
        {
            smaller.Credit(firstBalance);
        }

        if (secondBalance > 0m)
        {
            larger.Credit(secondBalance);
        }

        return (smaller, larger);
    }

    private static Account[] OrderById(params Account[] accounts) =>
        accounts.OrderBy(a => a.Id).ToArray();

    #region Happy Path & Deterministic Ordering Tests

    [Fact]
    public async Task Handle_WhenSourceIdIsSmallerThanDestinationId_ShouldPostBalancedTransferAndUpdateInAscendingIdOrder()
    {
        var (sourceAccount, destinationAccount) = CreateOrderedAccountPair(firstBalance: 500.00m, secondBalance: 100.00m);
        sourceAccount.Id.CompareTo(destinationAccount.Id).Should().BeLessThan(0);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-2026-0001", cts.Token))
            .ReturnsAsync((Transaction?)null);

        _accountRepositoryMock
            .Setup(r => r.GetByIdsOrderedAsync(
                It.Is<IEnumerable<Guid>>(ids =>
                    ids.Count() == 2
                    && ids.Contains(sourceAccount.Id)
                    && ids.Contains(destinationAccount.Id)),
                cts.Token))
            .ReturnsAsync(OrderById(sourceAccount, destinationAccount));

        Transaction? persistedTransaction = null;
        _transactionRepositoryMock
            .Setup(r => r.Add(It.IsAny<Transaction>()))
            .Callback<Transaction>(tx => persistedTransaction = tx);

        var updatedIds = new List<Guid>();
        _accountRepositoryMock
            .Setup(r => r.Update(It.IsAny<Account>()))
            .Callback<Account>(acc => updatedIds.Add(acc.Id));

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ReturnsAsync(3);

        var command = new TransferFundsCommand(
            SourceAccountId: sourceAccount.Id,
            DestinationAccountId: destinationAccount.Id,
            Amount: 175.25m,
            Currency: Currency.USD,
            Reference: "  TRF-2026-0001  ",
            Description: "Rent split",
            Metadata: "{\"channel\":\"mobile\"}");

        var handler = CreateHandler();

        var result = await handler.Handle(command, cts.Token);

        result.IsSuccess.Should().BeTrue();
        persistedTransaction.Should().NotBeNull();

        var dto = result.Value;
        dto.Id.Should().Be(persistedTransaction!.Id);
        dto.Reference.Should().Be("TRF-2026-0001");
        dto.Type.Should().Be(TransactionType.Transfer);
        dto.Amount.Should().Be(175.25m);
        dto.Currency.Should().Be(Currency.USD);
        dto.Description.Should().Be("Rent split");
        dto.Metadata.Should().Be("{\"channel\":\"mobile\"}");
        dto.ProcessedAtUtc.Should().Be(persistedTransaction.ProcessedAtUtc);
        dto.CreatedAtUtc.Should().Be(persistedTransaction.CreatedAtUtc);

        dto.LedgerEntries.Should().HaveCount(2);
        dto.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);

        var sourceLeg = dto.LedgerEntries.Should().ContainSingle(e => e.AccountId == sourceAccount.Id).Subject;
        sourceLeg.Amount.Should().Be(-175.25m);
        sourceLeg.BalanceAfter.Should().Be(324.75m);
        sourceLeg.TransactionId.Should().Be(persistedTransaction.Id);

        var destinationLeg = dto.LedgerEntries.Should().ContainSingle(e => e.AccountId == destinationAccount.Id).Subject;
        destinationLeg.Amount.Should().Be(175.25m);
        destinationLeg.BalanceAfter.Should().Be(275.25m);
        destinationLeg.TransactionId.Should().Be(persistedTransaction.Id);

        sourceAccount.CurrentBalance.Should().Be(324.75m);
        destinationAccount.CurrentBalance.Should().Be(275.25m);

        // Deterministic ascending Account.Id update order for deadlock prevention.
        updatedIds.Should().Equal(sourceAccount.Id, destinationAccount.Id);

        _accountRepositoryMock.Verify(
            r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token),
            Times.Once);
        _accountRepositoryMock.Verify(
            r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _transactionRepositoryMock.Verify(r => r.Add(persistedTransaction), Times.Once);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(cts.Token), Times.Once);
        _recordedRetryAttempts.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_WhenSourceIdIsLargerThanDestinationId_ShouldStillUpdateAccountsInAscendingIdOrder()
    {
        var (destinationAccount, sourceAccount) = CreateOrderedAccountPair(firstBalance: 50.00m, secondBalance: 400.00m);
        sourceAccount.Id.CompareTo(destinationAccount.Id).Should().BeGreaterThan(0);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-2026-0002", cts.Token))
            .ReturnsAsync((Transaction?)null);

        _accountRepositoryMock
            .Setup(r => r.GetByIdsOrderedAsync(
                It.Is<IEnumerable<Guid>>(ids =>
                    ids.Count() == 2
                    && ids.Contains(sourceAccount.Id)
                    && ids.Contains(destinationAccount.Id)),
                cts.Token))
            .ReturnsAsync(OrderById(destinationAccount, sourceAccount));

        var updatedIds = new List<Guid>();
        _accountRepositoryMock
            .Setup(r => r.Update(It.IsAny<Account>()))
            .Callback<Account>(acc => updatedIds.Add(acc.Id));

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ReturnsAsync(3);

        var command = new TransferFundsCommand(
            SourceAccountId: sourceAccount.Id,
            DestinationAccountId: destinationAccount.Id,
            Amount: 120.00m,
            Currency: Currency.USD,
            Reference: "TRF-2026-0002");

        var handler = CreateHandler();

        var result = await handler.Handle(command, cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);
        sourceAccount.CurrentBalance.Should().Be(280.00m);
        destinationAccount.CurrentBalance.Should().Be(170.00m);

        // Destination has the smaller Id, so it must be updated first.
        updatedIds.Should().Equal(destinationAccount.Id, sourceAccount.Id);
    }

    [Fact]
    public async Task Handle_WhenTransferEqualsExactSourceBalance_ShouldSucceedWithZeroRemainingBalance()
    {
        var (sourceAccount, destinationAccount) = CreateOrderedAccountPair(firstBalance: 250.00m, secondBalance: 0.00m);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-EXACT-001", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token))
            .ReturnsAsync(OrderById(sourceAccount, destinationAccount));
        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ReturnsAsync(3);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(sourceAccount.Id, destinationAccount.Id, 250.00m, Currency.USD, "TRF-EXACT-001"),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        sourceAccount.CurrentBalance.Should().Be(0m);
        destinationAccount.CurrentBalance.Should().Be(250.00m);
        result.Value.LedgerEntries.Single(e => e.AccountId == sourceAccount.Id).BalanceAfter.Should().Be(0m);
        result.Value.LedgerEntries.Single(e => e.AccountId == destinationAccount.Id).BalanceAfter.Should().Be(250.00m);
    }

    [Fact]
    public async Task Handle_WhenSourceAccountAllowsNegativeBalance_ShouldAllowSystemToSystemTransferIntoNegativeBalance()
    {
        var sourceSystem = Account.CreateSystemAccount(
            "SYS-SETTLE-USD",
            Currency.USD,
            AccountType.SystemSettlement,
            allowNegativeBalance: true);
        var destinationSystem = Account.CreateSystemAccount(
            "SYS-SUSPENSE-USD",
            Currency.USD,
            AccountType.Suspense,
            allowNegativeBalance: true);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-SYS-NEG-001", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token))
            .ReturnsAsync(OrderById(sourceSystem, destinationSystem));
        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ReturnsAsync(3);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(sourceSystem.Id, destinationSystem.Id, 150.00m, Currency.USD, "TRF-SYS-NEG-001"),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        sourceSystem.CurrentBalance.Should().Be(-150.00m);
        destinationSystem.CurrentBalance.Should().Be(150.00m);
        result.Value.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);
        result.Value.LedgerEntries.Single(e => e.AccountId == sourceSystem.Id).BalanceAfter.Should().Be(-150.00m);
        result.Value.LedgerEntries.Single(e => e.AccountId == destinationSystem.Id).BalanceAfter.Should().Be(150.00m);
    }

    #endregion

    #region Idempotency & Race Recovery Tests

    [Fact]
    public async Task Handle_WhenExistingTransferMatchesRequest_ShouldReplayIdempotentlyWithZeroWrites()
    {
        var (sourceAccount, destinationAccount) = CreateOrderedAccountPair(firstBalance: 500.00m, secondBalance: 100.00m);
        var existingTransfer = LedgerPostingService.PostTransfer(
            "TRF-IDEM-001",
            sourceAccount,
            destinationAccount,
            150.00m,
            "Initial transfer");

        using var cts = new CancellationTokenSource();
        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-IDEM-001", cts.Token))
            .ReturnsAsync(existingTransfer);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(sourceAccount.Id, destinationAccount.Id, 150.00m, Currency.USD, "  TRF-IDEM-001  "),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(existingTransfer.Id);
        result.Value.Reference.Should().Be("TRF-IDEM-001");
        result.Value.Type.Should().Be(TransactionType.Transfer);
        result.Value.Amount.Should().Be(150.00m);
        result.Value.LedgerEntries.Should().HaveCount(2);
        result.Value.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);

        VerifyNoTransactionStartedOrPersisted();
        _accountRepositoryMock.Verify(
            r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_WhenExistingReferenceHasDifferentAmount_ShouldReturnIdempotencyConflict()
    {
        var (sourceAccount, destinationAccount) = CreateOrderedAccountPair();
        var existing = LedgerPostingService.PostTransfer("TRF-CONF-AMT", sourceAccount, destinationAccount, 100.00m);

        using var cts = new CancellationTokenSource();
        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-CONF-AMT", cts.Token))
            .ReturnsAsync(existing);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(sourceAccount.Id, destinationAccount.Id, 125.00m, Currency.USD, "TRF-CONF-AMT"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.IdempotencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Message.Should().Contain("TRF-CONF-AMT");

        VerifyNoTransactionStartedOrPersisted();
    }

    [Fact]
    public async Task Handle_WhenExistingReferenceHasDifferentCurrency_ShouldReturnIdempotencyConflict()
    {
        var (sourceAccount, destinationAccount) = CreateOrderedAccountPair();
        var existing = LedgerPostingService.PostTransfer("TRF-CONF-CUR", sourceAccount, destinationAccount, 100.00m);

        using var cts = new CancellationTokenSource();
        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-CONF-CUR", cts.Token))
            .ReturnsAsync(existing);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(sourceAccount.Id, destinationAccount.Id, 100.00m, Currency.EUR, "TRF-CONF-CUR"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.IdempotencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);

        VerifyNoTransactionStartedOrPersisted();
    }

    [Fact]
    public async Task Handle_WhenExistingReferenceHasDifferentSourceAccount_ShouldReturnIdempotencyConflict()
    {
        var (sourceAccount, destinationAccount) = CreateOrderedAccountPair();
        var existing = LedgerPostingService.PostTransfer("TRF-CONF-SRC", sourceAccount, destinationAccount, 100.00m);

        using var cts = new CancellationTokenSource();
        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-CONF-SRC", cts.Token))
            .ReturnsAsync(existing);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(Guid.NewGuid(), destinationAccount.Id, 100.00m, Currency.USD, "TRF-CONF-SRC"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.IdempotencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);

        VerifyNoTransactionStartedOrPersisted();
    }

    [Fact]
    public async Task Handle_WhenExistingReferenceHasDifferentDestinationAccount_ShouldReturnIdempotencyConflict()
    {
        var (sourceAccount, destinationAccount) = CreateOrderedAccountPair();
        var existing = LedgerPostingService.PostTransfer("TRF-CONF-DST", sourceAccount, destinationAccount, 100.00m);

        using var cts = new CancellationTokenSource();
        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-CONF-DST", cts.Token))
            .ReturnsAsync(existing);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(sourceAccount.Id, Guid.NewGuid(), 100.00m, Currency.USD, "TRF-CONF-DST"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.IdempotencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);

        VerifyNoTransactionStartedOrPersisted();
    }

    [Fact]
    public async Task Handle_WhenExistingReferenceHasSwappedDirection_ShouldReturnIdempotencyConflict()
    {
        var (accountA, accountB) = CreateOrderedAccountPair(firstBalance: 500.00m, secondBalance: 500.00m);
        // Existing transfer was A -> B.
        var existing = LedgerPostingService.PostTransfer("TRF-CONF-DIR", accountA, accountB, 100.00m);

        using var cts = new CancellationTokenSource();
        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-CONF-DIR", cts.Token))
            .ReturnsAsync(existing);

        var handler = CreateHandler();

        // Replay attempts B -> A with the same reference and amount.
        var result = await handler.Handle(
            new TransferFundsCommand(accountB.Id, accountA.Id, 100.00m, Currency.USD, "TRF-CONF-DIR"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.IdempotencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);

        VerifyNoTransactionStartedOrPersisted();
    }

    [Fact]
    public async Task Handle_WhenExistingReferenceIsNonTransferTransaction_ShouldReturnIdempotencyConflict()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-3000000001", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var existingDeposit = LedgerPostingService.PostDeposit("TRF-CONF-TYPE", customerAccount, settlementAccount, 100.00m);

        using var cts = new CancellationTokenSource();
        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-CONF-TYPE", cts.Token))
            .ReturnsAsync(existingDeposit);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(settlementAccount.Id, customerAccount.Id, 100.00m, Currency.USD, "TRF-CONF-TYPE"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.IdempotencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);

        VerifyNoTransactionStartedOrPersisted();
    }

    [Fact]
    public async Task Handle_WhenDuplicateResourceRaceOccursAndRacedTransactionMatches_ShouldRecoverIdempotently()
    {
        var (sourceAccount, destinationAccount) = CreateOrderedAccountPair();
        var racedTransfer = LedgerPostingService.PostTransfer("TRF-RACE-MATCH", sourceAccount, destinationAccount, 80.00m);

        using var cts = new CancellationTokenSource();

        _transactionRepositoryMock
            .SetupSequence(r => r.GetByReferenceAsync("TRF-RACE-MATCH", cts.Token))
            .ReturnsAsync((Transaction?)null)
            .ReturnsAsync(racedTransfer);

        _unitOfWorkMock
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                cts.Token))
            .ThrowsAsync(new DuplicateResourceException("Unique violation", "IX_Transactions_Reference"));

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(sourceAccount.Id, destinationAccount.Id, 80.00m, Currency.USD, "TRF-RACE-MATCH"),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(racedTransfer.Id);
        result.Value.Reference.Should().Be("TRF-RACE-MATCH");
        result.Value.Amount.Should().Be(80.00m);

        _transactionRepositoryMock.Verify(r => r.GetByReferenceAsync("TRF-RACE-MATCH", cts.Token), Times.Exactly(2));
        _recordedRetryAttempts.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_WhenDuplicateResourceRaceOccursAndRacedTransactionMismatches_ShouldReturnIdempotencyConflict()
    {
        var (sourceAccount, destinationAccount) = CreateOrderedAccountPair();
        var racedTransfer = LedgerPostingService.PostTransfer("TRF-RACE-MISMATCH", sourceAccount, destinationAccount, 99.00m);

        using var cts = new CancellationTokenSource();

        _transactionRepositoryMock
            .SetupSequence(r => r.GetByReferenceAsync("TRF-RACE-MISMATCH", cts.Token))
            .ReturnsAsync((Transaction?)null)
            .ReturnsAsync(racedTransfer);

        _unitOfWorkMock
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                cts.Token))
            .ThrowsAsync(new DuplicateResourceException("Unique violation", "IX_Transactions_Reference"));

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(sourceAccount.Id, destinationAccount.Id, 80.00m, Currency.USD, "TRF-RACE-MISMATCH"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.IdempotencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Message.Should().Contain("TRF-RACE-MISMATCH");
    }

    [Fact]
    public async Task Handle_WhenDuplicateResourceRaceOccursAndRequeryReturnsNull_ShouldReturnDuplicateReferenceConflict()
    {
        using var cts = new CancellationTokenSource();

        _transactionRepositoryMock
            .SetupSequence(r => r.GetByReferenceAsync("TRF-RACE-NULL", cts.Token))
            .ReturnsAsync((Transaction?)null)
            .ReturnsAsync((Transaction?)null);

        _unitOfWorkMock
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                cts.Token))
            .ThrowsAsync(new DuplicateResourceException("Unique violation"));

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(Guid.NewGuid(), Guid.NewGuid(), 80.00m, Currency.USD, "TRF-RACE-NULL"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.DuplicateReference");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Message.Should().Contain("TRF-RACE-NULL");
    }

    #endregion

    #region Optimistic Concurrency Retry Tests

    [Fact]
    public async Task Handle_WhenConcurrencyExceptionOccursOnFirstAttemptAndSucceedsOnSecond_ShouldReloadFreshAccountsAndSucceed()
    {
        var (attempt1Source, attempt1Dest) = CreateOrderedAccountPair(firstBalance: 500.00m, secondBalance: 100.00m);

        // Fresh accounts loaded on attempt 2 reflect a concurrent credit of +50 to source.
        var attempt2Source = CloneAccountWithBalance(attempt1Source, 550.00m);
        var attempt2Dest = CloneAccountWithBalance(attempt1Dest, 100.00m);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-RETRY-ONCE", cts.Token))
            .ReturnsAsync((Transaction?)null);

        _accountRepositoryMock
            .SetupSequence(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token))
            .ReturnsAsync(OrderById(attempt1Source, attempt1Dest))
            .ReturnsAsync(OrderById(attempt2Source, attempt2Dest));

        _unitOfWorkMock
            .SetupSequence(u => u.SaveChangesAsync(cts.Token))
            .ThrowsAsync(new ConcurrencyException(attempt1Source.Id))
            .ReturnsAsync(3);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(attempt1Source.Id, attempt1Dest.Id, 100.00m, Currency.USD, "TRF-RETRY-ONCE"),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.LedgerEntries.Single(e => e.AccountId == attempt1Source.Id).BalanceAfter.Should().Be(450.00m);
        result.Value.LedgerEntries.Single(e => e.AccountId == attempt1Dest.Id).BalanceAfter.Should().Be(200.00m);

        _recordedRetryAttempts.Should().Equal(1);
        _recordedRetryTokens.Should().Equal(cts.Token);

        _accountRepositoryMock.Verify(
            r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token),
            Times.Exactly(2));
        _unitOfWorkMock.Verify(
            u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                cts.Token),
            Times.Exactly(2));
    }

    [Fact]
    public async Task Handle_WhenConcurrencyExceptionOccursThreeTimesAndSucceedsOnFourthAttempt_ShouldRetryThreeTimesAndSucceed()
    {
        var (baseSource, baseDest) = CreateOrderedAccountPair(firstBalance: 500.00m, secondBalance: 100.00m);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-RETRY-THREE", cts.Token))
            .ReturnsAsync((Transaction?)null);

        _accountRepositoryMock
            .Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token))
            .ReturnsAsync(() => OrderById(
                CloneAccountWithBalance(baseSource, 500.00m),
                CloneAccountWithBalance(baseDest, 100.00m)));

        _unitOfWorkMock
            .SetupSequence(u => u.SaveChangesAsync(cts.Token))
            .ThrowsAsync(new ConcurrencyException(baseSource.Id))
            .ThrowsAsync(new ConcurrencyException(baseDest.Id))
            .ThrowsAsync(new ConcurrencyException(baseSource.Id))
            .ReturnsAsync(3);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(baseSource.Id, baseDest.Id, 75.00m, Currency.USD, "TRF-RETRY-THREE"),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.Amount.Should().Be(75.00m);
        result.Value.LedgerEntries.Single(e => e.AccountId == baseSource.Id).BalanceAfter.Should().Be(425.00m);
        result.Value.LedgerEntries.Single(e => e.AccountId == baseDest.Id).BalanceAfter.Should().Be(175.00m);

        _recordedRetryAttempts.Should().Equal(1, 2, 3);
        _recordedRetryTokens.Should().AllBeEquivalentTo(cts.Token);

        _accountRepositoryMock.Verify(
            r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token),
            Times.Exactly(TransferFundsCommandHandler.MaxConcurrencyRetries + 1));
        _unitOfWorkMock.Verify(
            u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                cts.Token),
            Times.Exactly(4));
    }

    [Fact]
    public async Task Handle_WhenConcurrencyExceptionExhaustsAllRetries_ShouldReturnConcurrencyConflictAfterThreeDelays()
    {
        var (baseSource, baseDest) = CreateOrderedAccountPair(firstBalance: 500.00m, secondBalance: 100.00m);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-RETRY-EXHAUST", cts.Token))
            .ReturnsAsync((Transaction?)null);

        _accountRepositoryMock
            .Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token))
            .ReturnsAsync(() => OrderById(
                CloneAccountWithBalance(baseSource, 500.00m),
                CloneAccountWithBalance(baseDest, 100.00m)));

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ThrowsAsync(new ConcurrencyException(baseSource.Id));

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(baseSource.Id, baseDest.Id, 75.00m, Currency.USD, "TRF-RETRY-EXHAUST"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.ConcurrencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Message.Should().Contain(baseSource.Id.ToString());

        _recordedRetryAttempts.Should().Equal(1, 2, 3);
        _accountRepositoryMock.Verify(
            r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token),
            Times.Exactly(4));
        _unitOfWorkMock.Verify(
            u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                cts.Token),
            Times.Exactly(4));
    }

    [Fact]
    public async Task Handle_WhenRetryEncountersInsufficientFundsAfterConcurrentDrain_ShouldStopRetryingImmediately()
    {
        var (attempt1Source, attempt1Dest) = CreateOrderedAccountPair(firstBalance: 200.00m, secondBalance: 50.00m);

        // Concurrent transfer drained source balance to 25.00 before attempt 2.
        var attempt2Source = CloneAccountWithBalance(attempt1Source, 25.00m);
        var attempt2Dest = CloneAccountWithBalance(attempt1Dest, 50.00m);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-RETRY-NSF", cts.Token))
            .ReturnsAsync((Transaction?)null);

        _accountRepositoryMock
            .SetupSequence(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token))
            .ReturnsAsync(OrderById(attempt1Source, attempt1Dest))
            .ReturnsAsync(OrderById(attempt2Source, attempt2Dest));

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ThrowsAsync(new ConcurrencyException(attempt1Source.Id));

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(attempt1Source.Id, attempt1Dest.Id, 100.00m, Currency.USD, "TRF-RETRY-NSF"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.InsufficientFunds");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        result.Error.Message.Should().Contain(attempt1Source.Id.ToString());
        result.Error.Message.Should().Contain("100.00");
        result.Error.Message.Should().Contain("25.00");

        // Exactly 1 retry backoff (between attempt 1 and attempt 2); no further retries after InsufficientFunds.
        _recordedRetryAttempts.Should().Equal(1);
        _accountRepositoryMock.Verify(
            r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token),
            Times.Exactly(2));
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(cts.Token), Times.Once);
        attempt2Source.CurrentBalance.Should().Be(25.00m);
        attempt2Dest.CurrentBalance.Should().Be(50.00m);
    }

    [Fact]
    public async Task Handle_WhenCancelledDuringRetryBackoff_ShouldPropagateOperationCanceledException()
    {
        var (sourceAccount, destinationAccount) = CreateOrderedAccountPair();
        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-CANCEL-BACKOFF", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token))
            .ReturnsAsync(OrderById(sourceAccount, destinationAccount));
        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ThrowsAsync(new ConcurrencyException(sourceAccount.Id));

        var handler = CreateHandler((_, ct) =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });

        var act = () => handler.Handle(
            new TransferFundsCommand(sourceAccount.Id, destinationAccount.Id, 50.00m, Currency.USD, "TRF-CANCEL-BACKOFF"),
            cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _accountRepositoryMock.Verify(
            r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token),
            Times.Once);
    }

    [Fact]
    public async Task Handle_WithDefaultRetryBackoff_WhenCancelledBeforeDelay_ShouldPropagateOperationCanceledExceptionImmediately()
    {
        var (sourceAccount, destinationAccount) = CreateOrderedAccountPair();
        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-REAL-BACKOFF-CANCEL", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token))
            .ReturnsAsync(OrderById(sourceAccount, destinationAccount));
        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .Returns<CancellationToken>(_ =>
            {
                cts.Cancel();
                return Task.FromException<int>(new ConcurrencyException(sourceAccount.Id));
            });

        // Uses public 3-arg constructor wired to DefaultRetryDelayAsync.
        var handler = new TransferFundsCommandHandler(
            _accountRepositoryMock.Object,
            _transactionRepositoryMock.Object,
            _unitOfWorkMock.Object);

        var act = () => handler.Handle(
            new TransferFundsCommand(sourceAccount.Id, destinationAccount.Id, 50.00m, Currency.USD, "TRF-REAL-BACKOFF-CANCEL"),
            cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _accountRepositoryMock.Verify(
            r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token),
            Times.Once);
    }

    [Fact]
    public async Task Handle_WithDefaultRetryBackoff_WhenFirstAttemptConflictsAndSecondSucceeds_ShouldCompleteRetry()
    {
        var (attempt1Source, attempt1Dest) = CreateOrderedAccountPair(firstBalance: 300.00m, secondBalance: 50.00m);
        var attempt2Source = CloneAccountWithBalance(attempt1Source, 300.00m);
        var attempt2Dest = CloneAccountWithBalance(attempt1Dest, 50.00m);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-REAL-BACKOFF-OK", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .SetupSequence(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token))
            .ReturnsAsync(OrderById(attempt1Source, attempt1Dest))
            .ReturnsAsync(OrderById(attempt2Source, attempt2Dest));
        _unitOfWorkMock
            .SetupSequence(u => u.SaveChangesAsync(cts.Token))
            .ThrowsAsync(new ConcurrencyException(attempt1Source.Id))
            .ReturnsAsync(3);

        var handler = new TransferFundsCommandHandler(
            _accountRepositoryMock.Object,
            _transactionRepositoryMock.Object,
            _unitOfWorkMock.Object);

        var result = await handler.Handle(
            new TransferFundsCommand(attempt1Source.Id, attempt1Dest.Id, 100.00m, Currency.USD, "TRF-REAL-BACKOFF-OK"),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.Amount.Should().Be(100.00m);
        _accountRepositoryMock.Verify(
            r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token),
            Times.Exactly(2));
    }

    #endregion

    #region Pre-Mutation Business Rule Failure Tests

    [Fact]
    public async Task Handle_WhenSourceAndDestinationAreSameAccount_ShouldReturnSameAccountTransferWithoutStartingTransaction()
    {
        var accountId = Guid.NewGuid();
        using var cts = new CancellationTokenSource();

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-SELF-001", cts.Token))
            .ReturnsAsync((Transaction?)null);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(accountId, accountId, 50.00m, Currency.USD, "TRF-SELF-001"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.SameAccountTransfer");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        result.Error.Message.Should().Contain(accountId.ToString());

        VerifyNoTransactionStartedOrPersisted();
        _accountRepositoryMock.Verify(
            r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_WhenSourceAccountNotFound_ShouldReturnAccountNotFoundWithoutWritesOrMutation()
    {
        var missingSourceId = Guid.NewGuid();
        var destinationAccount = Account.Create(Guid.NewGuid(), "CBL-USD-3000000002", Currency.USD);
        destinationAccount.Credit(100.00m);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-NO-SRC", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token))
            .ReturnsAsync([destinationAccount]);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(missingSourceId, destinationAccount.Id, 50.00m, Currency.USD, "TRF-NO-SRC"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.AccountNotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);
        result.Error.Message.Should().Contain(missingSourceId.ToString());
        destinationAccount.CurrentBalance.Should().Be(100.00m);

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenDestinationAccountNotFound_ShouldReturnAccountNotFoundWithoutWritesOrMutation()
    {
        var sourceAccount = Account.Create(Guid.NewGuid(), "CBL-USD-3000000003", Currency.USD);
        sourceAccount.Credit(500.00m);
        var missingDestId = Guid.NewGuid();

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-NO-DST", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token))
            .ReturnsAsync([sourceAccount]);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(sourceAccount.Id, missingDestId, 50.00m, Currency.USD, "TRF-NO-DST"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.AccountNotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);
        result.Error.Message.Should().Contain(missingDestId.ToString());
        sourceAccount.CurrentBalance.Should().Be(500.00m);

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenSourceCurrencyMismatchesRequest_ShouldReturnCurrencyMismatchWithoutMutatingEitherAccount()
    {
        var sourceAccount = Account.Create(Guid.NewGuid(), "CBL-EUR-3000000001", Currency.EUR);
        sourceAccount.Credit(500.00m);
        var destinationAccount = Account.Create(Guid.NewGuid(), "CBL-USD-3000000004", Currency.USD);
        destinationAccount.Credit(100.00m);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-SRC-CUR", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token))
            .ReturnsAsync(OrderById(sourceAccount, destinationAccount));

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(sourceAccount.Id, destinationAccount.Id, 50.00m, Currency.USD, "TRF-SRC-CUR"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.CurrencyMismatch");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        result.Error.Message.Should().Contain("USD").And.Contain("EUR");
        sourceAccount.CurrentBalance.Should().Be(500.00m);
        destinationAccount.CurrentBalance.Should().Be(100.00m);

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenDestinationCurrencyMismatchesRequest_ShouldReturnCurrencyMismatchWithoutMutatingEitherAccount()
    {
        var sourceAccount = Account.Create(Guid.NewGuid(), "CBL-USD-3000000005", Currency.USD);
        sourceAccount.Credit(500.00m);
        var destinationAccount = Account.Create(Guid.NewGuid(), "CBL-GBP-3000000001", Currency.GBP);
        destinationAccount.Credit(100.00m);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-DST-CUR", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token))
            .ReturnsAsync(OrderById(sourceAccount, destinationAccount));

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(sourceAccount.Id, destinationAccount.Id, 50.00m, Currency.USD, "TRF-DST-CUR"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.CurrencyMismatch");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        result.Error.Message.Should().Contain("USD").And.Contain("GBP");
        sourceAccount.CurrentBalance.Should().Be(500.00m);
        destinationAccount.CurrentBalance.Should().Be(100.00m);

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenSourceAccountIsInactive_ShouldReturnAccountInactiveWithoutMutatingEitherAccount()
    {
        var (sourceAccount, destinationAccount) = CreateOrderedAccountPair(firstBalance: 0m, secondBalance: 100.00m);
        sourceAccount.Deactivate();

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-SRC-INACT", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token))
            .ReturnsAsync(OrderById(sourceAccount, destinationAccount));

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(sourceAccount.Id, destinationAccount.Id, 50.00m, Currency.USD, "TRF-SRC-INACT"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.AccountInactive");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        result.Error.Message.Should().Contain(sourceAccount.Id.ToString());
        sourceAccount.CurrentBalance.Should().Be(0m);
        destinationAccount.CurrentBalance.Should().Be(100.00m);

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenDestinationAccountIsInactive_ShouldReturnAccountInactiveWithoutMutatingEitherAccount()
    {
        var (sourceAccount, destinationAccount) = CreateOrderedAccountPair(firstBalance: 500.00m, secondBalance: 0m);
        destinationAccount.Deactivate();

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-DST-INACT", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token))
            .ReturnsAsync(OrderById(sourceAccount, destinationAccount));

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(sourceAccount.Id, destinationAccount.Id, 50.00m, Currency.USD, "TRF-DST-INACT"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.AccountInactive");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        result.Error.Message.Should().Contain(destinationAccount.Id.ToString());
        sourceAccount.CurrentBalance.Should().Be(500.00m);
        destinationAccount.CurrentBalance.Should().Be(0m);

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenSourceAccountHasInsufficientFunds_ShouldReturnInsufficientFundsWithoutMutatingEitherAccount()
    {
        var (sourceAccount, destinationAccount) = CreateOrderedAccountPair(firstBalance: 49.99m, secondBalance: 100.00m);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-NSF-001", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token))
            .ReturnsAsync(OrderById(sourceAccount, destinationAccount));

        var handler = CreateHandler();

        var result = await handler.Handle(
            new TransferFundsCommand(sourceAccount.Id, destinationAccount.Id, 50.00m, Currency.USD, "TRF-NSF-001"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.InsufficientFunds");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        result.Error.Message.Should().Contain(sourceAccount.Id.ToString());
        result.Error.Message.Should().Contain("50.00");
        result.Error.Message.Should().Contain("49.99");

        sourceAccount.CurrentBalance.Should().Be(49.99m);
        destinationAccount.CurrentBalance.Should().Be(100.00m);
        sourceAccount.LedgerEntries.Should().BeEmpty();
        destinationAccount.LedgerEntries.Should().BeEmpty();

        VerifyNoPersistenceCalls();
    }

    #endregion

    #region Validation & MediatR Pipeline Tests

    [Theory]
    [InlineData(10, null, null)]
    [InlineData(10.5, "Peer transfer", "{\"initiator\":\"web\"}")]
    [InlineData(999999.99, "", "[1, 2]")]
    [InlineData(0.01, "Valid", "true")]
    public void Validator_WhenCommandIsValid_ShouldPass(decimal amount, string? description, string? metadata)
    {
        var command = new TransferFundsCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            amount,
            Currency.USD,
            "TRF-VALID-001",
            description,
            metadata);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validator_WhenTrimmedReferenceAndDescriptionAreAtExactMaxLengths_ShouldPass()
    {
        var paddedReference = "  " + new string('T', BankingValidationExtensions.MaxReferenceLength) + "  ";
        var maxDescription = new string('D', 500);

        var command = new TransferFundsCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            100.00m,
            Currency.USD,
            paddedReference,
            maxDescription,
            "{\"ok\":true}");

        var result = _validator.Validate(command);

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validator_WhenSourceAccountIdIsEmpty_ShouldFail()
    {
        var command = new TransferFundsCommand(Guid.Empty, Guid.NewGuid(), 100.00m, Currency.USD, "TRF-001");

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(TransferFundsCommand.SourceAccountId));
    }

    [Fact]
    public void Validator_WhenDestinationAccountIdIsEmpty_ShouldFail()
    {
        var command = new TransferFundsCommand(Guid.NewGuid(), Guid.Empty, 100.00m, Currency.USD, "TRF-001");

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(TransferFundsCommand.DestinationAccountId));
    }

    [Fact]
    public void Validator_WhenBothAccountIdsAreEmpty_ShouldReportOnlyNotEmptyErrorsWithoutSameAccountError()
    {
        var command = new TransferFundsCommand(Guid.Empty, Guid.Empty, 100.00m, Currency.USD, "TRF-001");

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().HaveCount(2);
        result.Errors.Should().NotContain(e => e.ErrorMessage == "Source and destination accounts must be different.");
    }

    [Fact]
    public void Validator_WhenSourceAndDestinationAccountIdsAreEqual_ShouldFailWithSameAccountMessage()
    {
        var sameId = Guid.NewGuid();
        var command = new TransferFundsCommand(sameId, sameId, 100.00m, Currency.USD, "TRF-001");

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        var error = result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(TransferFundsCommand.DestinationAccountId)).Subject;
        error.ErrorMessage.Should().Be("Source and destination accounts must be different.");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-0.01)]
    [InlineData(10.001)]
    [InlineData(2.555)]
    public void Validator_WhenAmountIsInvalid_ShouldFail(decimal invalidAmount)
    {
        var command = new TransferFundsCommand(Guid.NewGuid(), Guid.NewGuid(), invalidAmount, Currency.USD, "TRF-001");

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == nameof(TransferFundsCommand.Amount));
    }

    [Theory]
    [InlineData((Currency)0)]
    [InlineData((Currency)(-1))]
    [InlineData((Currency)999)]
    public void Validator_WhenCurrencyIsInvalid_ShouldFail(Currency invalidCurrency)
    {
        var command = new TransferFundsCommand(Guid.NewGuid(), Guid.NewGuid(), 100.00m, invalidCurrency, "TRF-001");

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(TransferFundsCommand.Currency));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validator_WhenReferenceIsMissingOrWhitespace_ShouldFail(string? invalidReference)
    {
        var command = new TransferFundsCommand(Guid.NewGuid(), Guid.NewGuid(), 100.00m, Currency.USD, invalidReference!);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(TransferFundsCommand.Reference));
    }

    [Fact]
    public void Validator_WhenTrimmedReferenceExceedsMaxLength_ShouldFail()
    {
        var tooLongReference = new string('T', BankingValidationExtensions.MaxReferenceLength + 1);
        var command = new TransferFundsCommand(Guid.NewGuid(), Guid.NewGuid(), 100.00m, Currency.USD, tooLongReference);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(TransferFundsCommand.Reference));
    }

    [Fact]
    public void Validator_WhenDescriptionExceeds500Characters_ShouldFail()
    {
        var tooLongDescription = new string('D', 501);
        var command = new TransferFundsCommand(Guid.NewGuid(), Guid.NewGuid(), 100.00m, Currency.USD, "TRF-001", tooLongDescription);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(TransferFundsCommand.Description));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{invalid")]
    [InlineData("not json")]
    [InlineData("{\"a\":}")]
    public void Validator_WhenMetadataIsInvalidJson_ShouldFail(string invalidMetadata)
    {
        var command = new TransferFundsCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            100.00m,
            Currency.USD,
            "TRF-001",
            Metadata: invalidMetadata);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(TransferFundsCommand.Metadata));
    }

    [Fact]
    public async Task MediatRPipeline_WhenTransferCommandIsInvalid_ShouldShortCircuitWithoutCallingRepositories()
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

        var result = await sender.Send(new TransferFundsCommand(
            SourceAccountId: Guid.Empty,
            DestinationAccountId: Guid.Empty,
            Amount: -10.123m,
            Currency: (Currency)999,
            Reference: "   ",
            Description: new string('Z', 501),
            Metadata: "bad-json"));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Validation.Failed");
        result.Error.Type.Should().Be(ErrorType.Validation);
        result.Error.ValidationErrors.Should().ContainKeys(
            nameof(TransferFundsCommand.SourceAccountId),
            nameof(TransferFundsCommand.DestinationAccountId),
            nameof(TransferFundsCommand.Amount),
            nameof(TransferFundsCommand.Currency),
            nameof(TransferFundsCommand.Reference),
            nameof(TransferFundsCommand.Description),
            nameof(TransferFundsCommand.Metadata));

        _transactionRepositoryMock.Verify(
            r => r.GetByReferenceAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        VerifyNoTransactionStartedOrPersisted();
    }

    [Fact]
    public async Task MediatRPipeline_WhenTransferCommandIsValid_ShouldInvokePublicHandlerPropagateCancellationTokenAndReturnDto()
    {
        var (sourceAccount, destinationAccount) = CreateOrderedAccountPair(firstBalance: 400.00m, secondBalance: 50.00m);
        using var cts = new CancellationTokenSource();

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TRF-PIPE-001", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token))
            .ReturnsAsync(OrderById(sourceAccount, destinationAccount));
        SetupUnitOfWorkExecution(cts.Token);
        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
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

        var result = await sender.Send(
            new TransferFundsCommand(
                sourceAccount.Id,
                destinationAccount.Id,
                125.00m,
                Currency.USD,
                "TRF-PIPE-001",
                "Pipeline transfer",
                "{\"via\":\"mediatr\"}"),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.Type.Should().Be(TransactionType.Transfer);
        result.Value.Amount.Should().Be(125.00m);
        result.Value.LedgerEntries.Should().HaveCount(2);
        result.Value.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);
        sourceAccount.CurrentBalance.Should().Be(275.00m);
        destinationAccount.CurrentBalance.Should().Be(175.00m);

        _transactionRepositoryMock.Verify(r => r.GetByReferenceAsync("TRF-PIPE-001", cts.Token), Times.Once);
        _accountRepositoryMock.Verify(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), cts.Token), Times.Once);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(cts.Token), Times.Once);
    }

    #endregion

    #region Guard Clause Tests

    [Fact]
    public async Task HandlerConstructorsAndHandle_WhenArgumentsAreNull_ShouldThrowArgumentNullException()
    {
        var actPublicAccRepo = () => new TransferFundsCommandHandler(null!, _transactionRepositoryMock.Object, _unitOfWorkMock.Object);
        var actPublicTxRepo = () => new TransferFundsCommandHandler(_accountRepositoryMock.Object, null!, _unitOfWorkMock.Object);
        var actPublicUow = () => new TransferFundsCommandHandler(_accountRepositoryMock.Object, _transactionRepositoryMock.Object, null!);
        var actInternalDelay = () => new TransferFundsCommandHandler(_accountRepositoryMock.Object, _transactionRepositoryMock.Object, _unitOfWorkMock.Object, retryDelayAsync: null!);

        actPublicAccRepo.Should().Throw<ArgumentNullException>();
        actPublicTxRepo.Should().Throw<ArgumentNullException>();
        actPublicUow.Should().Throw<ArgumentNullException>();
        actInternalDelay.Should().Throw<ArgumentNullException>();

        var handler = CreateHandler();
        var actHandle = () => handler.Handle(null!, CancellationToken.None);

        await actHandle.Should().ThrowAsync<ArgumentNullException>();
    }

    #endregion

    private static Account CloneAccountWithBalance(Account template, decimal balance)
    {
        var clone = Account.Create(template.UserId, template.AccountNumber, template.Currency);
        // Align Id via base entity property setter isn't public; use reflection to mirror fresh DB hydration with identical Id.
        var idProperty = typeof(Account).BaseType!.GetProperty(nameof(Account.Id))!;
        idProperty.SetValue(clone, template.Id);
        if (balance > 0m)
        {
            clone.Credit(balance);
        }

        return clone;
    }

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
