using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

namespace CoreBankingLedger.Integration.Tests.Persistence;

public class EfCoreSchemaHardeningTests
{
    private static BankingDbContext CreateNpgsqlModelContext()
    {
        var options = new DbContextOptionsBuilder<BankingDbContext>()
            .UseNpgsql()
            .Options;

        return new BankingDbContext(options);
    }

    [Fact]
    public void AccountConfiguration_ShouldMapTypeAllowNegativeBalanceFilteredIndexCheckConstraintAndBackingField()
    {
        using var context = CreateNpgsqlModelContext();

        var designTimeModel = context.GetService<IDesignTimeModel>().Model;
        var entityType = designTimeModel.FindEntityType(typeof(Account));
        Assert.NotNull(entityType);

        var table = StoreObjectIdentifier.Table("Accounts", entityType.GetSchema());

        var typeProperty = entityType.FindProperty(nameof(Account.Type));
        Assert.NotNull(typeProperty);
        typeProperty.IsNullable.Should().BeFalse();
        typeProperty.ClrType.Should().Be(typeof(AccountType));
        typeProperty.GetColumnType(table).Should().Be("integer");

        var allowNegativeBalanceProperty = entityType.FindProperty(nameof(Account.AllowNegativeBalance));
        Assert.NotNull(allowNegativeBalanceProperty);
        allowNegativeBalanceProperty.IsNullable.Should().BeFalse();
        allowNegativeBalanceProperty.ClrType.Should().Be(typeof(bool));
        allowNegativeBalanceProperty.GetDefaultValue().Should().Be(false);

        var accountNumberIndex = entityType.GetIndexes()
            .SingleOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(Account.AccountNumber) }));
        Assert.NotNull(accountNumberIndex);
        accountNumberIndex.IsUnique.Should().BeTrue();

        var filteredSystemAccountIndex = entityType.GetIndexes()
            .SingleOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(Account.Type), nameof(Account.Currency) }));
        Assert.NotNull(filteredSystemAccountIndex);
        filteredSystemAccountIndex.IsUnique.Should().BeTrue();
        filteredSystemAccountIndex.GetFilter().Should().Be("\"Type\" <> 1");

        var ledgerEntriesNavigation = entityType.FindNavigation(nameof(Account.LedgerEntries));
        Assert.NotNull(ledgerEntriesNavigation);
        ledgerEntriesNavigation.GetPropertyAccessMode().Should().Be(PropertyAccessMode.Field);
        Assert.NotNull(ledgerEntriesNavigation.FieldInfo);
        ledgerEntriesNavigation.FieldInfo.Name.Should().Be("_ledgerEntries");

        var runtimeNavigation = context.Model.FindEntityType(typeof(Account))?.FindNavigation(nameof(Account.LedgerEntries));
        Assert.NotNull(runtimeNavigation);
        runtimeNavigation.GetPropertyAccessMode().Should().Be(PropertyAccessMode.Field);

        var checkConstraint = entityType.GetCheckConstraints()
            .SingleOrDefault(c => c.Name == "CK_Accounts_Balance_NonNegative");
        Assert.NotNull(checkConstraint);
        checkConstraint.Sql.Should().Be("\"AllowNegativeBalance\" = TRUE OR \"CurrentBalance\" >= 0");
    }

    [Fact]
    public void TransactionConfiguration_ShouldMapCheckConstraintBackingFieldJsonbMetadataAndUniqueReference()
    {
        using var context = CreateNpgsqlModelContext();

        var designTimeModel = context.GetService<IDesignTimeModel>().Model;
        var entityType = designTimeModel.FindEntityType(typeof(Transaction));
        Assert.NotNull(entityType);

        var table = StoreObjectIdentifier.Table("Transactions", entityType.GetSchema());

        var metadataProperty = entityType.FindProperty(nameof(Transaction.Metadata));
        Assert.NotNull(metadataProperty);
        metadataProperty.GetColumnType(table).Should().Be("jsonb");

        var referenceIndex = entityType.GetIndexes()
            .SingleOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(Transaction.Reference) }));
        Assert.NotNull(referenceIndex);
        referenceIndex.IsUnique.Should().BeTrue();

        var ledgerEntriesNavigation = entityType.FindNavigation(nameof(Transaction.LedgerEntries));
        Assert.NotNull(ledgerEntriesNavigation);
        ledgerEntriesNavigation.GetPropertyAccessMode().Should().Be(PropertyAccessMode.Field);
        Assert.NotNull(ledgerEntriesNavigation.FieldInfo);
        ledgerEntriesNavigation.FieldInfo.Name.Should().Be("_ledgerEntries");

        var runtimeNavigation = context.Model.FindEntityType(typeof(Transaction))?.FindNavigation(nameof(Transaction.LedgerEntries));
        Assert.NotNull(runtimeNavigation);
        runtimeNavigation.GetPropertyAccessMode().Should().Be(PropertyAccessMode.Field);

        var checkConstraint = entityType.GetCheckConstraints()
            .SingleOrDefault(c => c.Name == "CK_Transactions_Amount_Positive");
        Assert.NotNull(checkConstraint);
        checkConstraint.Sql.Should().Be("\"Amount\" > 0");
    }

    [Fact]
    public void LedgerEntryConfiguration_ShouldMapIdentitySequenceIndexesCheckConstraintAndOmitUpdatedAtUtc()
    {
        using var context = CreateNpgsqlModelContext();

        var designTimeModel = context.GetService<IDesignTimeModel>().Model;
        var entityType = designTimeModel.FindEntityType(typeof(LedgerEntry));
        Assert.NotNull(entityType);

        entityType.FindProperty("UpdatedAtUtc").Should().BeNull();

        var sequenceProperty = entityType.FindProperty(nameof(LedgerEntry.SequenceNumber));
        Assert.NotNull(sequenceProperty);
        sequenceProperty.IsNullable.Should().BeFalse();
        sequenceProperty.ValueGenerated.Should().Be(ValueGenerated.OnAdd);
        sequenceProperty.GetValueGenerationStrategy().Should().Be(NpgsqlValueGenerationStrategy.IdentityByDefaultColumn);

        var sequenceUniqueIndex = entityType.GetIndexes()
            .SingleOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(LedgerEntry.SequenceNumber) }));
        Assert.NotNull(sequenceUniqueIndex);
        sequenceUniqueIndex.IsUnique.Should().BeTrue();

        var cursorIndex = entityType.GetIndexes()
            .SingleOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(LedgerEntry.AccountId), nameof(LedgerEntry.SequenceNumber) }));
        Assert.NotNull(cursorIndex);
        cursorIndex.IsUnique.Should().BeFalse();

        var checkConstraint = entityType.GetCheckConstraints()
            .SingleOrDefault(c => c.Name == "CK_LedgerEntries_Amount_NonZero");
        Assert.NotNull(checkConstraint);
        checkConstraint.Sql.Should().Be("\"Amount\" <> 0");
    }

    [Fact]
    public void BankingDbContextFactory_WhenEnvironmentVariableIsNotSet_ShouldCreateNpgsqlContextCleanly()
    {
        var previousValue = Environment.GetEnvironmentVariable(BankingDbContextFactory.ConnectionStringEnvironmentVariable);

        try
        {
            Environment.SetEnvironmentVariable(BankingDbContextFactory.ConnectionStringEnvironmentVariable, null);

            var factory = new BankingDbContextFactory();
            using var context = factory.CreateDbContext(Array.Empty<string>());

            context.Should().NotBeNull();
            context.Database.ProviderName.Should().Be("Npgsql.EntityFrameworkCore.PostgreSQL");
            context.Model.FindEntityType(typeof(Account)).Should().NotBeNull();
            context.Model.FindEntityType(typeof(Transaction)).Should().NotBeNull();
            context.Model.FindEntityType(typeof(LedgerEntry)).Should().NotBeNull();
            context.Database.GetMigrations().Should().ContainSingle(m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));
        }
        finally
        {
            Environment.SetEnvironmentVariable(BankingDbContextFactory.ConnectionStringEnvironmentVariable, previousValue);
        }
    }
}
