using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;
using CoreBankingLedger.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;

namespace CoreBankingLedger.Integration.Tests.Persistence;

public class AccountConcurrencyTests
{
    [Fact]
    public void NpgsqlModel_ShouldMapAccountVersionToPostgresXminConcurrencyToken()
    {
        var options = new DbContextOptionsBuilder<BankingDbContext>()
            .UseNpgsql()
            .Options;

        using var context = new BankingDbContext(options);

        var entityType = context.Model.FindEntityType(typeof(Account));
        entityType.Should().NotBeNull();

        entityType!.FindProperty("RowVersion").Should().BeNull();

        var versionProperty = entityType.FindProperty(nameof(Account.Version));
        versionProperty.Should().NotBeNull();
        versionProperty!.ClrType.Should().Be(typeof(uint));
        versionProperty.IsConcurrencyToken.Should().BeTrue();
        versionProperty.ValueGenerated.Should().Be(ValueGenerated.OnAddOrUpdate);

        var tableIdentifier = StoreObjectIdentifier.Table("Accounts", entityType.GetSchema());
        versionProperty.GetColumnName(tableIdentifier).Should().Be("xmin");
        versionProperty.GetColumnType(tableIdentifier).Should().Be("xid");
    }

    [Fact]
    public async Task SaveChangesAsync_WhenConcurrencyConflictOccurs_ShouldThrowConcurrencyExceptionWithAccountIdAndInnerException()
    {
        var dbName = $"AccountConcurrency_{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<BankingDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        var account = Account.Create(Guid.NewGuid(), "ACC-CONC-001", Currency.USD);
        account.Credit(500m);

        await using (var seedContext = new BankingDbContext(options))
        {
            seedContext.Accounts.Add(account);
            await seedContext.SaveChangesAsync();
        }

        await using var staleContext = new BankingDbContext(options);
        var loadedAccount = await staleContext.Accounts.SingleAsync(a => a.Id == account.Id);
        loadedAccount.Debit(100m);

        // Simulate a stale concurrency token compared to the stored version.
        staleContext.Entry(loadedAccount).Property(a => a.Version).OriginalValue = loadedAccount.Version + 1u;

        var act = async () => await staleContext.SaveChangesAsync();

        var assertion = await act.Should().ThrowAsync<ConcurrencyException>();
        assertion.Which.EntityId.Should().Be(account.Id);
        assertion.Which.InnerException.Should().BeOfType<DbUpdateConcurrencyException>();
    }

    [Fact]
    public async Task SaveChangesAsyncWithAcceptAllChangesFlag_WhenConcurrencyConflictOccurs_ShouldThrowConcurrencyException()
    {
        var dbName = $"AccountConcurrency_AcceptFlag_{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<BankingDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        var account = Account.Create(Guid.NewGuid(), "ACC-CONC-002", Currency.EUR);
        account.Credit(250m);

        await using (var seedContext = new BankingDbContext(options))
        {
            seedContext.Accounts.Add(account);
            await seedContext.SaveChangesAsync();
        }

        await using var staleContext = new BankingDbContext(options);
        var loadedAccount = await staleContext.Accounts.SingleAsync(a => a.Id == account.Id);
        loadedAccount.Debit(50m);

        staleContext.Entry(loadedAccount).Property(a => a.Version).OriginalValue = loadedAccount.Version + 1u;

        var act = async () => await staleContext.SaveChangesAsync(acceptAllChangesOnSuccess: false);

        var assertion = await act.Should().ThrowAsync<ConcurrencyException>();
        assertion.Which.EntityId.Should().Be(account.Id);
        assertion.Which.InnerException.Should().BeOfType<DbUpdateConcurrencyException>();
    }

    [Fact]
    public async Task SaveChangesAsync_WhenDbUpdateConcurrencyExceptionHasNoBaseEntityEntries_ShouldFallbackToEmptyGuid()
    {
        var dbName = $"AccountConcurrency_EmptyEntries_{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<BankingDbContext>()
            .UseInMemoryDatabase(dbName)
            .AddInterceptors(new ThrowEmptyEntriesConcurrencyInterceptor())
            .Options;

        await using var context = new BankingDbContext(options);
        context.Accounts.Add(Account.Create(Guid.NewGuid(), "ACC-CONC-003", Currency.GBP));

        var act = async () => await context.SaveChangesAsync();

        var assertion = await act.Should().ThrowAsync<ConcurrencyException>();
        assertion.Which.EntityId.Should().Be(Guid.Empty);
        assertion.Which.InnerException.Should().BeOfType<DbUpdateConcurrencyException>();
    }

    [Fact]
    public async Task SaveChangesAsync_WhenUpdatesAreSequential_ShouldPersistSuccessfully()
    {
        var dbName = $"AccountConcurrency_Sequential_{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<BankingDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        var account = Account.Create(Guid.NewGuid(), "ACC-CONC-004", Currency.USD);
        account.Credit(300m);

        await using (var createContext = new BankingDbContext(options))
        {
            createContext.Accounts.Add(account);
            await createContext.SaveChangesAsync();
        }

        await using (var firstUpdateContext = new BankingDbContext(options))
        {
            var fetched = await firstUpdateContext.Accounts.SingleAsync(a => a.Id == account.Id);
            fetched.Debit(100m);
            await firstUpdateContext.SaveChangesAsync();
        }

        await using (var secondUpdateContext = new BankingDbContext(options))
        {
            var fetched = await secondUpdateContext.Accounts.SingleAsync(a => a.Id == account.Id);
            fetched.Credit(50m);
            await secondUpdateContext.SaveChangesAsync();
        }

        await using var verifyContext = new BankingDbContext(options);
        var finalAccount = await verifyContext.Accounts.SingleAsync(a => a.Id == account.Id);
        finalAccount.CurrentBalance.Should().Be(250m);
    }

    private sealed class ThrowEmptyEntriesConcurrencyInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            throw new DbUpdateConcurrencyException("Simulated concurrency conflict without entries.");
        }
    }
}
