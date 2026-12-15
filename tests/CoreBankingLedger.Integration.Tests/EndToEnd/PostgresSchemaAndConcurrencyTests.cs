using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Domain.Exceptions;
using CoreBankingLedger.Infrastructure.Persistence;
using CoreBankingLedger.Integration.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CoreBankingLedger.Integration.Tests.EndToEnd;

[Collection(PostgresApiTestFixture.CollectionName)]
public sealed class PostgresSchemaAndConcurrencyTests
{
    private readonly PostgresApiTestFixture _fixture;

    public PostgresSchemaAndConcurrencyTests(PostgresApiTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task XminOptimisticConcurrency_WhenTwoContextsDebitSameAccount_ShouldBumpXminAndThrowConcurrencyException()
    {
        var account = Account.Create(Guid.NewGuid(), $"ACC-XMIN-{Guid.NewGuid():N}"[..24], Currency.USD);
        account.Credit(500.00m);

        await using (var seedScope = _fixture.CreateScope())
        {
            var seedContext = seedScope.ServiceProvider.GetRequiredService<BankingDbContext>();
            seedContext.Accounts.Add(account);
            await seedContext.SaveChangesAsync();
        }

        await using var scope1 = _fixture.CreateScope();
        await using var scope2 = _fixture.CreateScope();
        var context1 = scope1.ServiceProvider.GetRequiredService<BankingDbContext>();
        var context2 = scope2.ServiceProvider.GetRequiredService<BankingDbContext>();

        var accountInContext1 = await context1.Accounts.SingleAsync(a => a.Id == account.Id);
        var accountInContext2 = await context2.Accounts.SingleAsync(a => a.Id == account.Id);

        var originalXmin = accountInContext1.Version;
        originalXmin.Should().BeGreaterThan(0u, "PostgreSQL assigns a non-zero xmin transaction ID to every persisted row");
        accountInContext2.Version.Should().Be(originalXmin);

        // Context 1 commits first: PostgreSQL updates the row and advances its xmin system column.
        accountInContext1.Debit(100.00m);
        await context1.SaveChangesAsync();

        accountInContext1.Version.Should().NotBe(originalXmin, "PostgreSQL must advance xmin after a committed UPDATE");

        // Context 2 still holds the stale xmin and must fail with ConcurrencyException carrying the exact Account.Id.
        accountInContext2.Debit(150.00m);
        var act = async () => await context2.SaveChangesAsync();

        var assertion = await act.Should().ThrowAsync<ConcurrencyException>();
        assertion.Which.EntityId.Should().Be(account.Id);
        assertion.Which.InnerException.Should().BeOfType<DbUpdateConcurrencyException>();

        // Verify persisted balance reflects only Context 1's debit.
        await using var verifyScope = _fixture.CreateScope();
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<BankingDbContext>();
        var persistedAccount = await verifyContext.Accounts
            .AsNoTracking()
            .SingleAsync(a => a.Id == account.Id);

        persistedAccount.CurrentBalance.Should().Be(400.00m);
        persistedAccount.Version.Should().Be(accountInContext1.Version);
    }

    [Fact]
    public async Task RawSqlInsert_NegativeBalanceOnCustomerAccount_ShouldViolateCheckConstraint23514()
    {
        await using var scope = _fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BankingDbContext>();

        var act = async () => await dbContext.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "Accounts"
                ("Id", "UserId", "AccountNumber", "Currency", "Type", "AllowNegativeBalance", "CurrentBalance", "IsActive", "CreatedAtUtc")
            VALUES
                ({0}, {1}, {2}, {3}, {4}, FALSE, -0.01, TRUE, NOW());
            """,
            Guid.NewGuid(),
            Guid.NewGuid(),
            $"ACC-NEG-{Guid.NewGuid():N}"[..24],
            (int)Currency.USD,
            (int)AccountType.Customer);

        var ex = (await act.Should().ThrowAsync<PostgresException>()).Which;
        ex.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        ex.ConstraintName.Should().Be("CK_Accounts_Balance_NonNegative");
    }

    [Theory]
    [InlineData(0.00)]
    [InlineData(-25.00)]
    public async Task RawSqlInsert_NonPositiveTransactionAmount_ShouldViolateCheckConstraint23514(decimal invalidAmount)
    {
        await using var scope = _fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BankingDbContext>();

        var act = async () => await dbContext.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "Transactions"
                ("Id", "Reference", "Type", "Amount", "Currency", "ProcessedAtUtc", "CreatedAtUtc")
            VALUES
                ({0}, {1}, {2}, {3}, {4}, NOW(), NOW());
            """,
            Guid.NewGuid(),
            $"TX-CHK-{Guid.NewGuid():N}",
            (int)TransactionType.Deposit,
            invalidAmount,
            (int)Currency.USD);

        var ex = (await act.Should().ThrowAsync<PostgresException>()).Which;
        ex.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        ex.ConstraintName.Should().Be("CK_Transactions_Amount_Positive");
    }

