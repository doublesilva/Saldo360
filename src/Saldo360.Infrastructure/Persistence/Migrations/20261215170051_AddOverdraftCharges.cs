using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saldo360.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOverdraftCharges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "overdraft_interest_day",
                table: "financial_accounts",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "overdraft_monthly_rate",
                table: "financial_accounts",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_financial_accounts_overdraft_charges",
                table: "financial_accounts",
                sql: "(overdraft_monthly_rate IS NULL) = (overdraft_interest_day IS NULL) AND (overdraft_monthly_rate IS NULL OR (overdraft_monthly_rate > 0 AND overdraft_monthly_rate <= 100 AND scale(overdraft_monthly_rate) <= 4 AND overdraft_interest_day BETWEEN 1 AND 28))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_financial_accounts_overdraft_charges",
                table: "financial_accounts");

            migrationBuilder.DropColumn(
                name: "overdraft_interest_day",
                table: "financial_accounts");

            migrationBuilder.DropColumn(
                name: "overdraft_monthly_rate",
                table: "financial_accounts");
        }
    }
}
