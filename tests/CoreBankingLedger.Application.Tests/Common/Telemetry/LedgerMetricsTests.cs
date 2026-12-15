using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using CoreBankingLedger.Application.Common.Results;
using CoreBankingLedger.Application.Common.Telemetry;
using CoreBankingLedger.Application.Features.Accounts;
using CoreBankingLedger.Application.Features.Accounts.ActivateAccount;
using CoreBankingLedger.Application.Features.Accounts.DeactivateAccount;
using CoreBankingLedger.Application.Features.Transactions;
using CoreBankingLedger.Application.Features.Transactions.ProcessDeposit;
using CoreBankingLedger.Application.Features.Transactions.ProcessWithdrawal;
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

namespace CoreBankingLedger.Application.Tests.Common.Telemetry;

public sealed class LedgerMetricsTests
{
    [Fact]
    public void AddApplication_ShouldRegisterLedgerMetricsSingletonAndResolveHandlersWithStrictValidation()
    {
        var services = new ServiceCollection();
        services.AddApplication();
        services.AddScoped(_ => Mock.Of<IAccountRepository>());
        services.AddScoped(_ => Mock.Of<ITransactionRepository>());
        services.AddScoped(_ => Mock.Of<ILedgerEntryRepository>());
        services.AddScoped(_ => Mock.Of<IUnitOfWork>());

        services.Should().Contain(d =>
            d.ServiceType == typeof(ILedgerMetrics)
            && d.ImplementationType == typeof(LedgerMetrics)
            && d.Lifetime == ServiceLifetime.Singleton);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;

        var metrics = sp.GetRequiredService<ILedgerMetrics>();
        metrics.Should().BeOfType<LedgerMetrics>();

        sp.GetRequiredService<IRequestHandler<ProcessDepositCommand, Result<TransactionDto>>>()
            .Should().BeOfType<ProcessDepositCommandHandler>();
        sp.GetRequiredService<IRequestHandler<ProcessWithdrawalCommand, Result<TransactionDto>>>()
            .Should().BeOfType<ProcessWithdrawalCommandHandler>();
        sp.GetRequiredService<IRequestHandler<TransferFundsCommand, Result<TransactionDto>>>()
            .Should().BeOfType<TransferFundsCommandHandler>();
        sp.GetRequiredService<IRequestHandler<ActivateAccountCommand, Result<AccountDto>>>()
            .Should().BeOfType<ActivateAccountCommandHandler>();
        sp.GetRequiredService<IRequestHandler<DeactivateAccountCommand, Result<AccountDto>>>()
            .Should().BeOfType<DeactivateAccountCommandHandler>();
    }

    [Fact]
    public void LedgerMetrics_DirectRecordingAndGuards_ShouldEmitExpectedInstrumentsAndValidateInputs()
    {
        using var metrics = new LedgerMetrics();
        using var collector = new TelemetryCollector();

        metrics.RecordTransaction(LedgerMetrics.TransactionTypeDeposit, Currency.USD, LedgerMetrics.OutcomeSucceeded);
        metrics.RecordConcurrencyConflict(LedgerMetrics.OperationTransfer);
        metrics.RecordTransferDuration(42.5, Currency.EUR, LedgerMetrics.OutcomeSucceeded);
        metrics.RecordTransferDuration(-5.0, Currency.GBP, LedgerMetrics.OutcomeFailed);

        using (var activity = metrics.StartActivity("ledger.test.op"))
        {
            activity.Should().NotBeNull();
            activity!.DisplayName.Should().Be("ledger.test.op");
            activity.Source.Name.Should().Be(LedgerMetrics.ActivitySourceName);
        }

        collector.LongMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == LedgerMetrics.TransactionsCountMetricName
            && m.Unit == "{transaction}"
            && m.Value == 1
            && m.HasTag("transaction.type", "deposit")
            && m.HasTag("currency", "USD")
            && m.HasTag("outcome", "succeeded"));

