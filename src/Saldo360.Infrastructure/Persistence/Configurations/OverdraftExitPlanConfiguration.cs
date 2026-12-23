using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Common;

namespace Saldo360.Infrastructure.Persistence.Configurations;

internal sealed class OverdraftExitPlanConfiguration : IEntityTypeConfiguration<OverdraftExitPlan>
{
    public void Configure(EntityTypeBuilder<OverdraftExitPlan> builder)
    {
        builder.ToTable("overdraft_exit_plans", table =>
        {
            table.HasCheckConstraint("ck_overdraft_exit_plans_months", "extract(day from start_month) = 1 AND extract(day from exit_month) = 1 AND exit_month > start_month");
            table.HasCheckConstraint("ck_overdraft_exit_plans_money", $"monthly_reduction > 0 AND monthly_reduction < {Money.Limit} AND (interest_saved IS NULL OR abs(interest_saved) < {Money.Limit})");
            table.HasCheckConstraint("ck_overdraft_exit_plans_basis", "basis IN ('Targets','Known')");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.StartMonth).HasColumnType("date");
        builder.Property(x => x.ExitMonth).HasColumnType("date");
        builder.Property(x => x.MonthlyReduction).HasColumnType("numeric");
        builder.Property(x => x.InterestSaved).HasColumnType("numeric");
        builder.Property(x => x.PlannedClosings).HasColumnType("numeric[]");
        builder.Property(x => x.Basis).HasMaxLength(OverdraftExitPlan.BasisMaxLength);
        builder.HasIndex(x => new { x.WorkspaceId, x.AccountId }).IsUnique().HasFilter("ended_at IS NULL");
        builder.HasOne<FinancialAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
