using CoreBankingLedger.Infrastructure.Persistence.Idempotency;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CoreBankingLedger.Infrastructure.Persistence.Configurations;

public sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
    {
        builder.ToTable("IdempotencyRecords", t =>
        {
            t.HasCheckConstraint(
                "CK_IdempotencyRecords_Key_NotEmpty",
                "\"Key\" <> ''");
            t.HasCheckConstraint(
                "CK_IdempotencyRecords_RequestHash_NotEmpty",
                "\"RequestHash\" <> ''");
            t.HasCheckConstraint(
                "CK_IdempotencyRecords_ExpiresAt_AfterCreatedAt",
                "\"ExpiresAtUtc\" > \"CreatedAtUtc\"");
        });

        builder.HasKey(r => r.Key);

        builder.Property(r => r.Key)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(r => r.RequestPath)
            .IsRequired()
            .HasMaxLength(200);

        builder.Property(r => r.RequestHash)
            .IsRequired()
            .HasMaxLength(64)
            .IsFixedLength();

        builder.Property(r => r.StatusCode)
            .IsRequired(false);

        builder.Property(r => r.ContentType)
            .HasMaxLength(100)
            .IsRequired(false);

        builder.Property(r => r.ResponseBody)
            .HasColumnType("text")
            .IsRequired(false);

        builder.Property(r => r.CreatedAtUtc)
            .IsRequired()
            .HasDefaultValueSql("NOW()");

        builder.Property(r => r.ExpiresAtUtc)
            .IsRequired();

        builder.HasIndex(r => r.ExpiresAtUtc);
    }
}
