using CoreBankingLedger.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CoreBankingLedger.Infrastructure.Persistence.Configurations;

public class LedgerEntryConfiguration : IEntityTypeConfiguration<LedgerEntry>
{
    public void Configure(EntityTypeBuilder<LedgerEntry> builder)
    {
        builder.ToTable("LedgerEntries");

        builder.HasKey(l => l.Id);

        builder.Property(l => l.TransactionId)
            .IsRequired();

        builder.Property(l => l.AccountId)
            .IsRequired();

        builder.Property(l => l.Amount)
            .HasColumnType("decimal(18,2)")
            .IsRequired();

        builder.Property(l => l.BalanceAfter)
            .HasColumnType("decimal(18,2)")
            .IsRequired();

        builder.Property(l => l.SequenceNumber)
            .IsRequired()
            .ValueGeneratedOnAdd();

        builder.Property(l => l.CreatedAtUtc)
            .IsRequired()
            .HasDefaultValueSql("NOW()");

        builder.HasIndex(l => new { l.AccountId, l.CreatedAtUtc });

        builder.HasIndex(l => l.TransactionId);
    }
}