using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saldo360.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlannedTransferRecurrences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "plan_line_id",
                table: "financial_planned_transfers",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "recurrence_id",
                table: "financial_planned_transfers",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "financial_planned_transfer_recurrences",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    destination_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<decimal>(type: "numeric", nullable: false),
                    first_date = table.Column<DateOnly>(type: "date", nullable: false),
                    description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ended_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_financial_planned_transfer_recurrences", x => x.id);
                    table.CheckConstraint("ck_planned_transfer_recurrences_amount", "amount > 0 AND scale(amount) <= 2 AND amount < 10000000000000");
                    table.CheckConstraint("ck_planned_transfer_recurrences_description", "btrim(description) <> ''");
                    table.CheckConstraint("ck_planned_transfer_recurrences_distinct_accounts", "source_account_id <> destination_account_id");
                    table.CheckConstraint("ck_planned_transfer_recurrences_ended", "(ended_at IS NULL) = (ended_by_user_id IS NULL)");
                    table.ForeignKey(
                        name: "fk_planned_transfer_recurrences_destination",
                        columns: x => new { x.workspace_id, x.destination_account_id },
                        principalTable: "financial_accounts",
                        principalColumns: new[] { "workspace_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_planned_transfer_recurrences_source",
                        columns: x => new { x.workspace_id, x.source_account_id },
                        principalTable: "financial_accounts",
                        principalColumns: new[] { "workspace_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_planned_transfer_recurrences_workspace",
                        column: x => x.workspace_id,
                        principalTable: "financial_workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_financial_planned_transfers_plan_line",
                table: "financial_planned_transfers",
                column: "plan_line_id",
                unique: true,
                filter: "plan_line_id IS NOT NULL AND NOT is_cancelled");

            migrationBuilder.CreateIndex(
                name: "ux_financial_planned_transfers_recurrence_date",
                table: "financial_planned_transfers",
                columns: new[] { "recurrence_id", "due_date" },
                unique: true,
                filter: "recurrence_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_planned_transfer_recurrences_destination",
                table: "financial_planned_transfer_recurrences",
                columns: new[] { "workspace_id", "destination_account_id" });

            migrationBuilder.CreateIndex(
                name: "ux_planned_transfer_recurrences_active",
                table: "financial_planned_transfer_recurrences",
                columns: new[] { "workspace_id", "source_account_id", "destination_account_id", "amount", "first_date" },
                unique: true,
                filter: "ended_at IS NULL");

            migrationBuilder.AddForeignKey(
                name: "fk_financial_planned_transfers_plan_line",
                table: "financial_planned_transfers",
                column: "plan_line_id",
                principalTable: "financial_plan_lines",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_financial_planned_transfers_recurrence",
                table: "financial_planned_transfers",
                column: "recurrence_id",
                principalTable: "financial_planned_transfer_recurrences",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Mesma trava das demais tabelas do orçamento: uma gravação iniciada antes de "zerar orçamento" não deixa sobras.
            migrationBuilder.Sql("CREATE TRIGGER saldo360_financial_write_guard BEFORE INSERT OR UPDATE OR DELETE ON financial_planned_transfer_recurrences FOR EACH ROW EXECUTE FUNCTION saldo360_financial_write_guard();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_financial_planned_transfers_plan_line",
                table: "financial_planned_transfers");

            migrationBuilder.DropForeignKey(
                name: "fk_financial_planned_transfers_recurrence",
                table: "financial_planned_transfers");

            migrationBuilder.DropTable(
                name: "financial_planned_transfer_recurrences");

            migrationBuilder.DropIndex(
                name: "ux_financial_planned_transfers_plan_line",
                table: "financial_planned_transfers");

            migrationBuilder.DropIndex(
                name: "ux_financial_planned_transfers_recurrence_date",
                table: "financial_planned_transfers");

            migrationBuilder.DropColumn(
                name: "plan_line_id",
                table: "financial_planned_transfers");

            migrationBuilder.DropColumn(
                name: "recurrence_id",
                table: "financial_planned_transfers");
        }
    }
}
