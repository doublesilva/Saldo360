using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saldo360.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Instala o gatilho que impede uma gravação iniciada antes de "zerar orçamento" de terminar depois e deixar sobras, nas tabelas da Pluggy e na
    /// recuperação do cheque especial (até aqui barrada só pela chave estrangeira da conta). Só gatilhos: nenhuma coluna ou linha muda, e o Down não perde dados.
    /// </summary>
    public partial class InstallWriteGuardOnPluggyTables : Migration
    {
        private static readonly string[] Tables =
        [
            "overdraft_recovery_snapshots",
            "pluggy_account_links",
            "pluggy_automation_settings",
            "pluggy_card_bill_payments",
            "pluggy_card_bills",
            "pluggy_categorization_runs",
            "pluggy_imported_transactions",
            "pluggy_item_links",
            "pluggy_postings",
            "pluggy_recovery_checkpoints",
            "pluggy_sync_runs",
            "pluggy_sync_states",
            "pluggy_transaction_changes",
            "pluggy_transfer_rejections",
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
