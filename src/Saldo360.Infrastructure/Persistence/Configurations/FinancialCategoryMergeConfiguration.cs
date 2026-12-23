using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Saldo360.Domain.Categories;

namespace Saldo360.Infrastructure.Persistence.Configurations;

internal sealed class FinancialCategoryMergeConfiguration : IEntityTypeConfiguration<FinancialCategoryMerge>
{
    public void Configure(EntityTypeBuilder<FinancialCategoryMerge> builder)
    {
        builder.ToTable("financial_category_merges", table =>
        {
            table.HasCheckConstraint("ck_financial_category_merges_distinct", "source_category_id <> target_category_id");
            table.HasCheckConstraint("ck_financial_category_merges_undone", "(undone_at IS NULL) = (undone_by_user_id IS NULL)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        // Uma categoria só pode estar junta a UMA outra por vez.
        builder.HasIndex(x => x.SourceCategoryId).IsUnique().HasFilter("undone_at IS NULL").HasDatabaseName("ux_financial_category_merges_active_source");
        builder.HasIndex(x => new { x.WorkspaceId, x.TargetCategoryId });
        builder.HasOne<FinancialCategory>().WithMany().HasForeignKey(x => x.SourceCategoryId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_financial_category_merges_source");
        builder.HasOne<FinancialCategory>().WithMany().HasForeignKey(x => x.TargetCategoryId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_financial_category_merges_target");
    }
}

internal sealed class FinancialCategoryMergeItemConfiguration : IEntityTypeConfiguration<FinancialCategoryMergeItem>
{
    public void Configure(EntityTypeBuilder<FinancialCategoryMergeItem> builder)
    {
        builder.ToTable("financial_category_merge_items");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Slot).HasMaxLength(FinancialCategoryMergeItem.SlotMaxLength);
        builder.Property(x => x.RemovedRow).HasColumnType("jsonb");
        builder.HasIndex(x => new { x.MergeId, x.Slot, x.RecordId }).IsUnique();
        builder.HasOne<FinancialCategoryMerge>().WithMany().HasForeignKey(x => x.MergeId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_financial_category_merge_items_merge");
    }
}
