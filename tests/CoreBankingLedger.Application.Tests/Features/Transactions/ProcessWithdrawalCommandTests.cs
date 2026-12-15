using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Application.Common.Validation;
using CoreBankingLedger.Application.Features.Transactions;
using CoreBankingLedger.Application.Features.Transactions.ProcessWithdrawal;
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

public class ProcessWithdrawalCommandTests
{
    private readonly Mock<IAccountRepository> _accountRepositoryMock = new();
    private readonly Mock<ITransactionRepository> _transactionRepositoryMock = new();
    private readonly Mock<IUnitOfWork> _unitOfWorkMock = new();
    private readonly ProcessWithdrawalCommandValidator _validator = new();

    private ProcessWithdrawalCommandHandler CreateHandler() =>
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
    public async Task Handle_WhenWithdrawalIsValid_ShouldPostBalancedDoubleEntryPersistAndReturnTransactionDto()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-2000000001", Currency.USD);
        customerAccount.Credit(500.00m);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("WDR-2026-0001", cts.Token))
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

        var command = new ProcessWithdrawalCommand(
            AccountId: customerAccount.Id,
            Amount: 125.50m,
            Currency: Currency.USD,
            Reference: "  WDR-2026-0001  ",
            Description: "ATM cash withdrawal",
            Metadata: "{\"atmId\":\"ATM-77\"}");

        var handler = CreateHandler();

        var result = await handler.Handle(command, cts.Token);

        result.IsSuccess.Should().BeTrue();
        persistedTransaction.Should().NotBeNull();

        var dto = result.Value;
        dto.Id.Should().Be(persistedTransaction!.Id);
        dto.Reference.Should().Be("WDR-2026-0001");
        dto.Type.Should().Be(TransactionType.Withdrawal);
        dto.Amount.Should().Be(125.50m);
        dto.Currency.Should().Be(Currency.USD);
        dto.Description.Should().Be("ATM cash withdrawal");
        dto.Metadata.Should().Be("{\"atmId\":\"ATM-77\"}");
        dto.ProcessedAtUtc.Should().Be(persistedTransaction.ProcessedAtUtc);
        dto.CreatedAtUtc.Should().Be(persistedTransaction.CreatedAtUtc);

        dto.LedgerEntries.Should().HaveCount(2);
        dto.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);

        var customerLeg = dto.LedgerEntries.Should().ContainSingle(e => e.AccountId == customerAccount.Id).Subject;
        customerLeg.Amount.Should().Be(-125.50m);
        customerLeg.BalanceAfter.Should().Be(374.50m);
        customerLeg.TransactionId.Should().Be(persistedTransaction.Id);

        var settlementLeg = dto.LedgerEntries.Should().ContainSingle(e => e.AccountId == settlementAccount.Id).Subject;
        settlementLeg.Amount.Should().Be(125.50m);
        settlementLeg.BalanceAfter.Should().Be(125.50m);
        settlementLeg.TransactionId.Should().Be(persistedTransaction.Id);

        customerAccount.CurrentBalance.Should().Be(374.50m);
        settlementAccount.CurrentBalance.Should().Be(125.50m);

        _transactionRepositoryMock.Verify(r => r.GetByReferenceAsync("WDR-2026-0001", cts.Token), Times.Once);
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

    [Fact]
    public async Task Handle_WhenWithdrawalEqualsExactBalance_ShouldSucceedWithZeroRemainingBalance()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-2000000002", Currency.USD);
        customerAccount.Credit(200.00m);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("WDR-EXACT-001", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);
        _accountRepositoryMock
            .Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, cts.Token))
            .ReturnsAsync(settlementAccount);
        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ReturnsAsync(3);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 200.00m, Currency.USD, "WDR-EXACT-001"),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        customerAccount.CurrentBalance.Should().Be(0m);
        settlementAccount.CurrentBalance.Should().Be(200.00m);
        result.Value.LedgerEntries.Single(e => e.AccountId == customerAccount.Id).BalanceAfter.Should().Be(0m);
    }

    #endregion

    #region Insufficient Funds Tests

    [Fact]
    public async Task Handle_WhenInsufficientFunds_ShouldReturnBusinessRuleFailureWithoutMutatingOrWriting()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-2000000003", Currency.USD);
        customerAccount.Credit(99.99m);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("WDR-NSF-001", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);
        _accountRepositoryMock
            .Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, cts.Token))
            .ReturnsAsync(settlementAccount);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 100.00m, Currency.USD, "WDR-NSF-001"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.InsufficientFunds");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        result.Error.Message.Should().Contain(customerAccount.Id.ToString());
        result.Error.Message.Should().Contain("100.00");
        result.Error.Message.Should().Contain("99.99");

        customerAccount.CurrentBalance.Should().Be(99.99m);
        settlementAccount.CurrentBalance.Should().Be(0m);
        customerAccount.LedgerEntries.Should().BeEmpty();
        settlementAccount.LedgerEntries.Should().BeEmpty();

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenCustomerAccountAllowsNegativeBalance_ShouldSucceedWithNegativeResultingBalance()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-2000000020", Currency.USD);
        customerAccount.Credit(25.00m);
        typeof(Account)
            .GetProperty(nameof(Account.AllowNegativeBalance))!
            .SetValue(customerAccount, true);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("WDR-OVERDRAFT-001", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);
        _accountRepositoryMock
            .Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, cts.Token))
            .ReturnsAsync(settlementAccount);
        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(cts.Token))
            .ReturnsAsync(3);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 100.00m, Currency.USD, "WDR-OVERDRAFT-001"),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        customerAccount.CurrentBalance.Should().Be(-75.00m);
        settlementAccount.CurrentBalance.Should().Be(100.00m);
        result.Value.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);
        result.Value.LedgerEntries.Single(e => e.AccountId == customerAccount.Id).BalanceAfter.Should().Be(-75.00m);
    }

    #endregion

    #region Idempotency & Race Recovery Tests

    [Fact]
    public async Task Handle_WhenExistingWithdrawalMatchesRequest_ShouldReplayIdempotentlyWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-2000000004", Currency.USD);
        customerAccount.Credit(500.00m);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var existingTransaction = LedgerPostingService.PostWithdrawal(
            "WDR-IDEM-001",
            customerAccount,
            settlementAccount,
            150.00m,
            "Initial withdrawal");

        using var cts = new CancellationTokenSource();

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("WDR-IDEM-001", cts.Token))
            .ReturnsAsync(existingTransaction);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 150.00m, Currency.USD, "  WDR-IDEM-001  "),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(existingTransaction.Id);
        result.Value.Reference.Should().Be("WDR-IDEM-001");
        result.Value.Type.Should().Be(TransactionType.Withdrawal);
        result.Value.Amount.Should().Be(150.00m);
        result.Value.LedgerEntries.Should().HaveCount(2);
        result.Value.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);

        VerifyNoTransactionStartedOrPersisted();
        _accountRepositoryMock.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenExistingReferenceHasDifferentAmount_ShouldReturnIdempotencyConflictWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-2000000005", Currency.USD);
        customerAccount.Credit(500.00m);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var existingTransaction = LedgerPostingService.PostWithdrawal("WDR-CONFLICT-AMT", customerAccount, settlementAccount, 100.00m);

        using var cts = new CancellationTokenSource();
        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("WDR-CONFLICT-AMT", cts.Token))
            .ReturnsAsync(existingTransaction);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 120.00m, Currency.USD, "WDR-CONFLICT-AMT"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.IdempotencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Message.Should().Contain("WDR-CONFLICT-AMT");

        VerifyNoTransactionStartedOrPersisted();
    }

    [Fact]
    public async Task Handle_WhenExistingReferenceHasDifferentCurrency_ShouldReturnIdempotencyConflictWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-2000000006", Currency.USD);
        customerAccount.Credit(500.00m);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var existingTransaction = LedgerPostingService.PostWithdrawal("WDR-CONFLICT-CUR", customerAccount, settlementAccount, 100.00m);

        using var cts = new CancellationTokenSource();
        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("WDR-CONFLICT-CUR", cts.Token))
            .ReturnsAsync(existingTransaction);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 100.00m, Currency.GBP, "WDR-CONFLICT-CUR"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.IdempotencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);

        VerifyNoTransactionStartedOrPersisted();
    }

    [Fact]
    public async Task Handle_WhenExistingReferenceHasDifferentAccount_ShouldReturnIdempotencyConflictWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-2000000007", Currency.USD);
        customerAccount.Credit(500.00m);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var existingTransaction = LedgerPostingService.PostWithdrawal("WDR-CONFLICT-ACC", customerAccount, settlementAccount, 100.00m);

        using var cts = new CancellationTokenSource();
        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("WDR-CONFLICT-ACC", cts.Token))
            .ReturnsAsync(existingTransaction);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(Guid.NewGuid(), 100.00m, Currency.USD, "WDR-CONFLICT-ACC"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.IdempotencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);

        VerifyNoTransactionStartedOrPersisted();
    }

    [Fact]
    public async Task Handle_WhenExistingReferenceIsDepositInsteadOfWithdrawal_ShouldReturnIdempotencyConflictWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-2000000008", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var existingDeposit = LedgerPostingService.PostDeposit("TXN-TYPE-MISMATCH", customerAccount, settlementAccount, 100.00m);

        using var cts = new CancellationTokenSource();
        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TXN-TYPE-MISMATCH", cts.Token))
            .ReturnsAsync(existingDeposit);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 100.00m, Currency.USD, "TXN-TYPE-MISMATCH"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.IdempotencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);

        VerifyNoTransactionStartedOrPersisted();
    }

    [Fact]
    public async Task Handle_WhenDuplicateResourceRaceOccursAndRacedTransactionMatches_ShouldRecoverIdempotently()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-2000000009", Currency.USD);
        customerAccount.Credit(500.00m);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var racedWithdrawal = LedgerPostingService.PostWithdrawal("WDR-RACE-MATCH", customerAccount, settlementAccount, 80.00m);

        using var cts = new CancellationTokenSource();

        _transactionRepositoryMock
            .SetupSequence(r => r.GetByReferenceAsync("WDR-RACE-MATCH", cts.Token))
            .ReturnsAsync((Transaction?)null)
            .ReturnsAsync(racedWithdrawal);

        _unitOfWorkMock
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                cts.Token))
            .ThrowsAsync(new DuplicateResourceException("Unique violation", "IX_Transactions_Reference"));

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 80.00m, Currency.USD, "WDR-RACE-MATCH"),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(racedWithdrawal.Id);
        result.Value.Reference.Should().Be("WDR-RACE-MATCH");
        result.Value.Amount.Should().Be(80.00m);

        _transactionRepositoryMock.Verify(r => r.GetByReferenceAsync("WDR-RACE-MATCH", cts.Token), Times.Exactly(2));
    }

    [Fact]
    public async Task Handle_WhenDuplicateResourceRaceOccursAndRacedTransactionMismatches_ShouldReturnIdempotencyConflict()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-2000000010", Currency.USD);
        customerAccount.Credit(500.00m);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var racedWithdrawal = LedgerPostingService.PostWithdrawal("WDR-RACE-MISMATCH", customerAccount, settlementAccount, 95.00m);

        using var cts = new CancellationTokenSource();

        _transactionRepositoryMock
            .SetupSequence(r => r.GetByReferenceAsync("WDR-RACE-MISMATCH", cts.Token))
            .ReturnsAsync((Transaction?)null)
            .ReturnsAsync(racedWithdrawal);

        _unitOfWorkMock
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                cts.Token))
            .ThrowsAsync(new DuplicateResourceException("Unique violation", "IX_Transactions_Reference"));

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 80.00m, Currency.USD, "WDR-RACE-MISMATCH"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.IdempotencyConflict");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Message.Should().Contain("WDR-RACE-MISMATCH");
    }

    [Fact]
    public async Task Handle_WhenDuplicateResourceRaceOccursAndRequeryReturnsNull_ShouldReturnDuplicateReferenceConflict()
    {
        using var cts = new CancellationTokenSource();

        _transactionRepositoryMock
            .SetupSequence(r => r.GetByReferenceAsync("WDR-RACE-NULL", cts.Token))
            .ReturnsAsync((Transaction?)null)
            .ReturnsAsync((Transaction?)null);

        _unitOfWorkMock
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                cts.Token))
            .ThrowsAsync(new DuplicateResourceException("Unique violation"));

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(Guid.NewGuid(), 80.00m, Currency.USD, "WDR-RACE-NULL"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.DuplicateReference");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Message.Should().Contain("WDR-RACE-NULL");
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
            .Setup(r => r.GetByReferenceAsync("WDR-NO-ACC", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(missingAccountId, cts.Token))
            .ReturnsAsync((Account?)null);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(missingAccountId, 50.00m, Currency.USD, "WDR-NO-ACC"),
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
            .Setup(r => r.GetByReferenceAsync("WDR-BAD-TYPE", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(nonCustomerAccount.Id, cts.Token))
            .ReturnsAsync(nonCustomerAccount);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(nonCustomerAccount.Id, 50.00m, Currency.USD, "WDR-BAD-TYPE"),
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
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-NGN-2000000001", Currency.NGN);
        customerAccount.Credit(500.00m);
        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("WDR-CUR-MISMATCH", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 50.00m, Currency.USD, "WDR-CUR-MISMATCH"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.CurrencyMismatch");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        customerAccount.CurrentBalance.Should().Be(500.00m);

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenCustomerAccountIsInactive_ShouldReturnAccountInactiveWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-2000000011", Currency.USD);
        customerAccount.Deactivate();
        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("WDR-INACTIVE-CUST", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 50.00m, Currency.USD, "WDR-INACTIVE-CUST"),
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
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-EUR-2000000001", Currency.EUR);
        customerAccount.Credit(500.00m);
        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("WDR-NO-SETTLE", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);
        _accountRepositoryMock
            .Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.EUR, cts.Token))
            .ReturnsAsync((Account?)null);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 50.00m, Currency.EUR, "WDR-NO-SETTLE"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.SystemAccountNotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);
        result.Error.Message.Should().Contain("EUR");
        customerAccount.CurrentBalance.Should().Be(500.00m);

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenSystemSettlementAccountIsInactive_ShouldReturnAccountInactiveWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-2000000012", Currency.USD);
        customerAccount.Credit(500.00m);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        settlementAccount.Deactivate();

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("WDR-INACTIVE-SYS", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);
        _accountRepositoryMock
            .Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, cts.Token))
            .ReturnsAsync(settlementAccount);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 50.00m, Currency.USD, "WDR-INACTIVE-SYS"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.AccountInactive");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        result.Error.Message.Should().Contain(settlementAccount.Id.ToString());
        customerAccount.CurrentBalance.Should().Be(500.00m);

        VerifyNoPersistenceCalls();
    }

    [Theory]
    [InlineData(AccountType.FeeRevenue)]
    [InlineData(AccountType.Suspense)]
    public async Task Handle_WhenSystemSettlementAccountHasUnexpectedType_ShouldReturnInvalidAccountTypeWithoutWrites(AccountType wrongType)
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-2000000021", Currency.USD);
        customerAccount.Credit(500.00m);
        var misconfiguredAccount = Account.CreateSystemAccount($"SYS-{wrongType}-USD", Currency.USD, wrongType);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("WDR-SYS-WRONG-TYPE", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);
        _accountRepositoryMock
            .Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, cts.Token))
            .ReturnsAsync(misconfiguredAccount);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 50.00m, Currency.USD, "WDR-SYS-WRONG-TYPE"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.InvalidAccountType");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        result.Error.Message.Should().Contain(misconfiguredAccount.Id.ToString());
        customerAccount.CurrentBalance.Should().Be(500.00m);

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenSystemSettlementAccountHasMismatchedCurrency_ShouldReturnCurrencyMismatchWithoutWrites()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-2000000022", Currency.USD);
        customerAccount.Credit(500.00m);
        var eurSettlementAccount = Account.CreateSystemAccount("SYS-SETTLE-EUR", Currency.EUR, AccountType.SystemSettlement);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("WDR-SYS-CUR-MISMATCH", cts.Token))
            .ReturnsAsync((Transaction?)null);
        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);
        _accountRepositoryMock
            .Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, cts.Token))
            .ReturnsAsync(eurSettlementAccount);

        var handler = CreateHandler();

        var result = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 50.00m, Currency.USD, "WDR-SYS-CUR-MISMATCH"),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.CurrencyMismatch");
        result.Error.Type.Should().Be(ErrorType.BusinessRule);
        result.Error.Message.Should().Contain("USD").And.Contain("EUR");
        customerAccount.CurrentBalance.Should().Be(500.00m);

        VerifyNoPersistenceCalls();
    }

    [Fact]
    public async Task Handle_WhenConcurrencyExceptionOccurs_ShouldReturnConcurrencyConflict()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-2000000013", Currency.USD);
        customerAccount.Credit(500.00m);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        using var cts = new CancellationTokenSource();
        SetupUnitOfWorkExecution(cts.Token);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("WDR-CONC-001", cts.Token))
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
            new ProcessWithdrawalCommand(customerAccount.Id, 100.00m, Currency.USD, "WDR-CONC-001"),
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
    [InlineData(10.5, "Cash out", "{\"terminal\":\"POS-1\"}")]
    [InlineData(999999.99, "", "[1, 2]")]
    [InlineData(0.01, "Valid", "false")]
    public void Validator_WhenCommandIsValid_ShouldPass(decimal amount, string? description, string? metadata)
    {
        var command = new ProcessWithdrawalCommand(
            Guid.NewGuid(),
            amount,
            Currency.USD,
            "WDR-VALID-001",
            description,
            metadata);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validator_WhenTrimmedReferenceAndDescriptionAreAtExactMaxLengths_ShouldPass()
    {
        var paddedReference = "  " + new string('W', BankingValidationExtensions.MaxReferenceLength) + "  ";
        var maxDescription = new string('D', 500);

        var command = new ProcessWithdrawalCommand(
            Guid.NewGuid(),
            100.00m,
            Currency.GBP,
            paddedReference,
            maxDescription,
            "{\"ok\":true}");

        var result = _validator.Validate(command);

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validator_WhenAccountIdIsEmpty_ShouldFail()
    {
        var command = new ProcessWithdrawalCommand(Guid.Empty, 100.00m, Currency.USD, "WDR-001");

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(ProcessWithdrawalCommand.AccountId));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-0.01)]
    [InlineData(10.001)]
    [InlineData(2.555)]
    public void Validator_WhenAmountIsInvalid_ShouldFail(decimal invalidAmount)
    {
        var command = new ProcessWithdrawalCommand(Guid.NewGuid(), invalidAmount, Currency.USD, "WDR-001");

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == nameof(ProcessWithdrawalCommand.Amount));
    }

    [Theory]
    [InlineData((Currency)0)]
    [InlineData((Currency)(-1))]
    [InlineData((Currency)999)]
    public void Validator_WhenCurrencyIsInvalid_ShouldFail(Currency invalidCurrency)
    {
        var command = new ProcessWithdrawalCommand(Guid.NewGuid(), 100.00m, invalidCurrency, "WDR-001");

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(ProcessWithdrawalCommand.Currency));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validator_WhenReferenceIsMissingOrWhitespace_ShouldFail(string? invalidReference)
    {
        var command = new ProcessWithdrawalCommand(Guid.NewGuid(), 100.00m, Currency.USD, invalidReference!);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(ProcessWithdrawalCommand.Reference));
    }

    [Fact]
    public void Validator_WhenTrimmedReferenceExceedsMaxLength_ShouldFail()
    {
        var tooLongReference = new string('W', BankingValidationExtensions.MaxReferenceLength + 1);
        var command = new ProcessWithdrawalCommand(Guid.NewGuid(), 100.00m, Currency.USD, tooLongReference);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(ProcessWithdrawalCommand.Reference));
    }

    [Fact]
    public void Validator_WhenDescriptionExceeds500Characters_ShouldFail()
    {
        var tooLongDescription = new string('D', 501);
        var command = new ProcessWithdrawalCommand(Guid.NewGuid(), 100.00m, Currency.USD, "WDR-001", tooLongDescription);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(ProcessWithdrawalCommand.Description));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{invalid")]
    [InlineData("not json")]
    [InlineData("{\"a\":}")]
    public void Validator_WhenMetadataIsInvalidJson_ShouldFail(string invalidMetadata)
    {
        var command = new ProcessWithdrawalCommand(
            Guid.NewGuid(),
            100.00m,
            Currency.USD,
            "WDR-001",
            Metadata: invalidMetadata);

        var result = _validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(ProcessWithdrawalCommand.Metadata));
    }

    [Fact]
    public async Task MediatRPipeline_WhenWithdrawalCommandIsInvalid_ShouldShortCircuitWithoutCallingRepositories()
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

        var result = await sender.Send(new ProcessWithdrawalCommand(
            AccountId: Guid.Empty,
            Amount: -5.123m,
            Currency: (Currency)999,
            Reference: "",
            Description: new string('Y', 501),
            Metadata: "bad-json"));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Validation.Failed");
        result.Error.Type.Should().Be(ErrorType.Validation);
        result.Error.ValidationErrors.Should().ContainKeys(
            nameof(ProcessWithdrawalCommand.AccountId),
            nameof(ProcessWithdrawalCommand.Amount),
            nameof(ProcessWithdrawalCommand.Currency),
            nameof(ProcessWithdrawalCommand.Reference),
            nameof(ProcessWithdrawalCommand.Description),
            nameof(ProcessWithdrawalCommand.Metadata));

        _transactionRepositoryMock.Verify(
            r => r.GetByReferenceAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        VerifyNoTransactionStartedOrPersisted();
    }

    [Fact]
    public async Task MediatRPipeline_WhenWithdrawalCommandIsValid_ShouldInvokeHandlerAndReturnTransactionDto()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-2000000014", Currency.USD);
        customerAccount.Credit(300.00m);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("WDR-PIPE-001", It.IsAny<CancellationToken>()))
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

        var result = await sender.Send(new ProcessWithdrawalCommand(
            customerAccount.Id,
            100.00m,
            Currency.USD,
            "WDR-PIPE-001",
            "Pipeline withdrawal",
            "{\"via\":\"mediatr\"}"));

        result.IsSuccess.Should().BeTrue();
        result.Value.Type.Should().Be(TransactionType.Withdrawal);
        result.Value.Amount.Should().Be(100.00m);
        result.Value.LedgerEntries.Should().HaveCount(2);
        result.Value.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);
        customerAccount.CurrentBalance.Should().Be(200.00m);
    }

    #endregion

    #region Guard Clause Tests

    [Fact]
    public async Task HandlerConstructorAndHandle_WhenArgumentsAreNull_ShouldThrowArgumentNullException()
    {
        var actAccRepo = () => new ProcessWithdrawalCommandHandler(null!, _transactionRepositoryMock.Object, _unitOfWorkMock.Object);
        var actTxRepo = () => new ProcessWithdrawalCommandHandler(_accountRepositoryMock.Object, null!, _unitOfWorkMock.Object);
        var actUow = () => new ProcessWithdrawalCommandHandler(_accountRepositoryMock.Object, _transactionRepositoryMock.Object, null!);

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
