using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Services;
using CoreBankingLedger.Infrastructure.Persistence;
using CoreBankingLedger.Infrastructure.Persistence.Repositories;
using CoreBankingLedger.Infrastructure.Persistence.Seeding;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace CoreBankingLedger.Integration.Tests.Persistence;

public class SystemAccountSeederTests
{
    private static DbContextOptions<BankingDbContext> CreateOptions(string testName)
    {
        return new DbContextOptionsBuilder<BankingDbContext>()
            .UseInMemoryDatabase($"{testName}_{Guid.NewGuid():N}")
            .Options;
    }

    private sealed class CountingBankingDbContext(DbContextOptions<BankingDbContext> options)
        : BankingDbContext(options)
    {
        public int SaveChangesCallCount { get; private set; }

        public override Task<int> SaveChangesAsync(
            bool acceptAllChangesOnSuccess,
            CancellationToken cancellationToken = default)
        {
            SaveChangesCallCount++;
            return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
    }

    [Fact]
    public void Constructor_WhenDependenciesAreNull_ShouldThrowArgumentNullException()
    {
        var options = CreateOptions(nameof(Constructor_WhenDependenciesAreNull_ShouldThrowArgumentNullException));
        using var context = new BankingDbContext(options);
        var accountRepo = new AccountRepository(context);

        var actNullRepo = () => new SystemAccountSeeder(null!, context);
        var actNullContext = () => new SystemAccountSeeder(accountRepo, null!);

        actNullRepo.Should().Throw<ArgumentNullException>().WithParameterName("accountRepository");
        actNullContext.Should().Throw<ArgumentNullException>().WithParameterName("dbContext");
    }

    [Fact]
    public async Task SeedAsync_WhenEmpty_ShouldCreateAllSystemSettlementAndFeeRevenueAccountsForAllCurrencies()
    {
        var options = CreateOptions(nameof(SeedAsync_WhenEmpty_ShouldCreateAllSystemSettlementAndFeeRevenueAccountsForAllCurrencies));

        int createdCount;
        await using (var seedContext = new BankingDbContext(options))
        {
            var accountRepo = new AccountRepository(seedContext);
            var seeder = new SystemAccountSeeder(accountRepo, seedContext);

            createdCount = await seeder.SeedAsync();
        }

        createdCount.Should().Be(8);

        await using var verifyContext = new BankingDbContext(options);
        var accounts = await verifyContext.Accounts.AsNoTracking().ToListAsync();

        accounts.Should().HaveCount(8);

        var expectedCurrencies = new[] { Currency.USD, Currency.EUR, Currency.GBP, Currency.NGN };
        foreach (var currency in expectedCurrencies)
        {
            var settlement = accounts.SingleOrDefault(a =>
                a.Type == AccountType.SystemSettlement && a.Currency == currency);
            settlement.Should().NotBeNull();
            settlement!.AccountNumber.Should().Be($"SYS-SETTLEMENT-{currency}");
            settlement.UserId.Should().Be(Guid.Empty);
            settlement.IsActive.Should().BeTrue();
            settlement.CurrentBalance.Should().Be(0m);
            settlement.AllowNegativeBalance.Should().BeTrue();

            var feeRevenue = accounts.SingleOrDefault(a =>
                a.Type == AccountType.FeeRevenue && a.Currency == currency);
            feeRevenue.Should().NotBeNull();
            feeRevenue!.AccountNumber.Should().Be($"SYS-FEEREVENUE-{currency}");
            feeRevenue.UserId.Should().Be(Guid.Empty);
            feeRevenue.IsActive.Should().BeTrue();
            feeRevenue.CurrentBalance.Should().Be(0m);
            feeRevenue.AllowNegativeBalance.Should().BeFalse();
        }

        accounts.Select(a => a.AccountNumber).Should().BeEquivalentTo(
            "SYS-SETTLEMENT-USD",
            "SYS-SETTLEMENT-EUR",
            "SYS-SETTLEMENT-GBP",
            "SYS-SETTLEMENT-NGN",
            "SYS-FEEREVENUE-USD",
            "SYS-FEEREVENUE-EUR",
            "SYS-FEEREVENUE-GBP",
            "SYS-FEEREVENUE-NGN");
    }

    [Fact]
    public async Task SeedAsync_WhenRunMultipleTimes_ShouldBeIdempotentAndPreserveExistingState()
    {
        var options = CreateOptions(nameof(SeedAsync_WhenRunMultipleTimes_ShouldBeIdempotentAndPreserveExistingState));

        await using (var firstSeedContext = new BankingDbContext(options))
        {
            var seeder = new SystemAccountSeeder(new AccountRepository(firstSeedContext), firstSeedContext);
            var firstCount = await seeder.SeedAsync();
            firstCount.Should().Be(8);
        }

        Dictionary<(AccountType Type, Currency Currency), Guid> initialIds;
        await using (var snapshotContext = new BankingDbContext(options))
        {
            var seeded = await snapshotContext.Accounts.AsNoTracking().ToListAsync();
            initialIds = seeded.ToDictionary(a => (a.Type, a.Currency), a => a.Id);
        }

        // Mutate state between seeding runs via a real deposit and fee revenue credit
        var customer = Account.Create(Guid.NewGuid(), "ACC-IDEMP-001", Currency.USD);
        await using (var mutateContext = new BankingDbContext(options))
        {
            var accountRepo = new AccountRepository(mutateContext);
            var txRepo = new TransactionRepository(mutateContext);

            accountRepo.Add(customer);
            var usdSettlement = (await accountRepo.GetSystemAccountAsync(AccountType.SystemSettlement, Currency.USD))!;
            var usdFeeRevenue = (await accountRepo.GetSystemAccountAsync(AccountType.FeeRevenue, Currency.USD))!;

            var deposit = LedgerPostingService.PostDeposit(
                "DEP-IDEMP-001",
                customer,
                usdSettlement,
                250.00m,
                description: "Customer funding before re-seeding");

            txRepo.Add(deposit);
            usdFeeRevenue.Credit(15.00m);

            await mutateContext.SaveChangesAsync();
        }

        await using (var secondSeedContext = new CountingBankingDbContext(options))
        {
            var seeder = new SystemAccountSeeder(new AccountRepository(secondSeedContext), secondSeedContext);
            var secondCount = await seeder.SeedAsync();

            secondCount.Should().Be(0);
            secondSeedContext.SaveChangesCallCount.Should().Be(0);
        }

        await using var verifyContext = new BankingDbContext(options);
        var systemAccounts = await verifyContext.Accounts
            .AsNoTracking()
            .Where(a => a.Type != AccountType.Customer)
            .ToListAsync();

        systemAccounts.Should().HaveCount(8);

        foreach (var account in systemAccounts)
        {
            account.Id.Should().Be(initialIds[(account.Type, account.Currency)]);
        }

        var persistedUsdSettlement = systemAccounts.Single(a =>
            a.Type == AccountType.SystemSettlement && a.Currency == Currency.USD);
        var persistedUsdFeeRevenue = systemAccounts.Single(a =>
            a.Type == AccountType.FeeRevenue && a.Currency == Currency.USD);

        persistedUsdSettlement.CurrentBalance.Should().Be(-250.00m);
        persistedUsdFeeRevenue.CurrentBalance.Should().Be(15.00m);

        systemAccounts
            .Where(a => a.Id != persistedUsdSettlement.Id && a.Id != persistedUsdFeeRevenue.Id)
            .Should()
            .OnlyContain(a => a.CurrentBalance == 0m);
    }

    [Fact]
    public async Task SeedAsync_WhenPartiallySeeded_ShouldOnlyInsertMissingSystemAccounts()
    {
        var options = CreateOptions(nameof(SeedAsync_WhenPartiallySeeded_ShouldOnlyInsertMissingSystemAccounts));

        var preSeededUsdSettlement = Account.CreateSystemAccount(
            "SYS-SETTLEMENT-USD",
            Currency.USD,
            AccountType.SystemSettlement,
            allowNegativeBalance: true);
        var preSeededEurFeeRevenue = Account.CreateSystemAccount(
            "LEGACY-FEEREVENUE-EUR",
            Currency.EUR,
            AccountType.FeeRevenue,
            allowNegativeBalance: false);

        await using (var preSeedContext = new BankingDbContext(options))
        {
            preSeedContext.Accounts.AddRange(preSeededUsdSettlement, preSeededEurFeeRevenue);
            await preSeedContext.SaveChangesAsync();
        }

        int createdCount;
        await using (var seedContext = new BankingDbContext(options))
        {
            var seeder = new SystemAccountSeeder(new AccountRepository(seedContext), seedContext);
            createdCount = await seeder.SeedAsync();
        }

        createdCount.Should().Be(6);

        await using var verifyContext = new BankingDbContext(options);
        var accounts = await verifyContext.Accounts.AsNoTracking().ToListAsync();

        accounts.Should().HaveCount(8);

        var persistedUsdSettlement = accounts.Single(a =>
            a.Type == AccountType.SystemSettlement && a.Currency == Currency.USD);
        persistedUsdSettlement.Id.Should().Be(preSeededUsdSettlement.Id);
        persistedUsdSettlement.AccountNumber.Should().Be("SYS-SETTLEMENT-USD");

        var persistedEurFeeRevenue = accounts.Single(a =>
            a.Type == AccountType.FeeRevenue && a.Currency == Currency.EUR);
        persistedEurFeeRevenue.Id.Should().Be(preSeededEurFeeRevenue.Id);
        persistedEurFeeRevenue.AccountNumber.Should().Be("LEGACY-FEEREVENUE-EUR");

        var newlyCreated = accounts
            .Where(a => a.Id != preSeededUsdSettlement.Id && a.Id != preSeededEurFeeRevenue.Id)
            .ToList();

        newlyCreated.Should().HaveCount(6);
        newlyCreated.Select(a => a.AccountNumber).Should().BeEquivalentTo(
            "SYS-SETTLEMENT-EUR",
            "SYS-SETTLEMENT-GBP",
            "SYS-SETTLEMENT-NGN",
            "SYS-FEEREVENUE-USD",
            "SYS-FEEREVENUE-GBP",
            "SYS-FEEREVENUE-NGN");
    }

    [Fact]
    public async Task SeedAsync_SeededSettlementAccounts_ShouldWorkDirectlyWithLedgerPostingService()
    {
        var options = CreateOptions(nameof(SeedAsync_SeededSettlementAccounts_ShouldWorkDirectlyWithLedgerPostingService));

        await using (var seedContext = new BankingDbContext(options))
        {
            var seeder = new SystemAccountSeeder(new AccountRepository(seedContext), seedContext);
            await seeder.SeedAsync();
        }

        var customerAccount = Account.Create(Guid.NewGuid(), "ACC-CUST-USD-001", Currency.USD);
        await using (var createCustomerContext = new BankingDbContext(options))
        {
            var accountRepo = new AccountRepository(createCustomerContext);
            accountRepo.Add(customerAccount);
            await createCustomerContext.SaveChangesAsync();
        }

        Transaction depositTx;
        Transaction withdrawalTx;
        await using (var postingContext = new BankingDbContext(options))
        {
            var accountRepo = new AccountRepository(postingContext);
            var txRepo = new TransactionRepository(postingContext);

            var trackedCustomer = (await accountRepo.GetByIdAsync(customerAccount.Id))!;
            var trackedSettlement = (await accountRepo.GetSystemAccountAsync(
                AccountType.SystemSettlement,
                Currency.USD))!;

            depositTx = LedgerPostingService.PostDeposit(
                "DEP-SEED-001",
                trackedCustomer,
                trackedSettlement,
                1000.00m,
                description: "Initial deposit against seeded settlement GL");

            withdrawalTx = LedgerPostingService.PostWithdrawal(
                "WDR-SEED-001",
                trackedCustomer,
                trackedSettlement,
                350.00m,
                description: "Partial withdrawal against seeded settlement GL");

            txRepo.Add(depositTx);
            txRepo.Add(withdrawalTx);
            await postingContext.SaveChangesAsync();
        }

        await using var verifyContext = new BankingDbContext(options);
        var verifyAccountRepo = new AccountRepository(verifyContext);
        var verifyTxRepo = new TransactionRepository(verifyContext);

        var persistedCustomer = (await verifyAccountRepo.GetByIdAsync(customerAccount.Id))!;
        var persistedSettlement = (await verifyAccountRepo.GetSystemAccountAsync(
            AccountType.SystemSettlement,
            Currency.USD))!;

        persistedCustomer.CurrentBalance.Should().Be(650.00m);
        persistedSettlement.CurrentBalance.Should().Be(-650.00m);

        var loadedDeposit = await verifyTxRepo.GetByReferenceAsync("DEP-SEED-001");
        var loadedWithdrawal = await verifyTxRepo.GetByReferenceAsync("WDR-SEED-001");

        loadedDeposit.Should().NotBeNull();
        loadedDeposit!.LedgerEntries.Should().HaveCount(2);
        loadedDeposit.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);

        loadedWithdrawal.Should().NotBeNull();
        loadedWithdrawal!.LedgerEntries.Should().HaveCount(2);
        loadedWithdrawal.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);