        collector.LongMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == LedgerMetrics.ConcurrencyConflictsCountMetricName
            && m.Unit == "{conflict}"
            && m.Value == 1
            && m.HasTag("operation", "transfer"));

        collector.DoubleMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == LedgerMetrics.TransferDurationMetricName
            && m.Unit == "ms"
            && Math.Abs(m.Value - 42.5) < 0.001
            && m.HasTag("currency", "EUR")
            && m.HasTag("outcome", "succeeded"));

        collector.DoubleMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == LedgerMetrics.TransferDurationMetricName
            && Math.Abs(m.Value - 0d) < 0.001
            && m.HasTag("currency", "GBP")
            && m.HasTag("outcome", "failed"));

        var actBlankType = () => metrics.RecordTransaction(" ", Currency.USD, LedgerMetrics.OutcomeSucceeded);
        var actBlankOutcome = () => metrics.RecordTransaction(LedgerMetrics.TransactionTypeDeposit, Currency.USD, "");
        var actBlankOperation = () => metrics.RecordConcurrencyConflict(" ");
        var actBlankDurationOutcome = () => metrics.RecordTransferDuration(1.0, Currency.USD, " ");
        var actBlankActivity = () => metrics.StartActivity(" ");

        actBlankType.Should().Throw<ArgumentException>();
        actBlankOutcome.Should().Throw<ArgumentException>();
        actBlankOperation.Should().Throw<ArgumentException>();
        actBlankDurationOutcome.Should().Throw<ArgumentException>();
        actBlankActivity.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task ProcessDepositCommandHandler_ShouldRecordSucceededReplayFailedAndConflictMetrics()
    {
        using var metrics = new LedgerMetrics();
        using var collector = new TelemetryCollector();

        var accountRepo = new Mock<IAccountRepository>();
        var transactionRepo = new Mock<ITransactionRepository>();
        var unitOfWork = new Mock<IUnitOfWork>();

        unitOfWork
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                It.IsAny<CancellationToken>()))
            .Returns<Func<CancellationToken, Task<Result<TransactionDto>>>, CancellationToken>(
                (op, ct) => op(ct));

        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-DEP-METRIC-01", Currency.USD);
        var settlementAccount = Account.CreateSystemAccount("SYS-SET-USD", Currency.USD, AccountType.SystemSettlement);

        accountRepo.Setup(r => r.GetByIdAsync(customerAccount.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(customerAccount);
        accountRepo.Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD, It.IsAny<CancellationToken>()))
            .ReturnsAsync(settlementAccount);

        var handler = new ProcessDepositCommandHandler(
            accountRepo.Object,
            transactionRepo.Object,
            unitOfWork.Object,
            metrics);

        // 1. Succeeded deposit
        transactionRepo.Setup(r => r.GetByReferenceAsync("DEP-MET-01", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Transaction?)null);

        var successResult = await handler.Handle(
            new ProcessDepositCommand(customerAccount.Id, 250.00m, Currency.USD, "DEP-MET-01"),
            CancellationToken.None);

        successResult.IsSuccess.Should().BeTrue();

        // 2. Idempotent replay
        var replayCustomer = Account.Create(Guid.NewGuid(), "CBL-DEP-METRIC-02", Currency.USD);
        var replaySettlement = Account.CreateSystemAccount("SYS-SET-USD-2", Currency.USD, AccountType.SystemSettlement);
        var existingDeposit = LedgerPostingService.PostDeposit("DEP-MET-02", replayCustomer, replaySettlement, 100.00m);

        transactionRepo.Setup(r => r.GetByReferenceAsync("DEP-MET-02", It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingDeposit);

        var replayResult = await handler.Handle(
            new ProcessDepositCommand(replayCustomer.Id, 100.00m, Currency.USD, "DEP-MET-02"),
            CancellationToken.None);

        replayResult.IsSuccess.Should().BeTrue();

        // 3. Concurrency conflict
        transactionRepo.Setup(r => r.GetByReferenceAsync("DEP-MET-03", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Transaction?)null);
        unitOfWork
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ConcurrencyException(customerAccount.Id));

        var conflictResult = await handler.Handle(
            new ProcessDepositCommand(customerAccount.Id, 50.00m, Currency.USD, "DEP-MET-03"),
            CancellationToken.None);

        conflictResult.IsFailure.Should().BeTrue();
        conflictResult.Error.Code.Should().Be("Transaction.ConcurrencyConflict");

        collector.LongMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == LedgerMetrics.TransactionsCountMetricName
            && m.HasTag("transaction.type", "deposit")
            && m.HasTag("currency", "USD")
            && m.HasTag("outcome", "succeeded"));

        collector.LongMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == LedgerMetrics.TransactionsCountMetricName
            && m.HasTag("transaction.type", "deposit")
            && m.HasTag("currency", "USD")
            && m.HasTag("outcome", "idempotent_replay"));

        collector.LongMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == LedgerMetrics.TransactionsCountMetricName
            && m.HasTag("transaction.type", "deposit")
            && m.HasTag("currency", "USD")
            && m.HasTag("outcome", "failed"));

        collector.LongMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == LedgerMetrics.ConcurrencyConflictsCountMetricName
            && m.HasTag("operation", "deposit"));

        collector.Activities.Should().Contain(a =>
            a.DisplayName == "ledger.deposit"
            && ActivityHasTag(a, "transaction.type", "deposit")
            && ActivityHasTag(a, "currency", "USD")
            && ActivityHasTag(a, "transaction.outcome", "succeeded")
            && a.Status == ActivityStatusCode.Ok);
    }

    [Fact]
    public async Task ProcessWithdrawalCommandHandler_ShouldRecordSucceededFailedAndConflictMetrics()
    {
        using var metrics = new LedgerMetrics();
        using var collector = new TelemetryCollector();

        var accountRepo = new Mock<IAccountRepository>();
        var transactionRepo = new Mock<ITransactionRepository>();
        var unitOfWork = new Mock<IUnitOfWork>();

        unitOfWork
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                It.IsAny<CancellationToken>()))
            .Returns<Func<CancellationToken, Task<Result<TransactionDto>>>, CancellationToken>(
                (op, ct) => op(ct));

        var customerAccount = Account.Create(Guid.NewGuid(), "CBL-WDR-METRIC-01", Currency.EUR);
        customerAccount.Credit(300.00m);
        var settlementAccount = Account.CreateSystemAccount("SYS-SET-EUR", Currency.EUR, AccountType.SystemSettlement);

        accountRepo.Setup(r => r.GetByIdAsync(customerAccount.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(customerAccount);
        accountRepo.Setup(r => r.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.EUR, It.IsAny<CancellationToken>()))
            .ReturnsAsync(settlementAccount);
        transactionRepo.Setup(r => r.GetByReferenceAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Transaction?)null);

        var handler = new ProcessWithdrawalCommandHandler(
            accountRepo.Object,
            transactionRepo.Object,
            unitOfWork.Object,
            metrics);

        // 1. Succeeded withdrawal
        var successResult = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 100.00m, Currency.EUR, "WDR-MET-01"),
            CancellationToken.None);
        successResult.IsSuccess.Should().BeTrue();

        // 2. Failed withdrawal (insufficient funds)
        var insufficientResult = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 999.00m, Currency.EUR, "WDR-MET-02"),
            CancellationToken.None);
        insufficientResult.IsFailure.Should().BeTrue();

        // 3. Concurrency conflict
        unitOfWork
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ConcurrencyException(customerAccount.Id));

        var conflictResult = await handler.Handle(
            new ProcessWithdrawalCommand(customerAccount.Id, 25.00m, Currency.EUR, "WDR-MET-03"),
            CancellationToken.None);
        conflictResult.IsFailure.Should().BeTrue();

        collector.LongMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == LedgerMetrics.TransactionsCountMetricName
            && m.HasTag("transaction.type", "withdrawal")
            && m.HasTag("currency", "EUR")
            && m.HasTag("outcome", "succeeded"));

        collector.LongMeasurements.Count(m =>
            m.InstrumentName == LedgerMetrics.TransactionsCountMetricName
            && m.HasTag("transaction.type", "withdrawal")
            && m.HasTag("currency", "EUR")
            && m.HasTag("outcome", "failed")).Should().Be(2);

        collector.LongMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == LedgerMetrics.ConcurrencyConflictsCountMetricName
            && m.HasTag("operation", "withdrawal"));

        collector.Activities.Should().Contain(a =>
            a.DisplayName == "ledger.withdrawal"
            && ActivityHasTag(a, "transaction.outcome", "failed")
            && a.Status == ActivityStatusCode.Error);
    }

    [Fact]
    public async Task TransferFundsCommandHandler_WhenRetryableConflictsSucceed_ShouldRecordEachConflictDurationAndTransaction()
    {
        using var metrics = new LedgerMetrics();
        using var collector = new TelemetryCollector();

        var accountRepo = new Mock<IAccountRepository>();
        var transactionRepo = new Mock<ITransactionRepository>();
        var unitOfWork = new Mock<IUnitOfWork>();

        unitOfWork
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                It.IsAny<CancellationToken>()))
            .Returns<Func<CancellationToken, Task<Result<TransactionDto>>>, CancellationToken>(
                (op, ct) => op(ct));

        var sourceTemplate = Account.Create(Guid.NewGuid(), "CBL-TRF-M-SRC", Currency.USD);
        var destinationTemplate = Account.Create(Guid.NewGuid(), "CBL-TRF-M-DST", Currency.USD);

        transactionRepo
            .Setup(r => r.GetByReferenceAsync("TRF-MET-RETRY-01", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Transaction?)null);

        accountRepo
            .Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var src = CloneAccountWithBalance(sourceTemplate, 500.00m);
                var dst = CloneAccountWithBalance(destinationTemplate, 100.00m);
                return new[] { src, dst }.OrderBy(a => a.Id).ToArray();
            });

        var saveAttempts = 0;
        unitOfWork
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                saveAttempts++;
                if (saveAttempts <= 2)
                {
                    throw new ConcurrencyException(sourceTemplate.Id);
                }

                return Task.FromResult(3);
            });

        var handler = new TransferFundsCommandHandler(
            accountRepo.Object,
            transactionRepo.Object,
            unitOfWork.Object,
            retryDelayAsync: (_, _) => Task.CompletedTask,
            ledgerMetrics: metrics);

        var result = await handler.Handle(
            new TransferFundsCommand(
                sourceTemplate.Id,
                destinationTemplate.Id,
                125.00m,
                Currency.USD,
                "TRF-MET-RETRY-01"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        saveAttempts.Should().Be(3);

        collector.LongMeasurements.Count(m =>
            m.InstrumentName == LedgerMetrics.ConcurrencyConflictsCountMetricName
            && m.HasTag("operation", "transfer")).Should().Be(2);

        collector.LongMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == LedgerMetrics.TransactionsCountMetricName
            && m.HasTag("transaction.type", "transfer")
            && m.HasTag("currency", "USD")
            && m.HasTag("outcome", "succeeded"));

        collector.DoubleMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == LedgerMetrics.TransferDurationMetricName
            && m.Value >= 0d
            && m.HasTag("currency", "USD")
            && m.HasTag("outcome", "succeeded"));

        collector.Activities.Should().ContainSingle(a =>
            a.DisplayName == "ledger.transfer"
            && ActivityHasTag(a, "transaction.type", "transfer")
            && ActivityHasTag(a, "currency", "USD")
            && ActivityHasTag(a, "transaction.outcome", "succeeded")
            && a.Status == ActivityStatusCode.Ok);
    }

    [Fact]
    public async Task TransferFundsCommandHandler_WhenRetriesExhausted_ShouldRecordAllConflictsAndFailedDuration()
    {
        using var metrics = new LedgerMetrics();
        using var collector = new TelemetryCollector();

        var accountRepo = new Mock<IAccountRepository>();
        var transactionRepo = new Mock<ITransactionRepository>();
        var unitOfWork = new Mock<IUnitOfWork>();

        unitOfWork
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Result<TransactionDto>>>>(),
                It.IsAny<CancellationToken>()))
            .Returns<Func<CancellationToken, Task<Result<TransactionDto>>>, CancellationToken>(
                (op, ct) => op(ct));

        var sourceTemplate = Account.Create(Guid.NewGuid(), "CBL-TRF-EX-SRC", Currency.GBP);
        var destinationTemplate = Account.Create(Guid.NewGuid(), "CBL-TRF-EX-DST", Currency.GBP);

        transactionRepo
            .Setup(r => r.GetByReferenceAsync("TRF-MET-EXHAUST-01", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Transaction?)null);

        accountRepo
            .Setup(r => r.GetByIdsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var src = CloneAccountWithBalance(sourceTemplate, 500.00m);
                var dst = CloneAccountWithBalance(destinationTemplate, 100.00m);
                return new[] { src, dst }.OrderBy(a => a.Id).ToArray();
            });

        unitOfWork
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ConcurrencyException(sourceTemplate.Id));

        var handler = new TransferFundsCommandHandler(
            accountRepo.Object,
            transactionRepo.Object,
            unitOfWork.Object,
            retryDelayAsync: (_, _) => Task.CompletedTask,
            ledgerMetrics: metrics);

        var result = await handler.Handle(
            new TransferFundsCommand(
                sourceTemplate.Id,
                destinationTemplate.Id,
                50.00m,
                Currency.GBP,
                "TRF-MET-EXHAUST-01"),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transaction.ConcurrencyConflict");

        collector.LongMeasurements.Count(m =>
            m.InstrumentName == LedgerMetrics.ConcurrencyConflictsCountMetricName
            && m.HasTag("operation", "transfer")).Should().Be(TransferFundsCommandHandler.MaxConcurrencyRetries + 1);

        collector.LongMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == LedgerMetrics.TransactionsCountMetricName
            && m.HasTag("transaction.type", "transfer")
            && m.HasTag("currency", "GBP")
            && m.HasTag("outcome", "failed"));

        collector.DoubleMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == LedgerMetrics.TransferDurationMetricName
            && m.Value >= 0d
            && m.HasTag("currency", "GBP")
            && m.HasTag("outcome", "failed"));
    }

    [Fact]
    public async Task AccountLifecycleHandlers_WhenConcurrencyExceptionOccurs_ShouldRecordAccountLifecycleConflictMetric()
    {
        using var metrics = new LedgerMetrics();
        using var collector = new TelemetryCollector();

        var accountRepo = new Mock<IAccountRepository>();
        var unitOfWork = new Mock<IUnitOfWork>();

        var activeZeroAccount = Account.Create(Guid.NewGuid(), "CBL-LIFE-M-01", Currency.USD);
        var inactiveAccount = Account.Create(Guid.NewGuid(), "CBL-LIFE-M-02", Currency.USD);
        inactiveAccount.Deactivate();

        accountRepo.Setup(r => r.GetByIdAsync(activeZeroAccount.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(activeZeroAccount);
        accountRepo.Setup(r => r.GetByIdAsync(inactiveAccount.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(inactiveAccount);

        unitOfWork
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ConcurrencyException(activeZeroAccount.Id));

        var deactivateHandler = new DeactivateAccountCommandHandler(accountRepo.Object, unitOfWork.Object, metrics);
        var activateHandler = new ActivateAccountCommandHandler(accountRepo.Object, unitOfWork.Object, metrics);

        var deactivateResult = await deactivateHandler.Handle(
            new DeactivateAccountCommand(activeZeroAccount.Id),
            CancellationToken.None);
        var activateResult = await activateHandler.Handle(
            new ActivateAccountCommand(inactiveAccount.Id),
            CancellationToken.None);

        deactivateResult.IsFailure.Should().BeTrue();
        deactivateResult.Error.Code.Should().Be("Account.ConcurrencyConflict");
        activateResult.IsFailure.Should().BeTrue();
        activateResult.Error.Code.Should().Be("Account.ConcurrencyConflict");

        collector.LongMeasurements.Count(m =>
            m.InstrumentName == LedgerMetrics.ConcurrencyConflictsCountMetricName
            && m.HasTag("operation", "account_lifecycle")).Should().Be(2);
    }

    private static bool ActivityHasTag(Activity activity, string key, string expectedValue) =>
        string.Equals(activity.GetTagItem(key)?.ToString(), expectedValue, StringComparison.Ordinal);

    private static Account CloneAccountWithBalance(Account template, decimal balance)
    {
        var clone = Account.Create(template.UserId, template.AccountNumber, template.Currency);
        var idProperty = typeof(Account).BaseType!.GetProperty(nameof(Account.Id))!;
        idProperty.SetValue(clone, template.Id);
        if (balance > 0m)
        {
            clone.Credit(balance);
        }

        return clone;
    }

    private sealed class TelemetryCollector : IDisposable
    {
        private readonly MeterListener _meterListener;
        private readonly ActivityListener _activityListener;

        public ConcurrentQueue<RecordedMeasurement<long>> LongMeasurements { get; } = new();

        public ConcurrentQueue<RecordedMeasurement<double>> DoubleMeasurements { get; } = new();

        public ConcurrentQueue<Activity> Activities { get; } = new();

        public TelemetryCollector()
        {
            _meterListener = new MeterListener
            {
                InstrumentPublished = (instrument, listener) =>
                {
                    if (instrument.Meter.Name == LedgerMetrics.MeterName)
                    {
                        listener.EnableMeasurementEvents(instrument);
                    }
                }
            };

            _meterListener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) =>
            {
                LongMeasurements.Enqueue(new RecordedMeasurement<long>(
                    instrument.Name,
                    instrument.Unit,
                    measurement,
                    ToTagDictionary(tags)));
            });

            _meterListener.SetMeasurementEventCallback<double>((instrument, measurement, tags, _) =>
            {
                DoubleMeasurements.Enqueue(new RecordedMeasurement<double>(
                    instrument.Name,
                    instrument.Unit,
                    measurement,
                    ToTagDictionary(tags)));
            });

            _meterListener.Start();

            _activityListener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == LedgerMetrics.ActivitySourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity => Activities.Enqueue(activity)
            };

            ActivitySource.AddActivityListener(_activityListener);
        }

        public void Dispose()
        {
            _meterListener.Dispose();
            _activityListener.Dispose();
        }

        private static IReadOnlyDictionary<string, string?> ToTagDictionary(ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var dict = new Dictionary<string, string?>(tags.Length, StringComparer.Ordinal);
            foreach (var tag in tags)
            {
                dict[tag.Key] = tag.Value?.ToString();
            }

            return dict;
        }
    }

    private sealed record RecordedMeasurement<T>(
        string InstrumentName,
        string? Unit,
        T Value,
        IReadOnlyDictionary<string, string?> Tags)
    {
        public bool HasTag(string key, string expectedValue) =>
            Tags.TryGetValue(key, out var actual)
            && string.Equals(actual, expectedValue, StringComparison.Ordinal);
    }
}
