
using CoreBankingLedger.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CoreBankingLedger.Infrastructure.Persistence.Configurations;

public class TransactionConfiguration : IEntityTypeConfiguration<Transaction>
{
    public void Configure(EntityTypeBuilder<Transaction> builder)
    {
        builder.ToTable("Transactions", t =>
            t.HasCheckConstraint(
                "CK_Transactions_Amount_Positive",
                "\"Amount\" > 0"));

        builder.HasKey(t => t.Id);

        builder.Property(t => t.Reference)
            .IsRequired()
            .HasMaxLength(100);

        builder.HasIndex(t => t.Reference)
            .IsUnique();

        builder.Property(t => t.Type)
            .IsRequired()
            .HasConversion<int>();

        builder.Property(t => t.Amount)
            .HasColumnType("decimal(18,2)")
            .IsRequired();

        builder.Property(t => t.Currency)
            .IsRequired()
            .HasConversion<int>();

        builder.Property(t => t.Description)
            .HasMaxLength(500)
            .IsRequired(false);

        builder.Property(t => t.Metadata)
            .HasColumnType("jsonb")
            .IsRequired(false);

        builder.Property(t => t.ActorId)
            .HasMaxLength(128)
            .IsRequired(false);

        builder.HasIndex(t => t.ActorId);

        builder.Property(t => t.CorrelationId)
            .HasMaxLength(128)
            .IsRequired(false);

        builder.HasIndex(t => t.CorrelationId);

        builder.Property(t => t.ProcessedAtUtc)
            .IsRequired();

        builder.Property(t => t.CreatedAtUtc)
            .IsRequired()
            .HasDefaultValueSql("NOW()");

        builder.HasIndex(t => t.ProcessedAtUtc);

        builder.HasIndex(t => new { t.Type, t.ProcessedAtUtc });

        // Only reversal transactions have an OriginalTransactionId.
        // PostgreSQL allows only one reversal for each original transaction.
        builder.Property(t => t.OriginalTransactionId)
            .IsRequired(false);

        builder.HasIndex(t => t.OriginalTransactionId)
            .IsUnique()
            .HasFilter("\"OriginalTransactionId\" IS NOT NULL");

        builder.Navigation(t => t.LedgerEntries)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasMany(t => t.LedgerEntries)
            .WithOne(l => l.Transaction)
            .HasForeignKey(l => l.TransactionId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
