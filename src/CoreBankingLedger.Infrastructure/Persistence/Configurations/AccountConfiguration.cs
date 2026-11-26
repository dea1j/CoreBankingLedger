using CoreBankingLedger.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CoreBankingLedger.Infrastructure.Persistence.Configurations;

public class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    public void Configure(EntityTypeBuilder<Account> builder)
    {
        builder.ToTable("Accounts");

        builder.HasKey(a => a.Id);
        
        builder.Property(a => a.RowVersion)
            .IsRowVersion()
            .IsConcurrencyToken();
        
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
        
        builder.HasMany(a => a.LedgerEntries)
            .WithOne(l => l.Account)
            .HasForeignKey(l => l.AccountId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}