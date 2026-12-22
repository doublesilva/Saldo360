using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saldo360.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTelegramSummary : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "telegram_summary_subscriptions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    challenge_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    code_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    challenge_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    code_attempts = table.Column<int>(type: "integer", nullable: false),
                    protected_chat_id = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    frequency = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    weekday = table.Column<int>(type: "integer", nullable: true),
                    day_of_month = table.Column<int>(type: "integer", nullable: true),
                    minute_of_day = table.Column<int>(type: "integer", nullable: false),
                    consented_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    consent_version = table.Column<int>(type: "integer", nullable: true),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_reason = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    next_run_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_telegram_summary_subscriptions", x => x.id);
                    table.CheckConstraint("ck_telegram_summary_subscriptions_chat", "(status IN ('AwaitingApproval','Active')) = (protected_chat_id IS NOT NULL)");
                    table.CheckConstraint("ck_telegram_summary_subscriptions_consent", "(status = 'Active') = (consented_at IS NOT NULL AND consent_version IS NOT NULL AND next_run_at IS NOT NULL)");
                    table.CheckConstraint("ck_telegram_summary_subscriptions_schedule", "minute_of_day BETWEEN 0 AND 1439 AND ((frequency = 'Daily' AND weekday IS NULL AND day_of_month IS NULL) OR (frequency = 'Weekly' AND weekday IS NOT NULL AND weekday BETWEEN 0 AND 6 AND day_of_month IS NULL) OR (frequency = 'Monthly' AND weekday IS NULL AND day_of_month IS NOT NULL AND day_of_month BETWEEN 1 AND 28))");
                    table.CheckConstraint("ck_telegram_summary_subscriptions_status", "status IN ('AwaitingChat','AwaitingApproval','Active','Revoked')");
                    table.ForeignKey(
                        name: "fk_telegram_summary_subscriptions_application_users_user_id",
                        column: x => x.user_id,
                        principalTable: "application_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_telegram_summary_subscriptions_financial_workspaces_workspa",
                        column: x => x.workspace_id,
                        principalTable: "financial_workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "telegram_summary_deliveries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subscription_id = table.Column<Guid>(type: "uuid", nullable: false),
                    due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    content_version = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    diagnostic = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_telegram_summary_deliveries", x => x.id);
                    table.CheckConstraint("ck_telegram_summary_deliveries_pending", "(status = 'Pending') = (next_attempt_at IS NOT NULL)");
                    table.CheckConstraint("ck_telegram_summary_deliveries_status", "status IN ('Pending','Sending','Sent','Failed','Uncertain','Cancelled')");
                    table.ForeignKey(
                        name: "fk_telegram_summary_deliveries_financial_workspaces_workspace_",
                        column: x => x.workspace_id,
                        principalTable: "financial_workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_telegram_summary_deliveries_telegram_summary_subscriptions_",
                        column: x => x.subscription_id,
                        principalTable: "telegram_summary_subscriptions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_telegram_summary_deliveries_status_next_attempt_at",
                table: "telegram_summary_deliveries",
                columns: new[] { "status", "next_attempt_at" });

            migrationBuilder.CreateIndex(
                name: "ix_telegram_summary_deliveries_subscription_id_due_at_content_",
                table: "telegram_summary_deliveries",
                columns: new[] { "subscription_id", "due_at", "content_version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_telegram_summary_deliveries_workspace_id",
                table: "telegram_summary_deliveries",
                column: "workspace_id");

            migrationBuilder.CreateIndex(
                name: "ix_telegram_summary_subscriptions_challenge_hash",
                table: "telegram_summary_subscriptions",
                column: "challenge_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_telegram_summary_subscriptions_next_run_at",
                table: "telegram_summary_subscriptions",
                column: "next_run_at");

            migrationBuilder.CreateIndex(
                name: "ix_telegram_summary_subscriptions_user_id",
                table: "telegram_summary_subscriptions",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_telegram_summary_subscriptions_workspace_id",
                table: "telegram_summary_subscriptions",
                column: "workspace_id",
                unique: true);

            // Mesma trava das demais tabelas do orçamento: uma gravação iniciada antes de "zerar orçamento" não deixa sobras.
            foreach (var table in new[] { "telegram_summary_subscriptions", "telegram_summary_deliveries" })
                migrationBuilder.Sql($"CREATE TRIGGER saldo360_financial_write_guard BEFORE INSERT OR UPDATE OR DELETE ON {table} FOR EACH ROW EXECUTE FUNCTION saldo360_financial_write_guard();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "telegram_summary_deliveries");

            migrationBuilder.DropTable(
                name: "telegram_summary_subscriptions");
        }
    }
}
