using CoreBankingLedger.Domain.Entities;
using CoreBankingLedger.Domain.Enums;
using CoreBankingLedger.Infrastructure.Persistence;
using CoreBankingLedger.Infrastructure.Persistence.Idempotency;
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

        var actorIdProperty = entityType.FindProperty(nameof(Transaction.ActorId));
        Assert.NotNull(actorIdProperty);
        actorIdProperty.IsNullable.Should().BeTrue();
        actorIdProperty.GetMaxLength().Should().Be(128);

        var correlationIdProperty = entityType.FindProperty(nameof(Transaction.CorrelationId));
        Assert.NotNull(correlationIdProperty);
        correlationIdProperty.IsNullable.Should().BeTrue();
        correlationIdProperty.GetMaxLength().Should().Be(128);

        var actorIdIndex = entityType.GetIndexes()
            .SingleOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(Transaction.ActorId) }));
        Assert.NotNull(actorIdIndex);
        actorIdIndex.IsUnique.Should().BeFalse();

        var correlationIdIndex = entityType.GetIndexes()
            .SingleOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(Transaction.CorrelationId) }));
        Assert.NotNull(correlationIdIndex);
        correlationIdIndex.IsUnique.Should().BeFalse();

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
    public void IdempotencyRecordConfiguration_ShouldMapKeyHashExpiryIndexAndCheckConstraints()
    {
        using var context = CreateNpgsqlModelContext();

        var designTimeModel = context.GetService<IDesignTimeModel>().Model;
        var entityType = designTimeModel.FindEntityType(typeof(IdempotencyRecord));
        Assert.NotNull(entityType);

        var table = StoreObjectIdentifier.Table("IdempotencyRecords", entityType.GetSchema());

        var primaryKey = entityType.FindPrimaryKey();
        Assert.NotNull(primaryKey);
        primaryKey.Properties.Select(p => p.Name).Should().Equal(nameof(IdempotencyRecord.Key));

        var keyProperty = entityType.FindProperty(nameof(IdempotencyRecord.Key));
        Assert.NotNull(keyProperty);
        keyProperty.IsNullable.Should().BeFalse();
        keyProperty.GetMaxLength().Should().Be(100);

        var requestPathProperty = entityType.FindProperty(nameof(IdempotencyRecord.RequestPath));
        Assert.NotNull(requestPathProperty);
        requestPathProperty.IsNullable.Should().BeFalse();
        requestPathProperty.GetMaxLength().Should().Be(200);

        var requestHashProperty = entityType.FindProperty(nameof(IdempotencyRecord.RequestHash));
        Assert.NotNull(requestHashProperty);
        requestHashProperty.IsNullable.Should().BeFalse();
        requestHashProperty.GetMaxLength().Should().Be(64);
        requestHashProperty.IsFixedLength().Should().BeTrue();
        requestHashProperty.GetColumnType(table).Should().Be("character(64)");

        var statusCodeProperty = entityType.FindProperty(nameof(IdempotencyRecord.StatusCode));
        Assert.NotNull(statusCodeProperty);
        statusCodeProperty.IsNullable.Should().BeTrue();

        var contentTypeProperty = entityType.FindProperty(nameof(IdempotencyRecord.ContentType));
        Assert.NotNull(contentTypeProperty);
        contentTypeProperty.IsNullable.Should().BeTrue();
        contentTypeProperty.GetMaxLength().Should().Be(100);

        var responseBodyProperty = entityType.FindProperty(nameof(IdempotencyRecord.ResponseBody));
        Assert.NotNull(responseBodyProperty);
        responseBodyProperty.IsNullable.Should().BeTrue();
        responseBodyProperty.GetColumnType(table).Should().Be("text");

        var expiresAtIndex = entityType.GetIndexes()
            .SingleOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(IdempotencyRecord.ExpiresAtUtc) }));
        Assert.NotNull(expiresAtIndex);
        expiresAtIndex.IsUnique.Should().BeFalse();

        var checkConstraints = entityType.GetCheckConstraints().ToDictionary(c => c.Name!, c => c.Sql);
        checkConstraints.Should().ContainKey("CK_IdempotencyRecords_Key_NotEmpty")
            .WhoseValue.Should().Be("\"Key\" <> ''");
        checkConstraints.Should().ContainKey("CK_IdempotencyRecords_RequestHash_NotEmpty")
            .WhoseValue.Should().Be("\"RequestHash\" <> ''");
        checkConstraints.Should().ContainKey("CK_IdempotencyRecords_ExpiresAt_AfterCreatedAt")
            .WhoseValue.Should().Be("\"ExpiresAtUtc\" > \"CreatedAtUtc\"");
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
            context.Model.FindEntityType(typeof(IdempotencyRecord)).Should().NotBeNull();
            context.Database.GetMigrations().Should().ContainSingle(m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));
            context.Database.GetMigrations().Should().ContainSingle(m => m.EndsWith("_AddIdempotencyRecords", StringComparison.Ordinal));
            context.Database.GetMigrations().Should().ContainSingle(m => m.EndsWith("_AddTransactionAuditContext", StringComparison.Ordinal));
        }
        finally
        {
            Environment.SetEnvironmentVariable(BankingDbContextFactory.ConnectionStringEnvironmentVariable, previousValue);
        }
    }
}