    [Fact]
    public async Task RawSqlInsert_ZeroLedgerEntryAmount_ShouldViolateCheckConstraint23514()
    {
        await using var scope = _fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BankingDbContext>();

        await using var tx = await dbContext.Database.BeginTransactionAsync();

        var accountId = Guid.NewGuid();
        var transactionId = Guid.NewGuid();

        await dbContext.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "Accounts"
                ("Id", "UserId", "AccountNumber", "Currency", "Type", "AllowNegativeBalance", "CurrentBalance", "IsActive", "CreatedAtUtc")
            VALUES
                ({0}, {1}, {2}, {3}, {4}, FALSE, 100.00, TRUE, NOW());
            """,
            accountId,
            Guid.NewGuid(),
            $"ACC-LE-{Guid.NewGuid():N}"[..24],
            (int)Currency.USD,
            (int)AccountType.Customer);

        await dbContext.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "Transactions"
                ("Id", "Reference", "Type", "Amount", "Currency", "ProcessedAtUtc", "CreatedAtUtc")
            VALUES
                ({0}, {1}, {2}, 100.00, {3}, NOW(), NOW());
            """,
            transactionId,
            $"TX-LE-{Guid.NewGuid():N}",
            (int)TransactionType.Deposit,
            (int)Currency.USD);

        var act = async () => await dbContext.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "LedgerEntries"
                ("Id", "TransactionId", "AccountId", "Amount", "BalanceAfter", "CreatedAtUtc")
            VALUES
                ({0}, {1}, {2}, 0.00, 100.00, NOW());
            """,
            Guid.NewGuid(),
            transactionId,
            accountId);

        var ex = (await act.Should().ThrowAsync<PostgresException>()).Which;
        ex.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        ex.ConstraintName.Should().Be("CK_LedgerEntries_Amount_NonZero");

        await tx.RollbackAsync();
    }

    [Fact]
    public async Task RawSqlInsert_DuplicateSystemSettlementAccountForUsd_ShouldViolateFilteredUniqueIndex23505()
    {
        await using var scope = _fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BankingDbContext>();

        var act = async () => await dbContext.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "Accounts"
                ("Id", "UserId", "AccountNumber", "Currency", "Type", "AllowNegativeBalance", "CurrentBalance", "IsActive", "CreatedAtUtc")
            VALUES
                ({0}, {1}, {2}, {3}, {4}, TRUE, 0.00, TRUE, NOW());
            """,
            Guid.NewGuid(),
            Guid.Empty,
            $"SYS-DUP-{Guid.NewGuid():N}"[..24],
            (int)Currency.USD,
            (int)AccountType.SystemSettlement);

        var ex = (await act.Should().ThrowAsync<PostgresException>()).Which;
        ex.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
        ex.ConstraintName.Should().Be("IX_Accounts_Type_Currency");
    }
}
