using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Saldo360.Domain.Notifications;
using Saldo360.Domain.Users;
using Saldo360.Domain.Workspaces;

namespace Saldo360.Infrastructure.Persistence.Configurations;

internal sealed class TelegramSummarySubscriptionConfiguration : IEntityTypeConfiguration<TelegramSummarySubscription>
{
    public void Configure(EntityTypeBuilder<TelegramSummarySubscription> b)
    {
        b.ToTable("telegram_summary_subscriptions", t =>
        {
            t.HasCheckConstraint("ck_telegram_summary_subscriptions_status", "status IN ('AwaitingChat','AwaitingApproval','Active','Revoked')");
            // Sem consentimento registrado não há vínculo ativo; cancelado, a conversa não fica guardada.
            t.HasCheckConstraint("ck_telegram_summary_subscriptions_consent", "(status = 'Active') = (consented_at IS NOT NULL AND consent_version IS NOT NULL AND next_run_at IS NOT NULL)");
            t.HasCheckConstraint("ck_telegram_summary_subscriptions_chat", "(status IN ('AwaitingApproval','Active')) = (protected_chat_id IS NOT NULL)");
            // Valores têm consentimento próprio, completo ou ausente, e só num vínculo ativo.
            t.HasCheckConstraint("ck_telegram_summary_subscriptions_values", "num_nonnulls(values_indicators, values_account_id, values_consented_at, values_consent_version) IN (0, 4) AND (values_indicators IS NULL OR status = 'Active')");
            t.HasCheckConstraint("ck_telegram_summary_subscriptions_schedule",
                "minute_of_day BETWEEN 0 AND 1439 AND ((frequency = 'Daily' AND weekday IS NULL AND day_of_month IS NULL) OR (frequency = 'Weekly' AND weekday IS NOT NULL AND weekday BETWEEN 0 AND 6 AND day_of_month IS NULL) OR (frequency = 'Monthly' AND weekday IS NULL AND day_of_month IS NOT NULL AND day_of_month BETWEEN 1 AND 28))");
        });
        b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Version).IsRowVersion();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Frequency).HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.RevokedReason).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ChallengeHash).HasMaxLength(64);
        b.Property(x => x.CodeHash).HasMaxLength(64);
        b.Property(x => x.ProtectedChatId).HasMaxLength(1024);
        b.Property(x => x.ValuesIndicators).HasMaxLength(120);
        b.Ignore(x => x.Schedule);
        b.Ignore(x => x.Indicators);
        b.HasIndex(x => x.WorkspaceId).IsUnique();
        b.HasIndex(x => x.ChallengeHash).IsUnique();
        b.HasIndex(x => x.NextRunAt);
        b.HasOne<FinancialWorkspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class TelegramSummaryDeliveryConfiguration : IEntityTypeConfiguration<TelegramSummaryDelivery>
{
    public void Configure(EntityTypeBuilder<TelegramSummaryDelivery> b)
    {
        b.ToTable("telegram_summary_deliveries", t =>
        {
            t.HasCheckConstraint("ck_telegram_summary_deliveries_status", "status IN ('Pending','Sending','Sent','Failed','Uncertain','Cancelled')");
            t.HasCheckConstraint("ck_telegram_summary_deliveries_pending", "(status = 'Pending') = (next_attempt_at IS NOT NULL)");
        });
        b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Version).IsRowVersion();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(12);
        b.Property(x => x.Diagnostic).HasMaxLength(TelegramSummaryDelivery.DiagnosticMaxLength);
        b.HasIndex(x => new { x.SubscriptionId, x.DueAt, x.ContentVersion }).IsUnique();
        b.HasIndex(x => new { x.Status, x.NextAttemptAt });
        b.HasOne<FinancialWorkspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TelegramSummarySubscription>().WithMany().HasForeignKey(x => x.SubscriptionId).OnDelete(DeleteBehavior.Restrict);
    }
}
