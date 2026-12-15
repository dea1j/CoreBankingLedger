using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Application.Common.Validation;
using CoreBankingLedger.Application.Features.Transactions;
using CoreBankingLedger.Application.Features.Transactions.GetAccountStatement;
using CoreBankingLedger.Application.Features.Transactions.GetTransactionById;
using CoreBankingLedger.Application.Features.Transactions.GetTransactionByReference;
using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Interfaces;
using CoreBankingLedger.Domain.Services;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace CoreBankingLedger.Application.Tests.Features.Transactions;

public class TransactionAndStatementQueriesTests
{
    private readonly Mock<IAccountRepository> _accountRepositoryMock = new();
    private readonly Mock<ILedgerEntryRepository> _ledgerEntryRepositoryMock = new();
    private readonly Mock<ITransactionRepository> _transactionRepositoryMock = new();

    #region GetAccountStatement Handler Tests

    [Fact]
    public async Task GetAccountStatement_WhenMultipleEntriesReturnedAndPageIsPartial_ShouldComputeExactBalancesAndNullNextCursor()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-1000000001", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        // Prior deposit establishes an opening balance of 100.00 before the queried window.
        var priorDeposit = LedgerPostingService.PostDeposit("DEP-PRIOR-001", customerAccount, settlementAccount, 100.00m);
        SetSequenceNumber(priorDeposit.LedgerEntries.Single(e => e.AccountId == customerAccount.Id), 5L);

        // Window entries: -30.00 (bal 70.00), +50.00 (bal 120.00), -20.00 (bal 100.00).
        var tx1 = LedgerPostingService.PostWithdrawal("WDR-WIN-001", customerAccount, settlementAccount, 30.00m);
        var tx2 = LedgerPostingService.PostDeposit("DEP-WIN-002", customerAccount, settlementAccount, 50.00m);
        var tx3 = LedgerPostingService.PostWithdrawal("WDR-WIN-003", customerAccount, settlementAccount, 20.00m);

        var entry1 = tx1.LedgerEntries.Single(e => e.AccountId == customerAccount.Id);
        var entry2 = tx2.LedgerEntries.Single(e => e.AccountId == customerAccount.Id);
        var entry3 = tx3.LedgerEntries.Single(e => e.AccountId == customerAccount.Id);

        SetSequenceNumber(entry1, 10L);
        SetSequenceNumber(entry2, 11L);
        SetSequenceNumber(entry3, 12L);

