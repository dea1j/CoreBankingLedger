using CoreBankingLedger.Application.Common.Interfaces;
using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;
using CoreBankingLedger.Domain.Interfaces;
using CoreBankingLedger.Domain.Services;
using CoreBankingLedger.Infrastructure;
using CoreBankingLedger.Infrastructure.Persistence;
using CoreBankingLedger.Infrastructure.Persistence.Idempotency;
using CoreBankingLedger.Infrastructure.Persistence.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CoreBankingLedger.Integration.Tests.Persistence;

public class UnitOfWorkAndDiTests
{
    private const string PlaceholderConnectionString = "Host=example.invalid;Database=core_banking_di_test";

    private static DbContextOptions<BankingDbContext> CreateInMemoryOptions(
        string testName,
        params IInterceptor[] interceptors)
    {
        var builder = new DbContextOptionsBuilder<BankingDbContext>()
            .UseInMemoryDatabase($"{testName}_{Guid.NewGuid():N}")
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning));

        if (interceptors.Length > 0)
        {
            builder.AddInterceptors(interceptors);
        }

        return builder.Options;
    }

    #region Constructor & Exception Tests

    [Fact]
    public void UnitOfWork_WhenDbContextIsNull_ShouldThrowArgumentNullException()
    {
        var act = () => new UnitOfWork(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void DuplicateResourceException_ShouldExposeMessageConstraintNameAndInnerException()
    {
        var inner = new InvalidOperationException("inner");

        var minimal = new DuplicateResourceException("Duplicate detected.");
        minimal.Message.Should().Be("Duplicate detected.");
        minimal.ConstraintName.Should().BeNull();
        minimal.InnerException.Should().BeNull();

        var detailed = new DuplicateResourceException("Duplicate reference.", "IX_Transactions_Reference", inner);
        detailed.Message.Should().Be("Duplicate reference.");
        detailed.ConstraintName.Should().Be("IX_Transactions_Reference");
        detailed.InnerException.Should().BeSameAs(inner);
    }

    #endregion

    #region SaveChangesAsync Tests

    [Fact]
    public async Task SaveChangesAsync_ShouldPersistEntitiesAndReturnAffectedCount()
    {
        var options = CreateInMemoryOptions(nameof(SaveChangesAsync_ShouldPersistEntitiesAndReturnAffectedCount));
        var account = Account.Create(Guid.NewGuid(), "ACC-UOW-001", Currency.USD);

        await using (var writeContext = new BankingDbContext(options))
        await using (var unitOfWork = new UnitOfWork(writeContext))
        {
            var accountRepo = new AccountRepository(writeContext);
            accountRepo.Add(account);

            var affected = await unitOfWork.SaveChangesAsync();
            affected.Should().Be(1);
        }

        await using var readContext = new BankingDbContext(options);
        var persisted = await readContext.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == account.Id);
        persisted.Should().NotBeNull();
        persisted!.AccountNumber.Should().Be("ACC-UOW-001");
    }

    [Fact]
    public async Task SaveChangesAsync_WhenPostgresUniqueViolationOccurs_ShouldTranslateToDuplicateResourceException()
    {
        var pgException = new PostgresException(
            messageText: "duplicate key value violates unique constraint \"IX_Transactions_Reference\"",
            severity: "ERROR",
            invariantSeverity: "ERROR",
            sqlState: PostgresErrorCodes.UniqueViolation,
            constraintName: "IX_Transactions_Reference");

        var dbUpdateException = new DbUpdateException("Simulated unique constraint violation.", pgException);
        var options = CreateInMemoryOptions(
            nameof(SaveChangesAsync_WhenPostgresUniqueViolationOccurs_ShouldTranslateToDuplicateResourceException),
            new ThrowOnSaveInterceptor(dbUpdateException));

        await using var context = new BankingDbContext(options);
        await using var unitOfWork = new UnitOfWork(context);
        context.Accounts.Add(Account.Create(Guid.NewGuid(), "ACC-DUP-001", Currency.USD));

        var act = async () => await unitOfWork.SaveChangesAsync();

        var assertion = await act.Should().ThrowAsync<DuplicateResourceException>();
        assertion.Which.ConstraintName.Should().Be("IX_Transactions_Reference");
        assertion.Which.Message.Should().Contain("IX_Transactions_Reference");
        assertion.Which.InnerException.Should().BeSameAs(dbUpdateException);
        assertion.Which.InnerException!.InnerException.Should().BeSameAs(pgException);
    }

    [Fact]
    public async Task SaveChangesAsync_WhenPostgresUniqueViolationHasNoConstraintName_ShouldTranslateWithGenericMessage()
    {
        var pgException = new PostgresException(
            messageText: "duplicate key value violates unique constraint",
            severity: "ERROR",
            invariantSeverity: "ERROR",
            sqlState: PostgresErrorCodes.UniqueViolation);

        var dbUpdateException = new DbUpdateException("Simulated unnamed unique constraint violation.", pgException);
        var options = CreateInMemoryOptions(
            nameof(SaveChangesAsync_WhenPostgresUniqueViolationHasNoConstraintName_ShouldTranslateWithGenericMessage),
            new ThrowOnSaveInterceptor(dbUpdateException));

        await using var context = new BankingDbContext(options);
        await using var unitOfWork = new UnitOfWork(context);
        context.Accounts.Add(Account.Create(Guid.NewGuid(), "ACC-DUP-002", Currency.EUR));

        var act = async () => await unitOfWork.SaveChangesAsync();

        var assertion = await act.Should().ThrowAsync<DuplicateResourceException>();
        assertion.Which.ConstraintName.Should().BeNull();
        assertion.Which.Message.Should().NotBeNullOrWhiteSpace();
        assertion.Which.InnerException.Should().BeSameAs(dbUpdateException);
    }

    [Fact]
    public async Task SaveChangesAsync_WhenNonUniquePostgresErrorOccurs_ShouldRethrowDbUpdateException()
    {
        var pgException = new PostgresException(
            messageText: "insert or update on table violates foreign key constraint",
            severity: "ERROR",
            invariantSeverity: "ERROR",
            sqlState: PostgresErrorCodes.ForeignKeyViolation,
            constraintName: "FK_LedgerEntries_Accounts_AccountId");

        var dbUpdateException = new DbUpdateException("Simulated foreign key violation.", pgException);
        var options = CreateInMemoryOptions(
            nameof(SaveChangesAsync_WhenNonUniquePostgresErrorOccurs_ShouldRethrowDbUpdateException),
            new ThrowOnSaveInterceptor(dbUpdateException));

        await using var context = new BankingDbContext(options);
        await using var unitOfWork = new UnitOfWork(context);
        context.Accounts.Add(Account.Create(Guid.NewGuid(), "ACC-FK-001", Currency.USD));

        var act = async () => await unitOfWork.SaveChangesAsync();

        var assertion = await act.Should().ThrowAsync<DbUpdateException>();
        assertion.Which.Should().BeSameAs(dbUpdateException);
    }

    [Fact]
    public async Task SaveChangesAsync_WhenConcurrencyConflictOccurs_ShouldPreserveConcurrencyExceptionTranslation()
    {
        var options = CreateInMemoryOptions(nameof(SaveChangesAsync_WhenConcurrencyConflictOccurs_ShouldPreserveConcurrencyExceptionTranslation));
        var account = Account.Create(Guid.NewGuid(), "ACC-UOW-CONC-001", Currency.USD);
        account.Credit(400m);

        await using (var seedContext = new BankingDbContext(options))
        {
            seedContext.Accounts.Add(account);
            await seedContext.SaveChangesAsync();
        }

        await using var staleContext = new BankingDbContext(options);
        await using var unitOfWork = new UnitOfWork(staleContext);

        var loaded = await staleContext.Accounts.SingleAsync(a => a.Id == account.Id);
        loaded.Debit(50m);
        staleContext.Entry(loaded).Property(a => a.Version).OriginalValue = loaded.Version + 1u;

        var act = async () => await unitOfWork.SaveChangesAsync();

        var assertion = await act.Should().ThrowAsync<ConcurrencyException>();
        assertion.Which.EntityId.Should().Be(account.Id);
        assertion.Which.InnerException.Should().BeOfType<DbUpdateConcurrencyException>();
    }

    #endregion

    #region Explicit Transaction Lifecycle Tests

    [Fact]
    public async Task TransactionLifecycle_BeginCommitAndRestart_ShouldSucceed()
    {
        var options = CreateInMemoryOptions(nameof(TransactionLifecycle_BeginCommitAndRestart_ShouldSucceed));
        var account = Account.Create(Guid.NewGuid(), "ACC-TX-001", Currency.USD);

        await using (var context = new BankingDbContext(options))
        await using (var unitOfWork = new UnitOfWork(context))
        {
            await unitOfWork.BeginTransactionAsync();
            context.Accounts.Add(account);
            await unitOfWork.SaveChangesAsync();
            await unitOfWork.CommitTransactionAsync();

            // Active transaction reference should be cleared after commit, allowing a new transaction.
            await unitOfWork.BeginTransactionAsync();
            await unitOfWork.RollbackTransactionAsync();
        }

        await using var verifyContext = new BankingDbContext(options);
        var persisted = await verifyContext.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == account.Id);
        persisted.Should().NotBeNull();
    }

    [Fact]
    public async Task BeginTransactionAsync_WhenTransactionAlreadyActive_ShouldThrowInvalidOperationException()
    {
        var options = CreateInMemoryOptions(nameof(BeginTransactionAsync_WhenTransactionAlreadyActive_ShouldThrowInvalidOperationException));
        await using var context = new BankingDbContext(options);
        await using var unitOfWork = new UnitOfWork(context);

        await unitOfWork.BeginTransactionAsync();

        var secondBegin = async () => await unitOfWork.BeginTransactionAsync();
        await secondBegin.Should().ThrowAsync<InvalidOperationException>();

        // Original transaction remains cleanable via rollback.
        await unitOfWork.RollbackTransactionAsync();
        await unitOfWork.BeginTransactionAsync();
        await unitOfWork.CommitTransactionAsync();
    }

    [Fact]
    public async Task CommitTransactionAsync_WhenNoActiveTransaction_ShouldThrowInvalidOperationException()
    {
        var options = CreateInMemoryOptions(nameof(CommitTransactionAsync_WhenNoActiveTransaction_ShouldThrowInvalidOperationException));
        await using var context = new BankingDbContext(options);
        await using var unitOfWork = new UnitOfWork(context);

        var act = async () => await unitOfWork.CommitTransactionAsync();

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task RollbackTransactionAsync_WhenNoActiveTransaction_ShouldBeSafeNoOp()
    {
        var options = CreateInMemoryOptions(nameof(RollbackTransactionAsync_WhenNoActiveTransaction_ShouldBeSafeNoOp));
        await using var context = new BankingDbContext(options);
        await using var unitOfWork = new UnitOfWork(context);

        var act = async () => await unitOfWork.RollbackTransactionAsync();

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task RollbackTransactionAsync_ShouldClearActiveTransaction()
    {
        var options = CreateInMemoryOptions(nameof(RollbackTransactionAsync_ShouldClearActiveTransaction));
        await using var context = new BankingDbContext(options);
        await using var unitOfWork = new UnitOfWork(context);

        await unitOfWork.BeginTransactionAsync();
        await unitOfWork.RollbackTransactionAsync();

        var commitAfterRollback = async () => await unitOfWork.CommitTransactionAsync();
        await commitAfterRollback.Should().ThrowAsync<InvalidOperationException>();

        // Starting another transaction should succeed cleanly.
        await unitOfWork.BeginTransactionAsync();
        await unitOfWork.CommitTransactionAsync();
    }

    [Fact]
    public async Task DisposeAndDisposeAsync_WhenUncommittedTransactionExists_ShouldCleanUpIdempotently()
    {
        var options = CreateInMemoryOptions(nameof(DisposeAndDisposeAsync_WhenUncommittedTransactionExists_ShouldCleanUpIdempotently));

        await using (var context1 = new BankingDbContext(options))
        {
            var uow1 = new UnitOfWork(context1);
            await uow1.BeginTransactionAsync();

            var actAsync = async () =>
            {
                await uow1.DisposeAsync();
                await uow1.DisposeAsync();
            };

            await actAsync.Should().NotThrowAsync();
        }

        await using (var context2 = new BankingDbContext(options))
        {
            var uow2 = new UnitOfWork(context2);
            await uow2.BeginTransactionAsync();

            var actSync = () =>
            {
                uow2.Dispose();
                uow2.Dispose();
            };

            actSync.Should().NotThrow();
        }
    }

    #endregion

    #region ExecuteInTransactionAsync Tests

    [Fact]
    public async Task ExecuteInTransactionAsync_WhenOperationIsNull_ShouldThrowArgumentNullException()
    {
        var options = CreateInMemoryOptions(nameof(ExecuteInTransactionAsync_WhenOperationIsNull_ShouldThrowArgumentNullException));
        await using var context = new BankingDbContext(options);
        await using var unitOfWork = new UnitOfWork(context);

        var actVoid = async () => await unitOfWork.ExecuteInTransactionAsync((Func<CancellationToken, Task>)null!);
        var actGeneric = async () => await unitOfWork.ExecuteInTransactionAsync((Func<CancellationToken, Task<int>>)null!);

        await actVoid.Should().ThrowAsync<ArgumentNullException>();
        await actGeneric.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task ExecuteInTransactionAsync_WhenTransactionAlreadyActive_ShouldThrowWithoutClearingOuterTransaction()
    {
        var options = CreateInMemoryOptions(nameof(ExecuteInTransactionAsync_WhenTransactionAlreadyActive_ShouldThrowWithoutClearingOuterTransaction));
        await using var context = new BankingDbContext(options);
        await using var unitOfWork = new UnitOfWork(context);

        await unitOfWork.BeginTransactionAsync();

        var act = async () => await unitOfWork.ExecuteInTransactionAsync(_ => Task.FromResult(42));
        await act.Should().ThrowAsync<InvalidOperationException>();

        // Outer transaction must still be active and committable.
        var commitOuter = async () => await unitOfWork.CommitTransactionAsync();
        await commitOuter.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ExecuteInTransactionAsync_VoidOverload_OnSuccess_ShouldCommitAndLeaveNoActiveTransaction()
    {
        var options = CreateInMemoryOptions(nameof(ExecuteInTransactionAsync_VoidOverload_OnSuccess_ShouldCommitAndLeaveNoActiveTransaction));
        var account = Account.Create(Guid.NewGuid(), "ACC-EXEC-VOID-001", Currency.USD);

        await using (var context = new BankingDbContext(options))
        await using (var unitOfWork = new UnitOfWork(context))
        {
            await unitOfWork.ExecuteInTransactionAsync(async ct =>
            {
                context.Accounts.Add(account);
                await unitOfWork.SaveChangesAsync(ct);
            });

            // Verify no dangling transaction remains.
            await unitOfWork.BeginTransactionAsync();
            await unitOfWork.RollbackTransactionAsync();
        }

        await using var verifyContext = new BankingDbContext(options);
        var persisted = await verifyContext.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == account.Id);
        persisted.Should().NotBeNull();
    }

    [Fact]
    public async Task ExecuteInTransactionAsync_GenericOverload_OnSuccess_ShouldCommitReturnResultAndLeaveNoActiveTransaction()
    {
        var options = CreateInMemoryOptions(nameof(ExecuteInTransactionAsync_GenericOverload_OnSuccess_ShouldCommitReturnResultAndLeaveNoActiveTransaction));
        var account = Account.Create(Guid.NewGuid(), "ACC-EXEC-RES-001", Currency.GBP);

        Guid returnedId;
        await using (var context = new BankingDbContext(options))
        await using (var unitOfWork = new UnitOfWork(context))
        {
            returnedId = await unitOfWork.ExecuteInTransactionAsync(async ct =>
            {
                context.Accounts.Add(account);
                await unitOfWork.SaveChangesAsync(ct);
                return account.Id;
            });

            // Verify no dangling transaction remains.
            await unitOfWork.BeginTransactionAsync();
            await unitOfWork.RollbackTransactionAsync();
        }

        returnedId.Should().Be(account.Id);

        await using var verifyContext = new BankingDbContext(options);
        var persisted = await verifyContext.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == account.Id);
        persisted.Should().NotBeNull();
    }

    [Fact]
    public async Task ExecuteInTransactionAsync_VoidOverload_OnException_ShouldRollbackRethrowAndLeaveNoDanglingTransaction()
    {
        var options = CreateInMemoryOptions(nameof(ExecuteInTransactionAsync_VoidOverload_OnException_ShouldRollbackRethrowAndLeaveNoDanglingTransaction));
        await using var context = new BankingDbContext(options);
        await using var unitOfWork = new UnitOfWork(context);

        var expectedException = new InvalidOperationException("Simulated failure during void operation.");

        var act = async () => await unitOfWork.ExecuteInTransactionAsync(_ => Task.FromException(expectedException));

        var assertion = await act.Should().ThrowAsync<InvalidOperationException>();
        assertion.Which.Should().BeSameAs(expectedException);

        // No dangling transaction should remain.
        var commitAct = async () => await unitOfWork.CommitTransactionAsync();
        await commitAct.Should().ThrowAsync<InvalidOperationException>();

        await unitOfWork.BeginTransactionAsync();
        await unitOfWork.RollbackTransactionAsync();
    }

    [Fact]
    public async Task ExecuteInTransactionAsync_GenericOverload_OnException_ShouldRollbackRethrowAndLeaveNoDanglingTransaction()
    {
        var options = CreateInMemoryOptions(nameof(ExecuteInTransactionAsync_GenericOverload_OnException_ShouldRollbackRethrowAndLeaveNoDanglingTransaction));
        await using var context = new BankingDbContext(options);
        await using var unitOfWork = new UnitOfWork(context);

        var expectedException = new InvalidOperationException("Simulated failure during generic operation.");

        var act = async () => await unitOfWork.ExecuteInTransactionAsync<int>(_ => Task.FromException<int>(expectedException));

        var assertion = await act.Should().ThrowAsync<InvalidOperationException>();
        assertion.Which.Should().BeSameAs(expectedException);

        // No dangling transaction should remain.
        var commitAct = async () => await unitOfWork.CommitTransactionAsync();
        await commitAct.Should().ThrowAsync<InvalidOperationException>();

        await unitOfWork.BeginTransactionAsync();
        await unitOfWork.RollbackTransactionAsync();
    }

    [Fact]
    public async Task ExecuteInTransactionAsync_WhenRolledBackAfterConcurrencyException_ShouldClearChangeTrackerForFreshRetry()
    {
        var sourceAccount = Account.Create(Guid.NewGuid(), "ACC-RETRY-SRC-001", Currency.USD);
        sourceAccount.Credit(500.00m);
        var destinationAccount = Account.Create(Guid.NewGuid(), "ACC-RETRY-DST-001", Currency.USD);
        destinationAccount.Credit(100.00m);

        var dbName = $"{nameof(ExecuteInTransactionAsync_WhenRolledBackAfterConcurrencyException_ShouldClearChangeTrackerForFreshRetry)}_{Guid.NewGuid():N}";
        var plainOptions = new DbContextOptionsBuilder<BankingDbContext>()
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        await using (var seedContext = new BankingDbContext(plainOptions))
        {
            seedContext.Accounts.AddRange(sourceAccount, destinationAccount);
            await seedContext.SaveChangesAsync();
        }

        // Fail the first SaveChangesAsync with DbUpdateConcurrencyException before InMemory writes any rows,
        // faithfully modeling an atomic database rollback on PostgreSQL xmin mismatch.
        var failFirstSave = new ThrowOnceOnSaveInterceptor(
            () => new DbUpdateConcurrencyException("Simulated optimistic concurrency conflict on attempt 1."));
        var retryOptions = new DbContextOptionsBuilder<BankingDbContext>()
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .AddInterceptors(failFirstSave)
            .Options;

        Guid failedTxId = Guid.Empty;
        Guid retryTxId;

        await using (var context = new BankingDbContext(retryOptions))
        await using (var unitOfWork = new UnitOfWork(context))
        {
            var accountRepo = new AccountRepository(context);
            var transactionRepo = new TransactionRepository(context);

            // Attempt 1: load accounts, mutate balances, add uncommitted transaction, and fail with concurrency conflict.
            var firstAttempt = async () => await unitOfWork.ExecuteInTransactionAsync(async ct =>
            {
                var accounts = await accountRepo.GetByIdsOrderedAsync([sourceAccount.Id, destinationAccount.Id], ct);
                var loadedSource = accounts.Single(a => a.Id == sourceAccount.Id);
                var loadedDest = accounts.Single(a => a.Id == destinationAccount.Id);

                var failedTx = LedgerPostingService.PostTransfer(
                    "TXN-RETRY-CLEAR-001",
                    loadedSource,
                    loadedDest,
                    75.00m);
                failedTxId = failedTx.Id;

                transactionRepo.Add(failedTx);
                foreach (var account in accounts)
                {
                    accountRepo.Update(account);
                }

                // Simulate a concurrent writer modifying the source account in the database.
                await using (var concurrentContext = new BankingDbContext(plainOptions))
                {
                    var concurrentSource = await concurrentContext.Accounts.SingleAsync(a => a.Id == sourceAccount.Id, ct);
                    concurrentSource.Credit(250.00m);
                    await concurrentContext.SaveChangesAsync(ct);
                }

                await unitOfWork.SaveChangesAsync(ct);
                return failedTx.Id;
            });

            await firstAttempt.Should().ThrowAsync<ConcurrencyException>();

            // Rollback must have purged all stale/mutated Accounts and uncommitted Transaction/LedgerEntries.
            context.ChangeTracker.Entries().Should().BeEmpty();

            // Attempt 2 on the same DbContext/UnitOfWork must reload fresh state from the database
            // and must NOT persist the discarded transaction from attempt 1.
            retryTxId = await unitOfWork.ExecuteInTransactionAsync(async ct =>
            {
                var accounts = await accountRepo.GetByIdsOrderedAsync([sourceAccount.Id, destinationAccount.Id], ct);
                var freshSource = accounts.Single(a => a.Id == sourceAccount.Id);
                var freshDest = accounts.Single(a => a.Id == destinationAccount.Id);

                freshSource.CurrentBalance.Should().Be(750.00m);
                freshDest.CurrentBalance.Should().Be(100.00m);

                var retryTx = LedgerPostingService.PostTransfer(
                    "TXN-RETRY-CLEAR-001",
                    freshSource,
                    freshDest,
                    75.00m);

                transactionRepo.Add(retryTx);
                foreach (var account in accounts)
                {
                    accountRepo.Update(account);
                }

                await unitOfWork.SaveChangesAsync(ct);
                return retryTx.Id;
            });

            retryTxId.Should().NotBeEmpty();
            retryTxId.Should().NotBe(failedTxId);
        }

        await using var verifyContext = new BankingDbContext(plainOptions);
        var persistedTransactions = await verifyContext.Transactions
            .AsNoTracking()
            .Include(t => t.LedgerEntries)
            .Where(t => t.Reference == "TXN-RETRY-CLEAR-001")
            .ToListAsync();

        persistedTransactions.Should().ContainSingle();
        persistedTransactions[0].Id.Should().Be(retryTxId);
        persistedTransactions[0].LedgerEntries.Should().HaveCount(2);
        persistedTransactions[0].LedgerEntries.Sum(e => e.Amount).Should().Be(0m);

        var finalSource = await verifyContext.Accounts.AsNoTracking().SingleAsync(a => a.Id == sourceAccount.Id);
        var finalDest = await verifyContext.Accounts.AsNoTracking().SingleAsync(a => a.Id == destinationAccount.Id);
        finalSource.CurrentBalance.Should().Be(675.00m);
        finalDest.CurrentBalance.Should().Be(175.00m);
    }

    #endregion

    #region DependencyInjection Tests

    [Fact]
    public void AddInfrastructure_WhenServicesIsNull_ShouldThrowArgumentNullException()
    {
        IServiceCollection services = null!;
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = PlaceholderConnectionString
            })
            .Build();

        var actWithString = () => services.AddInfrastructure(PlaceholderConnectionString);
        var actWithConfig = () => services.AddInfrastructure(config);

        actWithString.Should().Throw<ArgumentNullException>();
        actWithConfig.Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AddInfrastructure_WhenConnectionStringIsBlank_ShouldThrowArgumentException(string? invalidConnectionString)
    {
        var services = new ServiceCollection();

        var act = () => services.AddInfrastructure(invalidConnectionString!);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void AddInfrastructure_WithConfiguration_WhenConfigurationIsNull_ShouldThrowArgumentNullException()
    {
        var services = new ServiceCollection();

        var act = () => services.AddInfrastructure((IConfiguration)null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AddInfrastructure_WithConfiguration_WhenDefaultConnectionIsMissingOrBlank_ShouldThrowInvalidOperationException(
        string? configuredValue)
    {
        var services = new ServiceCollection();
        var values = new Dictionary<string, string?>();
        if (configuredValue is not null)
        {
            values["ConnectionStrings:DefaultConnection"] = configuredValue;
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        var act = () => services.AddInfrastructure(configuration);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*DefaultConnection*");
    }

    [Fact]
    public void AddInfrastructure_WithConnectionString_ShouldRegisterAndResolveScopedPersistenceServices()
    {
        var services = new ServiceCollection();

        var returned = services.AddInfrastructure(PlaceholderConnectionString);
        returned.Should().BeSameAs(services);

        services.Should().ContainSingle(d =>
            d.ServiceType == typeof(IAccountRepository)
            && d.ImplementationType == typeof(AccountRepository)
            && d.Lifetime == ServiceLifetime.Scoped);

        services.Should().ContainSingle(d =>
            d.ServiceType == typeof(ITransactionRepository)
            && d.ImplementationType == typeof(TransactionRepository)
            && d.Lifetime == ServiceLifetime.Scoped);

        services.Should().ContainSingle(d =>
            d.ServiceType == typeof(ILedgerEntryRepository)
            && d.ImplementationType == typeof(LedgerEntryRepository)
            && d.Lifetime == ServiceLifetime.Scoped);

        services.Should().ContainSingle(d =>
            d.ServiceType == typeof(IUnitOfWork)
            && d.ImplementationType == typeof(UnitOfWork)
            && d.Lifetime == ServiceLifetime.Scoped);

        services.Should().ContainSingle(d =>
            d.ServiceType == typeof(IIdempotencyStore)
            && d.ImplementationType == typeof(IdempotencyStore)
            && d.Lifetime == ServiceLifetime.Scoped);

        services.Should().ContainSingle(d =>
            d.ServiceType == typeof(BankingDbContext)
            && d.Lifetime == ServiceLifetime.Scoped);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        BankingDbContext dbContextScope1;
        IUnitOfWork uowScope1;

        using (var scope1 = provider.CreateScope())
        {
            var sp = scope1.ServiceProvider;
            dbContextScope1 = sp.GetRequiredService<BankingDbContext>();
            uowScope1 = sp.GetRequiredService<IUnitOfWork>();
            var accountRepo = sp.GetRequiredService<IAccountRepository>();
            var transactionRepo = sp.GetRequiredService<ITransactionRepository>();
            var ledgerEntryRepo = sp.GetRequiredService<ILedgerEntryRepository>();
            var idempotencyStore = sp.GetRequiredService<IIdempotencyStore>();

            dbContextScope1.Database.ProviderName.Should().Be("Npgsql.EntityFrameworkCore.PostgreSQL");
            var options = sp.GetRequiredService<DbContextOptions<BankingDbContext>>();
            var relationalExtension = RelationalOptionsExtension.Extract(options);
            relationalExtension.MigrationsAssembly.Should().Be(typeof(BankingDbContext).Assembly.FullName);

            accountRepo.Should().BeOfType<AccountRepository>();
            transactionRepo.Should().BeOfType<TransactionRepository>();
            ledgerEntryRepo.Should().BeOfType<LedgerEntryRepository>();
            uowScope1.Should().BeOfType<UnitOfWork>();
            idempotencyStore.Should().BeOfType<IdempotencyStore>();

            // Same scope returns same instances.
            sp.GetRequiredService<IUnitOfWork>().Should().BeSameAs(uowScope1);
            sp.GetRequiredService<BankingDbContext>().Should().BeSameAs(dbContextScope1);
        }

        using (var scope2 = provider.CreateScope())
        {
            var sp = scope2.ServiceProvider;
            sp.GetRequiredService<BankingDbContext>().Should().NotBeSameAs(dbContextScope1);
            sp.GetRequiredService<IUnitOfWork>().Should().NotBeSameAs(uowScope1);
        }
    }

    [Fact]
    public void AddInfrastructure_WithConfiguration_ShouldRegisterAndResolveServices()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = PlaceholderConnectionString
            })
            .Build();

        var services = new ServiceCollection();
        services.AddInfrastructure(configuration);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;

        sp.GetRequiredService<BankingDbContext>().Should().NotBeNull();
        sp.GetRequiredService<IAccountRepository>().Should().BeOfType<AccountRepository>();
        sp.GetRequiredService<ITransactionRepository>().Should().BeOfType<TransactionRepository>();
        sp.GetRequiredService<ILedgerEntryRepository>().Should().BeOfType<LedgerEntryRepository>();
        sp.GetRequiredService<IUnitOfWork>().Should().BeOfType<UnitOfWork>();
        sp.GetRequiredService<IIdempotencyStore>().Should().BeOfType<IdempotencyStore>();
    }

    #endregion

    private sealed class ThrowOnSaveInterceptor : SaveChangesInterceptor
    {
        private readonly Exception _exception;

        public ThrowOnSaveInterceptor(Exception exception)
        {
            _exception = exception;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            throw _exception;
        }
    }

    private sealed class ThrowOnceOnSaveInterceptor : SaveChangesInterceptor
    {
        private readonly Func<Exception> _exceptionFactory;
        private bool _hasThrown;

        public ThrowOnceOnSaveInterceptor(Func<Exception> exceptionFactory)
        {
            _exceptionFactory = exceptionFactory;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!_hasThrown)
            {
                _hasThrown = true;
                throw _exceptionFactory();
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
