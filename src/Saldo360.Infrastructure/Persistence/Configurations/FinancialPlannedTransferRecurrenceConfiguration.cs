using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Common;
using Saldo360.Domain.Transfers;
using Saldo360.Domain.Workspaces;

namespace Saldo360.Infrastructure.Persistence.Configurations;

internal sealed class FinancialPlannedTransferRecurrenceConfiguration : IEntityTypeConfiguration<FinancialPlannedTransferRecurrence>
{
    public void Configure(EntityTypeBuilder<FinancialPlannedTransferRecurrence> builder)
    {
        builder.ToTable("financial_planned_transfer_recurrences", table =>
        {
            table.HasCheckConstraint("ck_planned_transfer_recurrences_distinct_accounts", "source_account_id <> destination_account_id");
            table.HasCheckConstraint("ck_planned_transfer_recurrences_amount", $"amount > 0 AND scale(amount) <= {Money.MaxScale} AND amount < {Money.Limit}");
            table.HasCheckConstraint("ck_planned_transfer_recurrences_description", "btrim(description) <> ''");
            table.HasCheckConstraint("ck_planned_transfer_recurrences_ended", "(ended_at IS NULL) = (ended_by_user_id IS NULL)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Amount).HasColumnType("numeric");
        builder.Property(x => x.FirstDate).HasColumnType("date");
        builder.Property(x => x.Description).HasMaxLength(FinancialPlannedTransfer.DescriptionMaxLength).IsRequired();
        builder.HasOne<FinancialWorkspace>().WithMany().HasForeignKey(x => x.WorkspaceId).HasConstraintName("fk_planned_transfer_recurrences_workspace").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FinancialAccount>().WithMany().HasForeignKey(x => new { x.WorkspaceId, x.SourceAccountId }).HasPrincipalKey(a => new { a.WorkspaceId, a.Id })
            .HasConstraintName("fk_planned_transfer_recurrences_source").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FinancialAccount>().WithMany().HasForeignKey(x => new { x.WorkspaceId, x.DestinationAccountId }).HasPrincipalKey(a => new { a.WorkspaceId, a.Id })
            .HasConstraintName("fk_planned_transfer_recurrences_destination").OnDelete(DeleteBehavior.Restrict);
        // O mesmo pedido enviado duas vezes não cria duas regras.
        builder.HasIndex(x => new { x.WorkspaceId, x.SourceAccountId, x.DestinationAccountId, x.Amount, x.FirstDate }).IsUnique().HasFilter("ended_at IS NULL").HasDatabaseName("ux_planned_transfer_recurrences_active");
        builder.HasIndex(x => new { x.WorkspaceId, x.DestinationAccountId }).HasDatabaseName("ix_planned_transfer_recurrences_destination");
    }
}
