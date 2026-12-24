using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Saldo360.Domain.NetWorth;
using Saldo360.Domain.Workspaces;

namespace Saldo360.Infrastructure.Persistence.Configurations;

internal sealed class FinancialAssetConfiguration : IEntityTypeConfiguration<FinancialAsset>
{
    public void Configure(EntityTypeBuilder<FinancialAsset> builder)
    {
        builder.ToTable("financial_assets", table => table.HasCheckConstraint("ck_financial_assets_name_not_blank", "btrim(name) <> ''"));
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Name).HasMaxLength(FinancialAsset.NameMaxLength).IsRequired();
        builder.Property(item => item.Type).HasConversion<string>().HasMaxLength(16);
        builder.HasAlternateKey(item => new { item.WorkspaceId, item.Id });
        builder.HasOne<FinancialWorkspace>().WithMany().HasForeignKey(item => item.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class FinancialAssetValuationConfiguration : IEntityTypeConfiguration<FinancialAssetValuation>
{
    public void Configure(EntityTypeBuilder<FinancialAssetValuation> builder)
    {
        builder.ToTable("financial_asset_valuations", table => table.HasCheckConstraint("ck_financial_asset_valuations_amount", "amount >= 0"));
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Amount).HasPrecision(18, 2);
        builder.Property(item => item.ReferenceDate).HasColumnType("date");
        builder.HasIndex(item => new { item.WorkspaceId, item.AssetId, item.ReferenceDate }).IsUnique();
        builder.HasOne<FinancialAsset>().WithMany().HasForeignKey(item => new { item.WorkspaceId, item.AssetId })
            .HasPrincipalKey(asset => new { asset.WorkspaceId, asset.Id }).HasConstraintName("fk_financial_asset_valuations_asset_same_workspace").OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class FinancialNetWorthSnapshotConfiguration : IEntityTypeConfiguration<FinancialNetWorthSnapshot>
{
    public void Configure(EntityTypeBuilder<FinancialNetWorthSnapshot> builder)
    {
        builder.ToTable("financial_net_worth_snapshots", table =>
        {
            table.HasCheckConstraint("ck_financial_net_worth_snapshots_amounts", "assets >= 0 AND liabilities >= 0");
            table.HasCheckConstraint("ck_financial_net_worth_snapshots_month", "competence = date_trunc('month', reference_date)::date");
        });
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Competence).HasColumnType("date");
        builder.Property(item => item.ReferenceDate).HasColumnType("date");
        builder.Property(item => item.Assets).HasPrecision(18, 2);
        builder.Property(item => item.Liabilities).HasPrecision(18, 2);
        builder.Property(item => item.Lines).HasColumnType("jsonb");
        builder.Property(item => item.Reasons).HasColumnType("jsonb");
        builder.HasIndex(item => new { item.WorkspaceId, item.Competence }).IsUnique();
        builder.HasOne<FinancialWorkspace>().WithMany().HasForeignKey(item => item.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
    }
}