        var fromUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var toUtc = new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc);
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);

        _ledgerEntryRepositoryMock
            .Setup(r => r.GetByAccountIdAsync(customerAccount.Id, fromUtc, toUtc, 5L, 50, cts.Token))
            .ReturnsAsync(new[] { entry1, entry2, entry3 });

        var handler = new GetAccountStatementQueryHandler(
            _accountRepositoryMock.Object,
            _ledgerEntryRepositoryMock.Object);

        var result = await handler.Handle(
            new GetAccountStatementQuery(customerAccount.Id, fromUtc, toUtc, AfterSequenceNumber: 5L, PageSize: 50),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        var statement = result.Value;

        statement.AccountId.Should().Be(customerAccount.Id);
        statement.AccountNumber.Should().Be("CBL-USD-1000000001");
        statement.Currency.Should().Be(Currency.USD);
        statement.CurrentBalance.Should().Be(100.00m);
        statement.OpeningBalance.Should().Be(100.00m); // 70.00 - (-30.00)
        statement.ClosingBalance.Should().Be(100.00m);
        statement.NextSequenceNumber.Should().BeNull();
        statement.PageSize.Should().Be(50);
        statement.Entries.Should().HaveCount(3);

        statement.Entries[0].Id.Should().Be(entry1.Id);
        statement.Entries[0].TransactionId.Should().Be(tx1.Id);
        statement.Entries[0].AccountId.Should().Be(customerAccount.Id);
        statement.Entries[0].Amount.Should().Be(-30.00m);
        statement.Entries[0].BalanceAfter.Should().Be(70.00m);
        statement.Entries[0].SequenceNumber.Should().Be(10L);
        statement.Entries[0].CreatedAtUtc.Should().Be(entry1.CreatedAtUtc);

        statement.Entries[1].Amount.Should().Be(50.00m);
        statement.Entries[1].BalanceAfter.Should().Be(120.00m);
        statement.Entries[1].SequenceNumber.Should().Be(11L);

        statement.Entries[2].Amount.Should().Be(-20.00m);
        statement.Entries[2].BalanceAfter.Should().Be(100.00m);
        statement.Entries[2].SequenceNumber.Should().Be(12L);

        _accountRepositoryMock.Verify(r => r.GetByIdAsync(customerAccount.Id, cts.Token), Times.Once);
        _ledgerEntryRepositoryMock.Verify(
            r => r.GetByAccountIdAsync(customerAccount.Id, fromUtc, toUtc, 5L, 50, cts.Token),
            Times.Once);
    }

    [Fact]
    public async Task GetAccountStatement_WhenPageIsFull_ShouldSetNextSequenceNumberToLastEntryAndDistinguishClosingFromCurrentBalance()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-EUR-2000000002", Currency.EUR);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-EUR", Currency.EUR, AccountType.SystemSettlement);

        var tx1 = LedgerPostingService.PostDeposit("DEP-PAGE-001", customerAccount, settlementAccount, 200.00m);
        var tx2 = LedgerPostingService.PostWithdrawal("WDR-PAGE-002", customerAccount, settlementAccount, 50.00m);
        var tx3 = LedgerPostingService.PostDeposit("DEP-PAGE-003", customerAccount, settlementAccount, 75.00m);

        var entry1 = tx1.LedgerEntries.Single(e => e.AccountId == customerAccount.Id);
        var entry2 = tx2.LedgerEntries.Single(e => e.AccountId == customerAccount.Id);
        var entry3 = tx3.LedgerEntries.Single(e => e.AccountId == customerAccount.Id);

        SetSequenceNumber(entry1, 20L);
        SetSequenceNumber(entry2, 21L);
        SetSequenceNumber(entry3, 22L);

        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);

        _ledgerEntryRepositoryMock
            .Setup(r => r.GetByAccountIdAsync(customerAccount.Id, null, null, null, 2, cts.Token))
            .ReturnsAsync(new[] { entry1, entry2 });

        var handler = new GetAccountStatementQueryHandler(
            _accountRepositoryMock.Object,
            _ledgerEntryRepositoryMock.Object);

        var result = await handler.Handle(
            new GetAccountStatementQuery(customerAccount.Id, PageSize: 2),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        var statement = result.Value;

        statement.OpeningBalance.Should().Be(0.00m);     // 200.00 - 200.00
        statement.ClosingBalance.Should().Be(150.00m);   // BalanceAfter of entry2
        statement.CurrentBalance.Should().Be(225.00m);   // Reflects entry3 not in this page
        statement.NextSequenceNumber.Should().Be(21L);
        statement.PageSize.Should().Be(2);
        statement.Entries.Should().HaveCount(2);

        _ledgerEntryRepositoryMock.Verify(
            r => r.GetByAccountIdAsync(customerAccount.Id, null, null, null, 2, cts.Token),
            Times.Once);
    }

    [Fact]
    public async Task GetAccountStatement_WhenPageSizeIsMax200_ShouldPassExactPageSizeWithoutIncrementing()
    {
        var account = Account.Create(Guid.NewGuid(), "CBL-USD-MAXPAGE", Currency.USD);
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(account.Id, cts.Token))
            .ReturnsAsync(account);

        _ledgerEntryRepositoryMock
            .Setup(r => r.GetByAccountIdAsync(account.Id, null, null, null, GetAccountStatementQueryValidator.MaxPageSize, cts.Token))
            .ReturnsAsync(Array.Empty<LedgerEntry>());

        var handler = new GetAccountStatementQueryHandler(
            _accountRepositoryMock.Object,
            _ledgerEntryRepositoryMock.Object);

        var result = await handler.Handle(
            new GetAccountStatementQuery(account.Id, PageSize: GetAccountStatementQueryValidator.MaxPageSize),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.PageSize.Should().Be(200);
        _ledgerEntryRepositoryMock.Verify(
            r => r.GetByAccountIdAsync(account.Id, null, null, null, 200, cts.Token),
            Times.Once);
    }

    [Fact]
    public async Task GetAccountStatement_WhenCreditFirstWindowHasNonZeroPriorBalance_ShouldComputeExactOpeningBalance()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-CREDIT-FIRST", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        // Prior balance of 125.00 before statement window.
        LedgerPostingService.PostDeposit("DEP-PRE-001", customerAccount, settlementAccount, 125.00m);

        // Window starts with a credit (+75.00 -> BalanceAfter 200.00) followed by a debit (-20.00 -> 180.00).
        var tx1 = LedgerPostingService.PostDeposit("DEP-CF-001", customerAccount, settlementAccount, 75.00m);
        var tx2 = LedgerPostingService.PostWithdrawal("WDR-CF-002", customerAccount, settlementAccount, 20.00m);
        var entry1 = tx1.LedgerEntries.Single(e => e.AccountId == customerAccount.Id);
        var entry2 = tx2.LedgerEntries.Single(e => e.AccountId == customerAccount.Id);
        SetSequenceNumber(entry1, 30L);
        SetSequenceNumber(entry2, 31L);

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(customerAccount);
        _ledgerEntryRepositoryMock
            .Setup(r => r.GetByAccountIdAsync(customerAccount.Id, null, null, 29L, 50, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { entry1, entry2 });

        var handler = new GetAccountStatementQueryHandler(
            _accountRepositoryMock.Object,
            _ledgerEntryRepositoryMock.Object);

        var result = await handler.Handle(
            new GetAccountStatementQuery(customerAccount.Id, AfterSequenceNumber: 29L),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.OpeningBalance.Should().Be(125.00m); // 200.00 - (+75.00)
        result.Value.ClosingBalance.Should().Be(180.00m);
        result.Value.CurrentBalance.Should().Be(180.00m);
        result.Value.NextSequenceNumber.Should().BeNull();
    }

    [Fact]
    public async Task GetAccountStatement_WhenPageSizeIsMin1OrMax200FullAndPartial_ShouldComputeNextSequenceNumberAtExactBoundaries()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-BOUNDARY-PAGES", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        var entries = new List<LedgerEntry>(200);
        for (var i = 1; i <= 200; i++)
        {
            var tx = LedgerPostingService.PostDeposit($"DEP-BND-{i:D3}", customerAccount, settlementAccount, 1.00m);
            var entry = tx.LedgerEntries.Single(e => e.AccountId == customerAccount.Id);
            SetSequenceNumber(entry, i);
            entries.Add(entry);
        }

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(customerAccount);

        _ledgerEntryRepositoryMock
            .Setup(r => r.GetByAccountIdAsync(customerAccount.Id, null, null, null, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { entries[0] });
        _ledgerEntryRepositoryMock
            .Setup(r => r.GetByAccountIdAsync(customerAccount.Id, null, null, null, 200, It.IsAny<CancellationToken>()))
            .ReturnsAsync(entries);
        _ledgerEntryRepositoryMock
            .Setup(r => r.GetByAccountIdAsync(customerAccount.Id, null, null, 1L, 200, It.IsAny<CancellationToken>()))
            .ReturnsAsync(entries.Skip(1).ToList());

        var handler = new GetAccountStatementQueryHandler(
            _accountRepositoryMock.Object,
            _ledgerEntryRepositoryMock.Object);

        var page1Result = await handler.Handle(
            new GetAccountStatementQuery(customerAccount.Id, PageSize: 1),
            CancellationToken.None);
        var page200FullResult = await handler.Handle(
            new GetAccountStatementQuery(customerAccount.Id, PageSize: 200),
            CancellationToken.None);
        var page200PartialResult = await handler.Handle(
            new GetAccountStatementQuery(customerAccount.Id, AfterSequenceNumber: 1L, PageSize: 200),
            CancellationToken.None);

        page1Result.IsSuccess.Should().BeTrue();
        page1Result.Value.OpeningBalance.Should().Be(0m);
        page1Result.Value.ClosingBalance.Should().Be(1.00m);
        page1Result.Value.NextSequenceNumber.Should().Be(1L);

        page200FullResult.IsSuccess.Should().BeTrue();
        page200FullResult.Value.Entries.Should().HaveCount(200);
        page200FullResult.Value.OpeningBalance.Should().Be(0m);
        page200FullResult.Value.ClosingBalance.Should().Be(200.00m);
        page200FullResult.Value.NextSequenceNumber.Should().Be(200L);

        page200PartialResult.IsSuccess.Should().BeTrue();
        page200PartialResult.Value.Entries.Should().HaveCount(199);
        page200PartialResult.Value.OpeningBalance.Should().Be(1.00m);
        page200PartialResult.Value.ClosingBalance.Should().Be(200.00m);
        page200PartialResult.Value.NextSequenceNumber.Should().BeNull();
    }

    [Fact]
    public async Task GetAccountStatement_WhenNoEntriesMatchWindow_ShouldReturnCurrentBalanceForOpeningAndClosingAndNullCursor()
    {
        var account = Account.Create(Guid.NewGuid(), "CBL-GBP-3000000003", Currency.GBP);
        account.Credit(275.50m);
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(account.Id, cts.Token))
            .ReturnsAsync(account);

        _ledgerEntryRepositoryMock
            .Setup(r => r.GetByAccountIdAsync(account.Id, null, null, 999L, 50, cts.Token))
            .ReturnsAsync(Array.Empty<LedgerEntry>());

        var handler = new GetAccountStatementQueryHandler(
            _accountRepositoryMock.Object,
            _ledgerEntryRepositoryMock.Object);

        var result = await handler.Handle(
            new GetAccountStatementQuery(account.Id, AfterSequenceNumber: 999L),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        result.Value.AccountId.Should().Be(account.Id);
        result.Value.AccountNumber.Should().Be("CBL-GBP-3000000003");
        result.Value.Currency.Should().Be(Currency.GBP);
        result.Value.CurrentBalance.Should().Be(275.50m);
        result.Value.OpeningBalance.Should().Be(275.50m);
        result.Value.ClosingBalance.Should().Be(275.50m);
        result.Value.NextSequenceNumber.Should().BeNull();
        result.Value.PageSize.Should().Be(50);
        result.Value.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task GetAccountStatement_WhenAccountIsInactive_ShouldStillReturnHistoricalStatement()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-INACTIVE", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        var tx1 = LedgerPostingService.PostDeposit("DEP-CLOSED-001", customerAccount, settlementAccount, 100.00m);
        var tx2 = LedgerPostingService.PostWithdrawal("WDR-CLOSED-002", customerAccount, settlementAccount, 100.00m);
        customerAccount.Deactivate();

        var entry1 = tx1.LedgerEntries.Single(e => e.AccountId == customerAccount.Id);
        var entry2 = tx2.LedgerEntries.Single(e => e.AccountId == customerAccount.Id);
        SetSequenceNumber(entry1, 1L);
        SetSequenceNumber(entry2, 2L);

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(customerAccount);

        _ledgerEntryRepositoryMock
            .Setup(r => r.GetByAccountIdAsync(customerAccount.Id, null, null, null, 50, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { entry1, entry2 });

        var handler = new GetAccountStatementQueryHandler(
            _accountRepositoryMock.Object,
            _ledgerEntryRepositoryMock.Object);

        var result = await handler.Handle(new GetAccountStatementQuery(customerAccount.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.OpeningBalance.Should().Be(0m);
        result.Value.ClosingBalance.Should().Be(0m);
        result.Value.CurrentBalance.Should().Be(0m);
        result.Value.Entries.Should().HaveCount(2);
    }

    [Fact]
    public async Task GetAccountStatement_WhenAccountDoesNotExist_ShouldReturnNotFoundWithoutQueryingLedgerEntries()
    {
        var missingAccountId = Guid.NewGuid();
        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(missingAccountId, cts.Token))
            .ReturnsAsync((Account?)null);

        var handler = new GetAccountStatementQueryHandler(
            _accountRepositoryMock.Object,
            _ledgerEntryRepositoryMock.Object);

        var result = await handler.Handle(new GetAccountStatementQuery(missingAccountId), cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Account.NotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);
        result.Error.Message.Should().Contain(missingAccountId.ToString());

        _ledgerEntryRepositoryMock.Verify(
            r => r.GetByAccountIdAsync(
                It.IsAny<Guid>(),
                It.IsAny<DateTime?>(),
                It.IsAny<DateTime?>(),
                It.IsAny<long?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    #endregion

    #region GetAccountStatement Validator Tests

    [Fact]
    public void GetAccountStatementValidator_WhenDefaultsUsedWithValidAccountId_ShouldPass()
    {
        var validator = new GetAccountStatementQueryValidator();

        var result = validator.Validate(new GetAccountStatementQuery(Guid.NewGuid()));

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void GetAccountStatementValidator_WhenBoundaryPageSizesAndValidUtcWindowProvided_ShouldPass()
    {
        var validator = new GetAccountStatementQueryValidator();
        var timestamp = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

        var minPageEqualDates = new GetAccountStatementQuery(
            Guid.NewGuid(),
            FromUtc: timestamp,
            ToUtc: timestamp,
            AfterSequenceNumber: 1L,
            PageSize: GetAccountStatementQueryValidator.MinPageSize);

        var maxPageRange = new GetAccountStatementQuery(
            Guid.NewGuid(),
            FromUtc: timestamp,
            ToUtc: timestamp.AddDays(30),
            AfterSequenceNumber: 1000L,
            PageSize: GetAccountStatementQueryValidator.MaxPageSize);

        validator.Validate(minPageEqualDates).IsValid.Should().BeTrue();
        validator.Validate(maxPageRange).IsValid.Should().BeTrue();
    }

    [Fact]
    public void GetAccountStatementValidator_WhenAccountIdIsEmpty_ShouldFail()
    {
        var validator = new GetAccountStatementQueryValidator();

        var result = validator.Validate(new GetAccountStatementQuery(Guid.Empty));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(GetAccountStatementQuery.AccountId));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-50)]
    [InlineData(201)]
    [InlineData(1000)]
    public void GetAccountStatementValidator_WhenPageSizeOutOfRange_ShouldFail(int invalidPageSize)
    {
        var validator = new GetAccountStatementQueryValidator();

        var result = validator.Validate(new GetAccountStatementQuery(Guid.NewGuid(), PageSize: invalidPageSize));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(GetAccountStatementQuery.PageSize));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(-999L)]
    public void GetAccountStatementValidator_WhenAfterSequenceNumberIsZeroOrNegative_ShouldFail(long invalidCursor)
    {
        var validator = new GetAccountStatementQueryValidator();

        var result = validator.Validate(new GetAccountStatementQuery(Guid.NewGuid(), AfterSequenceNumber: invalidCursor));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(GetAccountStatementQuery.AfterSequenceNumber));
    }

    [Theory]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    public void GetAccountStatementValidator_WhenFromUtcIsNotUtc_ShouldFailWithExpectedMessage(DateTimeKind kind)
    {
        var validator = new GetAccountStatementQueryValidator();
        var nonUtc = new DateTime(2026, 5, 1, 10, 0, 0, kind);

        var result = validator.Validate(new GetAccountStatementQuery(Guid.NewGuid(), FromUtc: nonUtc));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e =>
            e.PropertyName == nameof(GetAccountStatementQuery.FromUtc)
            && e.ErrorMessage == "FromUtc must be a UTC timestamp.");
    }

    [Theory]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    public void GetAccountStatementValidator_WhenToUtcIsNotUtc_ShouldFailWithExpectedMessage(DateTimeKind kind)
    {
        var validator = new GetAccountStatementQueryValidator();
        var nonUtc = new DateTime(2026, 5, 1, 10, 0, 0, kind);

        var result = validator.Validate(new GetAccountStatementQuery(Guid.NewGuid(), ToUtc: nonUtc));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e =>
            e.PropertyName == nameof(GetAccountStatementQuery.ToUtc)
            && e.ErrorMessage == "ToUtc must be a UTC timestamp.");
    }

    [Fact]
    public void GetAccountStatementValidator_WhenFromUtcIsAfterToUtc_ShouldFailWithExpectedMessage()
    {
        var validator = new GetAccountStatementQueryValidator();
        var fromUtc = new DateTime(2026, 5, 2, 0, 0, 0, DateTimeKind.Utc);
        var toUtc = new DateTime(2026, 5, 1, 23, 59, 59, DateTimeKind.Utc);

        var result = validator.Validate(new GetAccountStatementQuery(Guid.NewGuid(), FromUtc: fromUtc, ToUtc: toUtc));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e =>
            e.PropertyName == nameof(GetAccountStatementQuery.FromUtc)
            && e.ErrorMessage == "FromUtc must be earlier than or equal to ToUtc.");
    }

    [Fact]
    public void GetAccountStatementValidator_WhenOnlyOneUtcBoundIsProvided_ShouldPass()
    {
        var validator = new GetAccountStatementQueryValidator();
        var utc = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

        validator.Validate(new GetAccountStatementQuery(Guid.NewGuid(), FromUtc: utc)).IsValid.Should().BeTrue();
        validator.Validate(new GetAccountStatementQuery(Guid.NewGuid(), ToUtc: utc)).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData(DateTimeKind.Utc, DateTimeKind.Local, nameof(GetAccountStatementQuery.ToUtc))]
    [InlineData(DateTimeKind.Utc, DateTimeKind.Unspecified, nameof(GetAccountStatementQuery.ToUtc))]
    [InlineData(DateTimeKind.Local, DateTimeKind.Utc, nameof(GetAccountStatementQuery.FromUtc))]
    [InlineData(DateTimeKind.Unspecified, DateTimeKind.Utc, nameof(GetAccountStatementQuery.FromUtc))]
    public void GetAccountStatementValidator_WhenCrossDateTimeKindBoundsProvided_ShouldRejectNonUtcBound(
        DateTimeKind fromKind,
        DateTimeKind toKind,
        string expectedPropertyName)
    {
        var validator = new GetAccountStatementQueryValidator();
        var from = new DateTime(2026, 5, 1, 0, 0, 0, fromKind);
        var to = new DateTime(2026, 5, 2, 0, 0, 0, toKind);

        var result = validator.Validate(new GetAccountStatementQuery(Guid.NewGuid(), FromUtc: from, ToUtc: to));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == expectedPropertyName);
    }

    #endregion

    #region GetTransactionById Tests

    [Fact]
    public async Task GetTransactionById_WhenTransactionExists_ShouldReturnTransactionDtoWithOrderedLedgerEntries()
    {
        var sourceAccount = Account.Create(Guid.NewGuid(), "CBL-USD-4000000001", Currency.USD);
        var destinationAccount = Account.Create(Guid.NewGuid(), "CBL-USD-4000000002", Currency.USD);
        sourceAccount.Credit(500.00m);

        var transaction = LedgerPostingService.PostTransfer(
            "TRF-LOOKUP-001",
            sourceAccount,
            destinationAccount,
            125.50m,
            "Invoice #42",
            "{\"channel\":\"web\"}");

        var debitLeg = transaction.LedgerEntries.Single(e => e.AccountId == sourceAccount.Id);
        var creditLeg = transaction.LedgerEntries.Single(e => e.AccountId == destinationAccount.Id);
        // Assign inverted sequence numbers to verify TransactionDto.FromEntity sorts ascending by SequenceNumber.
        SetSequenceNumber(debitLeg, 50L);
        SetSequenceNumber(creditLeg, 40L);

        using var cts = new CancellationTokenSource();

        _transactionRepositoryMock
            .Setup(r => r.GetByIdAsync(transaction.Id, cts.Token))
            .ReturnsAsync(transaction);

        var handler = new GetTransactionByIdQueryHandler(_transactionRepositoryMock.Object);

        var result = await handler.Handle(new GetTransactionByIdQuery(transaction.Id), cts.Token);

        result.IsSuccess.Should().BeTrue();
        var dto = result.Value;

        dto.Id.Should().Be(transaction.Id);
        dto.Reference.Should().Be("TRF-LOOKUP-001");
        dto.Type.Should().Be(TransactionType.Transfer);
        dto.Amount.Should().Be(125.50m);
        dto.Currency.Should().Be(Currency.USD);
        dto.Description.Should().Be("Invoice #42");
        dto.Metadata.Should().Be("{\"channel\":\"web\"}");
        dto.ProcessedAtUtc.Should().Be(transaction.ProcessedAtUtc);
        dto.CreatedAtUtc.Should().Be(transaction.CreatedAtUtc);

        dto.LedgerEntries.Should().HaveCount(2);
        dto.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);
        dto.LedgerEntries[0].SequenceNumber.Should().Be(40L);
        dto.LedgerEntries[0].AccountId.Should().Be(destinationAccount.Id);
        dto.LedgerEntries[0].Amount.Should().Be(125.50m);
        dto.LedgerEntries[1].SequenceNumber.Should().Be(50L);
        dto.LedgerEntries[1].AccountId.Should().Be(sourceAccount.Id);
        dto.LedgerEntries[1].Amount.Should().Be(-125.50m);

        _transactionRepositoryMock.Verify(r => r.GetByIdAsync(transaction.Id, cts.Token), Times.Once);
    }

    [Fact]
    public async Task GetTransactionById_WhenTransactionDoesNotExist_ShouldReturnNotFound()
    {
        var missingId = Guid.NewGuid();
        using var cts = new CancellationTokenSource();

        _transactionRepositoryMock
            .Setup(r => r.GetByIdAsync(missingId, cts.Token))
            .ReturnsAsync((Transaction?)null);

        var handler = new GetTransactionByIdQueryHandler(_transactionRepositoryMock.Object);

        var result = await handler.Handle(new GetTransactionByIdQuery(missingId), cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.NotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);
        result.Error.Message.Should().Be($"Transaction with ID '{missingId}' was not found.");
    }

    [Fact]
    public void GetTransactionByIdValidator_WhenTransactionIdIsEmpty_ShouldFail()
    {
        var validator = new GetTransactionByIdQueryValidator();

        var result = validator.Validate(new GetTransactionByIdQuery(Guid.Empty));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(GetTransactionByIdQuery.TransactionId));
    }

    [Fact]
    public void GetTransactionByIdValidator_WhenTransactionIdIsValid_ShouldPass()
    {
        var validator = new GetTransactionByIdQueryValidator();

        var result = validator.Validate(new GetTransactionByIdQuery(Guid.NewGuid()));

        result.IsValid.Should().BeTrue();
    }

    #endregion

    #region GetTransactionByReference Tests

    [Fact]
    public async Task GetTransactionByReference_WhenTransactionExists_ShouldTrimReferenceAndReturnOrderedTransactionDto()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-5000000001", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        var transaction = LedgerPostingService.PostDeposit(
            "DEP-REF-2026-001",
            customerAccount,
            settlementAccount,
            350.00m,
            "Payroll deposit");

        var settlementLeg = transaction.LedgerEntries.Single(e => e.AccountId == settlementAccount.Id);
        var customerLeg = transaction.LedgerEntries.Single(e => e.AccountId == customerAccount.Id);
        SetSequenceNumber(settlementLeg, 102L);
        SetSequenceNumber(customerLeg, 101L);

        using var cts = new CancellationTokenSource();

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-REF-2026-001", cts.Token))
            .ReturnsAsync(transaction);

        var handler = new GetTransactionByReferenceQueryHandler(_transactionRepositoryMock.Object);

        var result = await handler.Handle(
            new GetTransactionByReferenceQuery("  DEP-REF-2026-001  "),
            cts.Token);

        result.IsSuccess.Should().BeTrue();
        var dto = result.Value;

        dto.Id.Should().Be(transaction.Id);
        dto.Reference.Should().Be("DEP-REF-2026-001");
        dto.Type.Should().Be(TransactionType.Deposit);
        dto.Amount.Should().Be(350.00m);
        dto.Currency.Should().Be(Currency.USD);
        dto.Description.Should().Be("Payroll deposit");
        dto.LedgerEntries.Should().HaveCount(2);
        dto.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);
        dto.LedgerEntries[0].SequenceNumber.Should().Be(101L);
        dto.LedgerEntries[0].AccountId.Should().Be(customerAccount.Id);
        dto.LedgerEntries[1].SequenceNumber.Should().Be(102L);
        dto.LedgerEntries[1].AccountId.Should().Be(settlementAccount.Id);

        _transactionRepositoryMock.Verify(r => r.GetByReferenceAsync("DEP-REF-2026-001", cts.Token), Times.Once);
    }

    [Fact]
    public async Task GetTransactionByReference_WhenTransactionDoesNotExist_ShouldReturnNotFoundWithTrimmedReference()
    {
        using var cts = new CancellationTokenSource();

        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("TXN-MISSING-999", cts.Token))
            .ReturnsAsync((Transaction?)null);

        var handler = new GetTransactionByReferenceQueryHandler(_transactionRepositoryMock.Object);

        var result = await handler.Handle(
            new GetTransactionByReferenceQuery("  TXN-MISSING-999  "),
            cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.NotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);
        result.Error.Message.Should().Be("Transaction with reference 'TXN-MISSING-999' was not found.");

        _transactionRepositoryMock.Verify(r => r.GetByReferenceAsync("TXN-MISSING-999", cts.Token), Times.Once);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void GetTransactionByReferenceValidator_WhenNullEmptyOrWhitespace_ShouldFail(string? reference)
    {
        var validator = new GetTransactionByReferenceQueryValidator();

        var result = validator.Validate(new GetTransactionByReferenceQuery(reference!));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(GetTransactionByReferenceQuery.Reference));
    }

    [Fact]
    public void GetTransactionByReferenceValidator_WhenTrimmedLengthAtBoundary_ShouldPassFor100AndFailFor101()
    {
        var validator = new GetTransactionByReferenceQueryValidator();

        var validPadded = "  " + new string('R', BankingValidationExtensions.MaxReferenceLength) + "  ";
        var tooLong = new string('R', BankingValidationExtensions.MaxReferenceLength + 1);

        validator.Validate(new GetTransactionByReferenceQuery(validPadded)).IsValid.Should().BeTrue();

        var failure = validator.Validate(new GetTransactionByReferenceQuery(tooLong));
        failure.IsValid.Should().BeFalse();
        failure.Errors.Should().ContainSingle(e => e.PropertyName == nameof(GetTransactionByReferenceQuery.Reference));
    }

    #endregion

    #region MediatR Pipeline Tests

    [Fact]
    public async Task MediatRPipeline_WhenQueriesAreInvalid_ShouldShortCircuitWithoutCallingRepositories()
    {
        var services = new ServiceCollection();
        services.AddApplication();
        services.AddScoped(_ => _accountRepositoryMock.Object);
        services.AddScoped(_ => _ledgerEntryRepositoryMock.Object);
        services.AddScoped(_ => _transactionRepositoryMock.Object);
        services.AddScoped(_ => Mock.Of<IUnitOfWork>());

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var invalidStatement = await sender.Send(new GetAccountStatementQuery(
            AccountId: Guid.Empty,
            FromUtc: new DateTime(2026, 6, 2, 0, 0, 0, DateTimeKind.Unspecified),
            ToUtc: new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Local),
            AfterSequenceNumber: 0L,
            PageSize: 201));

        var invalidById = await sender.Send(new GetTransactionByIdQuery(Guid.Empty));
        var invalidByRef = await sender.Send(new GetTransactionByReferenceQuery("   "));

        invalidStatement.IsFailure.Should().BeTrue();
        invalidStatement.Error.Code.Should().Be("Validation.Failed");
        invalidStatement.Error.Type.Should().Be(ErrorType.Validation);
        invalidStatement.Error.ValidationErrors.Should().ContainKeys(
            nameof(GetAccountStatementQuery.AccountId),
            nameof(GetAccountStatementQuery.FromUtc),
            nameof(GetAccountStatementQuery.ToUtc),
            nameof(GetAccountStatementQuery.AfterSequenceNumber),
            nameof(GetAccountStatementQuery.PageSize));

        invalidById.IsFailure.Should().BeTrue();
        invalidById.Error.Type.Should().Be(ErrorType.Validation);
        invalidById.Error.ValidationErrors.Should().ContainKey(nameof(GetTransactionByIdQuery.TransactionId));

        invalidByRef.IsFailure.Should().BeTrue();
        invalidByRef.Error.Type.Should().Be(ErrorType.Validation);
        invalidByRef.Error.ValidationErrors.Should().ContainKey(nameof(GetTransactionByReferenceQuery.Reference));

        _accountRepositoryMock.Verify(
            r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _ledgerEntryRepositoryMock.Verify(
            r => r.GetByAccountIdAsync(
                It.IsAny<Guid>(),
                It.IsAny<DateTime?>(),
                It.IsAny<DateTime?>(),
                It.IsAny<long?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        _transactionRepositoryMock.Verify(
            r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _transactionRepositoryMock.Verify(
            r => r.GetByReferenceAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task MediatRPipeline_WhenQueriesAreValid_ShouldInvokeHandlersPropagateCancellationTokenAndReturnResults()
    {
        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-USD-PIPE-0001", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var transaction = LedgerPostingService.PostDeposit("DEP-PIPE-QRY-001", customerAccount, settlementAccount, 180.00m);
        var customerEntry = transaction.LedgerEntries.Single(e => e.AccountId == customerAccount.Id);
        SetSequenceNumber(customerEntry, 77L);

        using var cts = new CancellationTokenSource();

        _accountRepositoryMock
            .Setup(r => r.GetByIdAsync(customerAccount.Id, cts.Token))
            .ReturnsAsync(customerAccount);
        _ledgerEntryRepositoryMock
            .Setup(r => r.GetByAccountIdAsync(customerAccount.Id, null, null, null, 1, cts.Token))
            .ReturnsAsync(new[] { customerEntry });
        _transactionRepositoryMock
            .Setup(r => r.GetByIdAsync(transaction.Id, cts.Token))
            .ReturnsAsync(transaction);
        _transactionRepositoryMock
            .Setup(r => r.GetByReferenceAsync("DEP-PIPE-QRY-001", cts.Token))
            .ReturnsAsync(transaction);

        var services = new ServiceCollection();
        services.AddApplication();
        services.AddScoped(_ => _accountRepositoryMock.Object);
        services.AddScoped(_ => _ledgerEntryRepositoryMock.Object);
        services.AddScoped(_ => _transactionRepositoryMock.Object);
        services.AddScoped(_ => Mock.Of<IUnitOfWork>());

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var statementResult = await sender.Send(new GetAccountStatementQuery(customerAccount.Id, PageSize: 1), cts.Token);
        var byIdResult = await sender.Send(new GetTransactionByIdQuery(transaction.Id), cts.Token);
        var byRefResult = await sender.Send(new GetTransactionByReferenceQuery("  DEP-PIPE-QRY-001  "), cts.Token);

        statementResult.IsSuccess.Should().BeTrue();
        statementResult.Value.OpeningBalance.Should().Be(0m);
        statementResult.Value.ClosingBalance.Should().Be(180.00m);
        statementResult.Value.NextSequenceNumber.Should().Be(77L);

        byIdResult.IsSuccess.Should().BeTrue();
        byIdResult.Value.Id.Should().Be(transaction.Id);

        byRefResult.IsSuccess.Should().BeTrue();
        byRefResult.Value.Reference.Should().Be("DEP-PIPE-QRY-001");

        _accountRepositoryMock.Verify(r => r.GetByIdAsync(customerAccount.Id, cts.Token), Times.Once);
        _ledgerEntryRepositoryMock.Verify(r => r.GetByAccountIdAsync(customerAccount.Id, null, null, null, 1, cts.Token), Times.Once);
        _transactionRepositoryMock.Verify(r => r.GetByIdAsync(transaction.Id, cts.Token), Times.Once);
        _transactionRepositoryMock.Verify(r => r.GetByReferenceAsync("DEP-PIPE-QRY-001", cts.Token), Times.Once);
    }

    #endregion

    #region Guard Clause Tests

    [Fact]
    public async Task QueryHandlerConstructorsAndHandle_WhenArgumentsAreNull_ShouldThrowArgumentNullException()
    {
        var actStatementNullAccountRepo = () => new GetAccountStatementQueryHandler(null!, _ledgerEntryRepositoryMock.Object);
        var actStatementNullLedgerRepo = () => new GetAccountStatementQueryHandler(_accountRepositoryMock.Object, null!);
        var actByIdNullRepo = () => new GetTransactionByIdQueryHandler(null!);
        var actByRefNullRepo = () => new GetTransactionByReferenceQueryHandler(null!);

        actStatementNullAccountRepo.Should().Throw<ArgumentNullException>();
        actStatementNullLedgerRepo.Should().Throw<ArgumentNullException>();
        actByIdNullRepo.Should().Throw<ArgumentNullException>();
        actByRefNullRepo.Should().Throw<ArgumentNullException>();

        var statementHandler = new GetAccountStatementQueryHandler(_accountRepositoryMock.Object, _ledgerEntryRepositoryMock.Object);
        var byIdHandler = new GetTransactionByIdQueryHandler(_transactionRepositoryMock.Object);
        var byRefHandler = new GetTransactionByReferenceQueryHandler(_transactionRepositoryMock.Object);

        await FluentActions.Awaiting(() => statementHandler.Handle(null!, CancellationToken.None))
            .Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => byIdHandler.Handle(null!, CancellationToken.None))
            .Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => byRefHandler.Handle(null!, CancellationToken.None))
            .Should().ThrowAsync<ArgumentNullException>();
    }

    #endregion

    private static void SetSequenceNumber(LedgerEntry entry, long sequenceNumber)
    {
        var property = typeof(LedgerEntry).GetProperty(nameof(LedgerEntry.SequenceNumber))!;
        property.SetValue(entry, sequenceNumber);
    }
}
