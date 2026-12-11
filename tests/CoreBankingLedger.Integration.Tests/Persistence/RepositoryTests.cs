using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Services;
using CoreBankingLedger.Infrastructure.Persistence;
using CoreBankingLedger.Infrastructure.Persistence.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace CoreBankingLedger.Integration.Tests.Persistence;

public class RepositoryTests
{
    private static DbContextOptions<BankingDbContext> CreateOptions(string testName)
    {
        return new DbContextOptionsBuilder<BankingDbContext>()
            .UseInMemoryDatabase($"{testName}_{Guid.NewGuid():N}")
            .Options;
    }

    #region Constructor Null Guards

    [Fact]
    public void Repositories_WhenDbContextIsNull_ShouldThrowArgumentNullException()
    {
        var actAccount = () => new AccountRepository(null!);
        var actTransaction = () => new TransactionRepository(null!);
        var actLedgerEntry = () => new LedgerEntryRepository(null!);

        actAccount.Should().Throw<ArgumentNullException>();
        actTransaction.Should().Throw<ArgumentNullException>();
        actLedgerEntry.Should().Throw<ArgumentNullException>();
    }

    #endregion

    #region AccountRepository Tests

    [Fact]
    public async Task AccountRepository_AddAndGetByIdAsync_ShouldPersistAndReturnTrackedAccount()
    {
        var options = CreateOptions(nameof(AccountRepository_AddAndGetByIdAsync_ShouldPersistAndReturnTrackedAccount));
        var account = Account.Create(Guid.NewGuid(), "ACC-REPO-001", Currency.USD);

        await using (var writeContext = new BankingDbContext(options))
        {
            var repo = new AccountRepository(writeContext);
            repo.Add(account);
            await writeContext.SaveChangesAsync();
        }

        await using var readContext = new BankingDbContext(options);
        var readRepo = new AccountRepository(readContext);

        var loaded = await readRepo.GetByIdAsync(account.Id);
        var missing = await readRepo.GetByIdAsync(Guid.NewGuid());

        loaded.Should().NotBeNull();
        loaded!.Id.Should().Be(account.Id);
        loaded.AccountNumber.Should().Be("ACC-REPO-001");
        loaded.Currency.Should().Be(Currency.USD);
        readContext.ChangeTracker.Entries<Account>()
            .Should().ContainSingle(e => e.Entity.Id == account.Id && e.State == EntityState.Unchanged);
        missing.Should().BeNull();
    }

