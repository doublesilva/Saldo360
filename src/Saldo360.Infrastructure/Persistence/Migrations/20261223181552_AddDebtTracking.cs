using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saldo360.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDebtTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "paid_count_date",
                table: "financial_debts",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "tracked_recurrence_id",
                table: "financial_debts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_financial_debts_tracked_recurrence",
                table: "financial_debts",
                columns: new[] { "workspace_id", "tracked_recurrence_id" },
                unique: true,
                filter: "tracked_recurrence_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_debts_tracking",
                table: "financial_debts",
                sql: "(tracked_recurrence_id IS NULL AND paid_count_date IS NULL) OR (tracked_recurrence_id IS NOT NULL AND paid_count_date IS NOT NULL AND installment_count IS NOT NULL AND paid_installment_count IS NOT NULL AND archived_at IS NULL)");

            migrationBuilder.AddForeignKey(
                name: "fk_financial_debts_financial_recurrences_workspace_id_tracked_",
                table: "financial_debts",
                columns: new[] { "workspace_id", "tracked_recurrence_id" },
                principalTable: "financial_recurrences",
                principalColumns: new[] { "workspace_id", "id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_financial_debts_financial_recurrences_workspace_id_tracked_",
                table: "financial_debts");

            migrationBuilder.DropIndex(
                name: "ix_financial_debts_tracked_recurrence",
                table: "financial_debts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_debts_tracking",
                table: "financial_debts");

            migrationBuilder.DropColumn(
                name: "paid_count_date",
                table: "financial_debts");

            migrationBuilder.DropColumn(
                name: "tracked_recurrence_id",
                table: "financial_debts");
        }
    }
}
