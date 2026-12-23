using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saldo360.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOverdraftExitPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "overdraft_exit_plans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    start_month = table.Column<DateOnly>(type: "date", nullable: false),
                    exit_month = table.Column<DateOnly>(type: "date", nullable: false),
                    monthly_reduction = table.Column<decimal>(type: "numeric", nullable: false),
                    interest_saved = table.Column<decimal>(type: "numeric", nullable: true),
                    basis = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    planned_closings = table.Column<decimal[]>(type: "numeric[]", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_overdraft_exit_plans", x => x.id);
                    table.CheckConstraint("ck_overdraft_exit_plans_basis", "basis IN ('Targets','Known')");
                    table.CheckConstraint("ck_overdraft_exit_plans_money", "monthly_reduction > 0 AND monthly_reduction < 10000000000000 AND (interest_saved IS NULL OR abs(interest_saved) < 10000000000000)");
                    table.CheckConstraint("ck_overdraft_exit_plans_months", "extract(day from start_month) = 1 AND extract(day from exit_month) = 1 AND exit_month > start_month");
                    table.ForeignKey(
                        name: "fk_overdraft_exit_plans_financial_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "financial_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_overdraft_exit_plans_account_id",
                table: "overdraft_exit_plans",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_overdraft_exit_plans_workspace_id_account_id",
                table: "overdraft_exit_plans",
                columns: new[] { "workspace_id", "account_id" },
                unique: true,
                filter: "ended_at IS NULL");

            // Mesma trava das demais tabelas do orçamento: uma gravação iniciada antes de "zerar orçamento" não deixa sobras.
            migrationBuilder.Sql("CREATE TRIGGER saldo360_financial_write_guard BEFORE INSERT OR UPDATE OR DELETE ON overdraft_exit_plans FOR EACH ROW EXECUTE FUNCTION saldo360_financial_write_guard();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "overdraft_exit_plans");
        }
    }
}
