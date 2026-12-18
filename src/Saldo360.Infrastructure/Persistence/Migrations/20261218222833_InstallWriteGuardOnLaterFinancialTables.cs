using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saldo360.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Instala o gatilho que impede uma gravação iniciada antes de "zerar orçamento" de terminar depois e deixar sobras, nas tabelas criadas após
    /// <see cref="AddFinancialWorkspaceResetCoordination"/> sem ele. Só gatilhos: nenhuma coluna ou linha muda, e o Down não perde dados.
    /// </summary>
    public partial class InstallWriteGuardOnLaterFinancialTables : Migration
    {
        private static readonly string[] Tables =
        [
            "financial_account_balance_anchors",
            "financial_amount_confirmation_events",
            "financial_bank_refunds",
            "financial_budget_rule_changes",
            "financial_food_provisions",
            "financial_income_forecast_months",
            "financial_income_forecasts",
            "financial_non_working_days",
            "financial_obligation_settlements",
            "financial_plan_history",
            "financial_plan_lines",
            "financial_planned_transfers",
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var table in Tables)
                migrationBuilder.Sql($"CREATE TRIGGER saldo360_financial_write_guard BEFORE INSERT OR UPDATE OR DELETE ON {table} FOR EACH ROW EXECUTE FUNCTION saldo360_financial_write_guard();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in Tables)
                migrationBuilder.Sql($"DROP TRIGGER saldo360_financial_write_guard ON {table};");
        }
    }
}
