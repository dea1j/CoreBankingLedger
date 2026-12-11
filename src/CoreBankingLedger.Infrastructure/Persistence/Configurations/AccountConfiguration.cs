using CoreBankingLedger.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CoreBankingLedger.Infrastructure.Persistence.Configurations;

public class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    public void Configure(EntityTypeBuilder<Account> builder)
    {
        builder.ToTable("Accounts", t =>
            t.HasCheckConstraint(
                "CK_Accounts_Balance_NonNegative",
                "\"AllowNegativeBalance\" = TRUE OR \"CurrentBalance\" >= 0"));

        builder.HasKey(a => a.Id);

        builder.Property(a => a.Version)
            .IsRowVersion();

        builder.Property(a => a.UserId)
            .IsRequired();

        builder.Property(a => a.AccountNumber)
            .IsRequired()
            .HasMaxLength(50);

        builder.HasIndex(a => a.AccountNumber)
            .IsUnique();

        builder.HasIndex(a => new { a.UserId, a.Currency });

        builder.Property(a => a.Currency)
            .IsRequired()
            .HasConversion<int>();

        builder.Property(a => a.Type)
            .IsRequired()
            .HasConversion<int>();

        builder.Property(a => a.AllowNegativeBalance)
            .IsRequired()
            .HasDefaultValue(false);

        builder.HasIndex(a => new { a.Type, a.Currency })
            .IsUnique()
            .HasFilter("\"Type\" <> 1");

        builder.Property(a => a.CurrentBalance)
            .HasColumnType("decimal(18,2)")
            .IsRequired();

        builder.Property(a => a.IsActive)
            .IsRequired()
            .HasDefaultValue(true);

        builder.Property(a => a.CreatedAtUtc)
            .IsRequired()
            .HasDefaultValueSql("NOW()");

        builder.Property(a => a.UpdatedAtUtc)
            .IsRequired(false);

        builder.Navigation(a => a.LedgerEntries)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasMany(a => a.LedgerEntries)
            .WithOne(l => l.Account)
            .HasForeignKey(l => l.AccountId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}