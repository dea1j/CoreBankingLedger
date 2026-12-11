using CoreBankingLedger.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CoreBankingLedger.Infrastructure.Persistence.Configurations;

public class LedgerEntryConfiguration : IEntityTypeConfiguration<LedgerEntry>
{
    public void Configure(EntityTypeBuilder<LedgerEntry> builder)
    {
        builder.ToTable("LedgerEntries", t =>
            t.HasCheckConstraint(
                "CK_LedgerEntries_Amount_NonZero",
                "\"Amount\" <> 0"));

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
            .UseIdentityByDefaultColumn();

        builder.HasIndex(l => l.SequenceNumber)
            .IsUnique();

        builder.Property(l => l.CreatedAtUtc)
            .IsRequired()
            .HasDefaultValueSql("NOW()");

        builder.HasIndex(l => new { l.AccountId, l.CreatedAtUtc });

        builder.HasIndex(l => new { l.AccountId, l.SequenceNumber });

        builder.HasIndex(l => l.TransactionId);
    }
}