        var allLedgerEntries = await verifyContext.LedgerEntries.AsNoTracking().ToListAsync();
        allLedgerEntries.Should().HaveCount(4);
        allLedgerEntries.Sum(e => e.Amount).Should().Be(0m);
    }

    [Theory]
    [InlineData(AccountType.Customer, Currency.USD)]
    [InlineData((AccountType)0, Currency.USD)]
    [InlineData((AccountType)999, Currency.EUR)]
    [InlineData(AccountType.SystemSettlement, (Currency)0)]
    [InlineData(AccountType.FeeRevenue, (Currency)999)]
    public void GetSystemAccountNumber_WithCustomerOrUndefinedType_ShouldThrowArgumentException(
        AccountType accountType,
        Currency currency)
    {
        var act = () => SystemAccountSeeder.GetSystemAccountNumber(accountType, currency);

        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(AccountType.SystemSettlement, Currency.USD, "SYS-SETTLEMENT-USD")]
    [InlineData(AccountType.SystemSettlement, Currency.EUR, "SYS-SETTLEMENT-EUR")]
    [InlineData(AccountType.SystemSettlement, Currency.GBP, "SYS-SETTLEMENT-GBP")]
    [InlineData(AccountType.SystemSettlement, Currency.NGN, "SYS-SETTLEMENT-NGN")]
    [InlineData(AccountType.FeeRevenue, Currency.USD, "SYS-FEEREVENUE-USD")]
    [InlineData(AccountType.FeeRevenue, Currency.EUR, "SYS-FEEREVENUE-EUR")]
    [InlineData(AccountType.FeeRevenue, Currency.GBP, "SYS-FEEREVENUE-GBP")]
    [InlineData(AccountType.FeeRevenue, Currency.NGN, "SYS-FEEREVENUE-NGN")]
    [InlineData(AccountType.Suspense, Currency.USD, "SYS-SUSPENSE-USD")]
    public void GetSystemAccountNumber_WithValidSystemAccountTypeAndCurrency_ShouldReturnDeterministicAccountNumber(
        AccountType accountType,
        Currency currency,
        string expected)
    {
        var actual = SystemAccountSeeder.GetSystemAccountNumber(accountType, currency);

        actual.Should().Be(expected);
    }
}
