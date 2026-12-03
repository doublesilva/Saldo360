using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Saldo360.Domain.Workspaces;

namespace Saldo360.Infrastructure.Pluggy;

// O checkpoint e os efeitos financeiros são confirmados na mesma transação.
internal sealed record PluggyRecoveryCheckpoint(Guid WorkspaceId, Guid JobId, Guid RequestedByUserId,
    DateTimeOffset StartedAt, DateTimeOffset CompletedAt, string Summary);

internal sealed class PluggyRecoveryCheckpointConfiguration : IEntityTypeConfiguration<PluggyRecoveryCheckpoint>
{
    public void Configure(EntityTypeBuilder<PluggyRecoveryCheckpoint> builder)
    {
        builder.ToTable("pluggy_recovery_checkpoints");
        builder.HasKey(checkpoint => new { checkpoint.WorkspaceId, checkpoint.JobId });
        builder.HasOne<FinancialWorkspace>().WithMany().HasForeignKey(checkpoint => checkpoint.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(checkpoint => checkpoint.Summary).HasColumnType("jsonb");
    }
}