    [Fact]
    public void AccountRepository_AddAndUpdate_WhenAccountIsNull_ShouldThrowArgumentNullException()
    {
        var options = CreateOptions(nameof(AccountRepository_AddAndUpdate_WhenAccountIsNull_ShouldThrowArgumentNullException));
        using var context = new BankingDbContext(options);
        var repo = new AccountRepository(context);

        var actAdd = () => repo.Add(null!);
        var actUpdate = () => repo.Update(null!);

        actAdd.Should().Throw<ArgumentNullException>();
        actUpdate.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task AccountRepository_GetByAccountNumberAsync_ShouldReturnTrackedAccountOrNull()
    {
        var options = CreateOptions(nameof(AccountRepository_GetByAccountNumberAsync_ShouldReturnTrackedAccountOrNull));
        var account = Account.Create(Guid.NewGuid(), "ACC-REPO-002", Currency.EUR);

        await using (var seedContext = new BankingDbContext(options))
        {
            seedContext.Accounts.Add(account);
            await seedContext.SaveChangesAsync();
        }

        await using var readContext = new BankingDbContext(options);
        var repo = new AccountRepository(readContext);

        var loaded = await repo.GetByAccountNumberAsync("ACC-REPO-002");
        var missing = await repo.GetByAccountNumberAsync("ACC-UNKNOWN");

        loaded.Should().NotBeNull();
        loaded!.Id.Should().Be(account.Id);
        readContext.ChangeTracker.Entries<Account>()
            .Should().ContainSingle(e => e.Entity.Id == account.Id && e.State == EntityState.Unchanged);
        missing.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AccountRepository_GetByAccountNumberAsync_WhenInvalid_ShouldThrowArgumentException(string? invalidAccountNumber)
    {
        var options = CreateOptions(nameof(AccountRepository_GetByAccountNumberAsync_WhenInvalid_ShouldThrowArgumentException));
        await using var context = new BankingDbContext(options);
        var repo = new AccountRepository(context);

        var act = async () => await repo.GetByAccountNumberAsync(invalidAccountNumber!);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task AccountRepository_GetByUserIdAsync_ShouldReturnOrderedUntrackedAccounts()
    {
        var options = CreateOptions(nameof(AccountRepository_GetByUserIdAsync_ShouldReturnOrderedUntrackedAccounts));
        var userId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();

        var first = Account.Create(userId, "ACC-USER-001", Currency.USD);
        var second = Account.Create(userId, "ACC-USER-002", Currency.EUR);
        var third = Account.Create(userId, "ACC-USER-003", Currency.GBP);
        var otherAccount = Account.Create(otherUserId, "ACC-OTHER-001", Currency.USD);

        var baseTime = new DateTime(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc);

        await using (var seedContext = new BankingDbContext(options))
        {
            seedContext.Accounts.AddRange(third, first, second, otherAccount);
            seedContext.Entry(first).Property(a => a.CreatedAtUtc).CurrentValue = baseTime;
            seedContext.Entry(second).Property(a => a.CreatedAtUtc).CurrentValue = baseTime;
            seedContext.Entry(third).Property(a => a.CreatedAtUtc).CurrentValue = baseTime.AddMinutes(5);
            await seedContext.SaveChangesAsync();
        }

        await using var readContext = new BankingDbContext(options);
        var repo = new AccountRepository(readContext);

        var result = await repo.GetByUserIdAsync(userId);
        var emptyResult = await repo.GetByUserIdAsync(Guid.NewGuid());

        var expectedOrder = new[] { first, second }
            .OrderBy(a => a.Id)
            .Append(third)
            .Select(a => a.Id)
            .ToList();

        result.Select(a => a.Id).Should().Equal(expectedOrder);
        readContext.ChangeTracker.Entries().Should().BeEmpty();
        emptyResult.Should().BeEmpty();
    }

    [Fact]
    public async Task AccountRepository_ExistsByAccountNumberAsync_ShouldReturnExpectedResultWithoutTracking()
    {
        var options = CreateOptions(nameof(AccountRepository_ExistsByAccountNumberAsync_ShouldReturnExpectedResultWithoutTracking));
        var account = Account.Create(Guid.NewGuid(), "ACC-EXISTS-001", Currency.USD);

        await using (var seedContext = new BankingDbContext(options))
        {
            seedContext.Accounts.Add(account);
            await seedContext.SaveChangesAsync();
        }

        await using var readContext = new BankingDbContext(options);
        var repo = new AccountRepository(readContext);

        var exists = await repo.ExistsByAccountNumberAsync("ACC-EXISTS-001");
        var doesNotExist = await repo.ExistsByAccountNumberAsync("ACC-EXISTS-999");

        exists.Should().BeTrue();
        doesNotExist.Should().BeFalse();
        readContext.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AccountRepository_ExistsByAccountNumberAsync_WhenInvalid_ShouldThrowArgumentException(string? invalidAccountNumber)
    {
        var options = CreateOptions(nameof(AccountRepository_ExistsByAccountNumberAsync_WhenInvalid_ShouldThrowArgumentException));
        await using var context = new BankingDbContext(options);
        var repo = new AccountRepository(context);

        var act = async () => await repo.ExistsByAccountNumberAsync(invalidAccountNumber!);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task AccountRepository_GetSystemAccountAsync_ShouldReturnTrackedSystemAccountAndRejectCustomerType()
    {
        var options = CreateOptions(nameof(AccountRepository_GetSystemAccountAsync_ShouldReturnTrackedSystemAccountAndRejectCustomerType));
        var usdSettlement = Account.CreateSystemAccount("SYS-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);
        var eurSettlement = Account.CreateSystemAccount("SYS-SETTLE-EUR", Currency.EUR, AccountType.SystemSettlement);
        var usdFee = Account.CreateSystemAccount("SYS-FEE-USD", Currency.USD, AccountType.FeeRevenue);

        await using (var seedContext = new BankingDbContext(options))
        {
            seedContext.Accounts.AddRange(usdSettlement, eurSettlement, usdFee);
            await seedContext.SaveChangesAsync();
        }

        await using var readContext = new BankingDbContext(options);
        var repo = new AccountRepository(readContext);

        var found = await repo.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD);
        var missing = await repo.GetSystemAccountAsync(AccountType.Suspense, Currency.USD);

        found.Should().NotBeNull();
        found!.Id.Should().Be(usdSettlement.Id);
        readContext.ChangeTracker.Entries<Account>()
            .Should().ContainSingle(e => e.Entity.Id == usdSettlement.Id && e.State == EntityState.Unchanged);
        missing.Should().BeNull();

        var customerAct = async () => await repo.GetSystemAccountAsync(AccountType.Customer, Currency.USD);
        var invalidEnumAct = async () => await repo.GetSystemAccountAsync((AccountType)999, Currency.USD);

        await customerAct.Should().ThrowAsync<ArgumentException>();
        await invalidEnumAct.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task AccountRepository_GetByIdsOrderedAsync_ShouldDeduplicateSortReturnTrackedAndHandleEmpty()
    {
        var options = CreateOptions(nameof(AccountRepository_GetByIdsOrderedAsync_ShouldDeduplicateSortReturnTrackedAndHandleEmpty));
        var accountA = Account.Create(Guid.NewGuid(), "ACC-ORD-001", Currency.USD);
        var accountB = Account.Create(Guid.NewGuid(), "ACC-ORD-002", Currency.USD);
        var accountC = Account.Create(Guid.NewGuid(), "ACC-ORD-003", Currency.USD);
        var excludedAccount = Account.Create(Guid.NewGuid(), "ACC-ORD-004", Currency.USD);

        await using (var seedContext = new BankingDbContext(options))
        {
            seedContext.Accounts.AddRange(accountA, accountB, accountC, excludedAccount);
            await seedContext.SaveChangesAsync();
        }

        var descendingIdsWithDuplicates = new[] { accountA.Id, accountB.Id, accountC.Id }
            .OrderByDescending(id => id)
            .Concat([accountB.Id, accountA.Id, Guid.NewGuid()])
            .ToList();

        await using var readContext = new BankingDbContext(options);
        var repo = new AccountRepository(readContext);

        var emptyResult = await repo.GetByIdsOrderedAsync(Array.Empty<Guid>());
        emptyResult.Should().BeEmpty();
        readContext.ChangeTracker.Entries().Should().BeEmpty();

        var loaded = await repo.GetByIdsOrderedAsync(descendingIdsWithDuplicates);

        var expectedIds = new[] { accountA.Id, accountB.Id, accountC.Id }
            .OrderBy(id => id)
            .ToList();

        loaded.Should().HaveCount(3);
        loaded.Select(a => a.Id).Should().Equal(expectedIds);
        loaded.Should().BeInAscendingOrder(a => a.Id);
        readContext.ChangeTracker.Entries<Account>().Select(e => e.Entity.Id)
            .Should().BeEquivalentTo(expectedIds);

        var nullAct = async () => await repo.GetByIdsOrderedAsync(null!);
        await nullAct.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task AccountRepository_Update_ShouldPersistChangesForDetachedAccount()
    {
        var options = CreateOptions(nameof(AccountRepository_Update_ShouldPersistChangesForDetachedAccount));
        var account = Account.Create(Guid.NewGuid(), "ACC-UPD-001", Currency.USD);

        await using (var seedContext = new BankingDbContext(options))
        {
            seedContext.Accounts.Add(account);
            await seedContext.SaveChangesAsync();
        }

        Account detachedAccount;
        await using (var loadContext = new BankingDbContext(options))
        {
            detachedAccount = await loadContext.Accounts.AsNoTracking().SingleAsync(a => a.Id == account.Id);
        }

        detachedAccount.Credit(150.25m);

        await using (var updateContext = new BankingDbContext(options))
        {
            var repo = new AccountRepository(updateContext);
            repo.Update(detachedAccount);
            await updateContext.SaveChangesAsync();
        }

        await using var verifyContext = new BankingDbContext(options);
        var persisted = await verifyContext.Accounts.AsNoTracking().SingleAsync(a => a.Id == account.Id);
        persisted.CurrentBalance.Should().Be(150.25m);
        persisted.UpdatedAtUtc.Should().NotBeNull();
    }

    #endregion

    #region TransactionRepository Tests

    [Fact]
    public async Task TransactionRepository_AddAndLookups_ShouldPersistAndReturnUntrackedTransactionWithLedgerEntries()
    {
        var options = CreateOptions(nameof(TransactionRepository_AddAndLookups_ShouldPersistAndReturnUntrackedTransactionWithLedgerEntries));
        var customer = Account.Create(Guid.NewGuid(), "ACC-TX-CUST-001", Currency.USD);
        var settlement = Account.CreateSystemAccount("SYS-TX-SETTLE-USD", Currency.USD, AccountType.SystemSettlement);

        await using (var seedContext = new BankingDbContext(options))
        {
            seedContext.Accounts.AddRange(customer, settlement);
            await seedContext.SaveChangesAsync();
        }

        Transaction depositTransaction;
        await using (var writeContext = new BankingDbContext(options))
        {
            var accountRepo = new AccountRepository(writeContext);
            var txRepo = new TransactionRepository(writeContext);

            var trackedCustomer = (await accountRepo.GetByIdAsync(customer.Id))!;
            var trackedSettlement = (await accountRepo.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD))!;

            depositTransaction = LedgerPostingService.PostDeposit(
                "DEP-REPO-001",
                trackedCustomer,
                trackedSettlement,
                500.00m,
                description: "Initial funding");

            txRepo.Add(depositTransaction);
            await writeContext.SaveChangesAsync();
        }

        await using (var readByIdContext = new BankingDbContext(options))
        {
            var txRepo = new TransactionRepository(readByIdContext);
            var byId = await txRepo.GetByIdAsync(depositTransaction.Id);
            var missing = await txRepo.GetByIdAsync(Guid.NewGuid());

            byId.Should().NotBeNull();
            byId!.Id.Should().Be(depositTransaction.Id);
            byId.Reference.Should().Be("DEP-REPO-001");
            byId.Amount.Should().Be(500.00m);
            byId.LedgerEntries.Should().HaveCount(2);
            byId.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);
            readByIdContext.ChangeTracker.Entries().Should().BeEmpty();
            missing.Should().BeNull();
        }

        await using (var readByRefContext = new BankingDbContext(options))
        {
            var txRepo = new TransactionRepository(readByRefContext);
            var byReference = await txRepo.GetByReferenceAsync("DEP-REPO-001");
            var missing = await txRepo.GetByReferenceAsync("DEP-DOES-NOT-EXIST");

            byReference.Should().NotBeNull();
            byReference!.Id.Should().Be(depositTransaction.Id);
            byReference.LedgerEntries.Should().HaveCount(2);
            byReference.LedgerEntries.Should().Contain(e => e.AccountId == customer.Id && e.Amount == 500.00m && e.BalanceAfter == 500.00m);
            byReference.LedgerEntries.Should().Contain(e => e.AccountId == settlement.Id && e.Amount == -500.00m && e.BalanceAfter == -500.00m);
            readByRefContext.ChangeTracker.Entries().Should().BeEmpty();
            missing.Should().BeNull();
        }
    }

    [Fact]
    public async Task TransactionRepository_TransferPostedWithOrderedAccounts_ShouldPersistAndLoadBalancedLegs()
    {
        var options = CreateOptions(nameof(TransactionRepository_TransferPostedWithOrderedAccounts_ShouldPersistAndLoadBalancedLegs));
        var source = Account.Create(Guid.NewGuid(), "ACC-TRF-SRC", Currency.USD);
        var destination = Account.Create(Guid.NewGuid(), "ACC-TRF-DST", Currency.USD);
        source.Credit(300.00m);

        await using (var seedContext = new BankingDbContext(options))
        {
            seedContext.Accounts.AddRange(source, destination);
            await seedContext.SaveChangesAsync();
        }

        Transaction transfer;
        await using (var writeContext = new BankingDbContext(options))
        {
            var accountRepo = new AccountRepository(writeContext);
            var txRepo = new TransactionRepository(writeContext);

            var accounts = await accountRepo.GetByIdsOrderedAsync([destination.Id, source.Id]);
            var trackedSource = accounts.Single(a => a.Id == source.Id);
            var trackedDestination = accounts.Single(a => a.Id == destination.Id);

            transfer = LedgerPostingService.PostTransfer("TRF-REPO-001", trackedSource, trackedDestination, 125.00m);
            txRepo.Add(transfer);
            await writeContext.SaveChangesAsync();
        }

        await using var readContext = new BankingDbContext(options);
        var readTxRepo = new TransactionRepository(readContext);
        var loaded = await readTxRepo.GetByReferenceAsync("TRF-REPO-001");

        loaded.Should().NotBeNull();
        loaded!.Type.Should().Be(TransactionType.Transfer);
        loaded.LedgerEntries.Should().HaveCount(2);
        loaded.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);
        loaded.LedgerEntries.Should().Contain(e => e.AccountId == source.Id && e.Amount == -125.00m && e.BalanceAfter == 175.00m);
        loaded.LedgerEntries.Should().Contain(e => e.AccountId == destination.Id && e.Amount == 125.00m && e.BalanceAfter == 125.00m);
        readContext.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public void TransactionRepository_Add_WhenNull_ShouldThrowArgumentNullException()
    {
        var options = CreateOptions(nameof(TransactionRepository_Add_WhenNull_ShouldThrowArgumentNullException));
        using var context = new BankingDbContext(options);
        var repo = new TransactionRepository(context);

        var act = () => repo.Add(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task TransactionRepository_GetByReferenceAsync_WhenInvalid_ShouldThrowArgumentException(string? invalidReference)
    {
        var options = CreateOptions(nameof(TransactionRepository_GetByReferenceAsync_WhenInvalid_ShouldThrowArgumentException));
        await using var context = new BankingDbContext(options);
        var repo = new TransactionRepository(context);

        var act = async () => await repo.GetByReferenceAsync(invalidReference!);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    #endregion

    #region LedgerEntryRepository Tests

    [Fact]
    public async Task LedgerEntryRepository_GetByTransactionIdAsync_ShouldReturnOrderedUntrackedLegs()
    {
        var options = CreateOptions(nameof(LedgerEntryRepository_GetByTransactionIdAsync_ShouldReturnOrderedUntrackedLegs));
        var customer = Account.Create(Guid.NewGuid(), "ACC-LE-001", Currency.USD);
        var settlement = Account.CreateSystemAccount("SYS-LE-SETTLE", Currency.USD, AccountType.SystemSettlement);

        await using (var seedContext = new BankingDbContext(options))
        {
            seedContext.Accounts.AddRange(customer, settlement);
            await seedContext.SaveChangesAsync();
        }

        Transaction tx;
        await using (var writeContext = new BankingDbContext(options))
        {
            var accountRepo = new AccountRepository(writeContext);
            var txRepo = new TransactionRepository(writeContext);

            var trackedCustomer = (await accountRepo.GetByIdAsync(customer.Id))!;
            var trackedSettlement = (await accountRepo.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD))!;

            tx = LedgerPostingService.PostDeposit("DEP-LE-001", trackedCustomer, trackedSettlement, 200.00m);
            txRepo.Add(tx);

            // EF Core InMemory does not auto-generate non-key ValueGeneratedOnAdd columns;
            // assign non-monotonic sequence numbers to verify explicit SequenceNumber ordering.
            var legs = tx.LedgerEntries.ToList();
            writeContext.Entry(legs[0]).Property(e => e.SequenceNumber).CurrentValue = 20L;
            writeContext.Entry(legs[1]).Property(e => e.SequenceNumber).CurrentValue = 10L;

            await writeContext.SaveChangesAsync();
        }

        await using var readContext = new BankingDbContext(options);
        var ledgerRepo = new LedgerEntryRepository(readContext);

        var entries = await ledgerRepo.GetByTransactionIdAsync(tx.Id);
        var missing = await ledgerRepo.GetByTransactionIdAsync(Guid.NewGuid());

        entries.Should().HaveCount(2);
        entries.Select(e => e.SequenceNumber).Should().Equal(10L, 20L);
        entries.Sum(e => e.Amount).Should().Be(0m);
        readContext.ChangeTracker.Entries().Should().BeEmpty();
        missing.Should().BeEmpty();
    }

    [Fact]
    public async Task LedgerEntryRepository_GetByAccountIdAsync_ShouldFilterByDateRangeAndPaginateBySequenceNumber()
    {
        var options = CreateOptions(nameof(LedgerEntryRepository_GetByAccountIdAsync_ShouldFilterByDateRangeAndPaginateBySequenceNumber));
        var customer = Account.Create(Guid.NewGuid(), "ACC-STMT-001", Currency.USD);
        var settlement = Account.CreateSystemAccount("SYS-STMT-SETTLE", Currency.USD, AccountType.SystemSettlement);

        await using (var seedContext = new BankingDbContext(options))
        {
            seedContext.Accounts.AddRange(customer, settlement);
            await seedContext.SaveChangesAsync();
        }

        var t0 = new DateTime(2026, 2, 1, 10, 0, 0, DateTimeKind.Utc);
        var timestamps = new[]
        {
            t0,
            t0.AddHours(1),
            t0.AddHours(2),
            t0.AddHours(3),
            t0.AddHours(4)
        };

        await using (var writeContext = new BankingDbContext(options))
        {
            var accountRepo = new AccountRepository(writeContext);
            var txRepo = new TransactionRepository(writeContext);

            var trackedCustomer = (await accountRepo.GetByIdAsync(customer.Id))!;
            var trackedSettlement = (await accountRepo.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD))!;

            var nextSequenceNumber = 0L;
            for (var i = 0; i < timestamps.Length; i++)
            {
                var amount = (i + 1) * 10.00m;
                var tx = LedgerPostingService.PostDeposit($"DEP-STMT-{i + 1:000}", trackedCustomer, trackedSettlement, amount);
                txRepo.Add(tx);

                foreach (var entry in tx.LedgerEntries)
                {
                    writeContext.Entry(entry).Property(e => e.SequenceNumber).CurrentValue = ++nextSequenceNumber;
                    writeContext.Entry(entry).Property(e => e.CreatedAtUtc).CurrentValue = timestamps[i];
                }

                await writeContext.SaveChangesAsync();
            }
        }

        await using var readContext = new BankingDbContext(options);
        var ledgerRepo = new LedgerEntryRepository(readContext);

        // Full account statement (only customer's legs, strictly ordered, untracked)
        var allCustomerEntries = await ledgerRepo.GetByAccountIdAsync(customer.Id);
        allCustomerEntries.Should().HaveCount(5);
        allCustomerEntries.Should().OnlyContain(e => e.AccountId == customer.Id);
        allCustomerEntries.Should().BeInAscendingOrder(e => e.SequenceNumber);
        allCustomerEntries.Select(e => e.Amount).Should().Equal(10m, 20m, 30m, 40m, 50m);
        readContext.ChangeTracker.Entries().Should().BeEmpty();

        // Date range filtering (inclusive bounds: hours 1, 2, 3)
        var dateFiltered = await ledgerRepo.GetByAccountIdAsync(
            customer.Id,
            fromUtc: timestamps[1],
            toUtc: timestamps[3]);
        dateFiltered.Select(e => e.Amount).Should().Equal(20m, 30m, 40m);
        readContext.ChangeTracker.Entries().Should().BeEmpty();

        // Only fromUtc
        var fromOnly = await ledgerRepo.GetByAccountIdAsync(customer.Id, fromUtc: timestamps[3]);
        fromOnly.Select(e => e.Amount).Should().Equal(40m, 50m);

        // Only toUtc
        var toOnly = await ledgerRepo.GetByAccountIdAsync(customer.Id, toUtc: timestamps[1]);
        toOnly.Select(e => e.Amount).Should().Equal(10m, 20m);

        // Cursor pagination with pageSize = 2
        var page1 = await ledgerRepo.GetByAccountIdAsync(customer.Id, pageSize: 2);
        page1.Select(e => e.Amount).Should().Equal(10m, 20m);

        var page2 = await ledgerRepo.GetByAccountIdAsync(
            customer.Id,
            afterSequenceNumber: page1[^1].SequenceNumber,
            pageSize: 2);
        page2.Select(e => e.Amount).Should().Equal(30m, 40m);

        var page3 = await ledgerRepo.GetByAccountIdAsync(
            customer.Id,
            afterSequenceNumber: page2[^1].SequenceNumber,
            pageSize: 2);
        page3.Select(e => e.Amount).Should().Equal(50m);

        var page4 = await ledgerRepo.GetByAccountIdAsync(
            customer.Id,
            afterSequenceNumber: page3[^1].SequenceNumber,
            pageSize: 2);
        page4.Should().BeEmpty();

        // Boundary pageSize values (1 and 200) succeed
        (await ledgerRepo.GetByAccountIdAsync(customer.Id, pageSize: 1)).Should().HaveCount(1);
        (await ledgerRepo.GetByAccountIdAsync(customer.Id, pageSize: 200)).Should().HaveCount(5);

        readContext.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(201)]
    public async Task LedgerEntryRepository_GetByAccountIdAsync_WhenPageSizeOutOfRange_ShouldThrowArgumentOutOfRangeException(int invalidPageSize)
    {
        var options = CreateOptions(nameof(LedgerEntryRepository_GetByAccountIdAsync_WhenPageSizeOutOfRange_ShouldThrowArgumentOutOfRangeException));
        await using var context = new BankingDbContext(options);
        var repo = new LedgerEntryRepository(context);

        var act = async () => await repo.GetByAccountIdAsync(Guid.NewGuid(), pageSize: invalidPageSize);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task LedgerEntryRepository_GetByAccountIdAsync_WhenFromUtcGreaterThanToUtc_ShouldThrowArgumentException()
    {
        var options = CreateOptions(nameof(LedgerEntryRepository_GetByAccountIdAsync_WhenFromUtcGreaterThanToUtc_ShouldThrowArgumentException));
        await using var context = new BankingDbContext(options);
        var repo = new LedgerEntryRepository(context);

        var fromUtc = new DateTime(2026, 3, 2, 0, 0, 0, DateTimeKind.Utc);
        var toUtc = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);

        var act = async () => await repo.GetByAccountIdAsync(Guid.NewGuid(), fromUtc: fromUtc, toUtc: toUtc);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    #endregion
}
