using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saldo360.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TrackPluggyCancelledTransactions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_pluggy_imported_transactions_status",
                table: "pluggy_imported_transactions");

            migrationBuilder.AddCheckConstraint(
                name: "ck_pluggy_imported_transactions_status",
                table: "pluggy_imported_transactions",
                sql: "status IN ('Pending','Posted','Unknown','Cancelled')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_pluggy_imported_transactions_status",
                table: "pluggy_imported_transactions");

            migrationBuilder.Sql("UPDATE pluggy_imported_transactions SET status = 'Unknown' WHERE status = 'Cancelled'");
            migrationBuilder.Sql("UPDATE pluggy_transaction_changes SET previous_status = 'Unknown' WHERE previous_status = 'Cancelled'");
            migrationBuilder.Sql("UPDATE pluggy_transaction_changes SET new_status = 'Unknown' WHERE new_status = 'Cancelled'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_pluggy_imported_transactions_status",
                table: "pluggy_imported_transactions",
                sql: "status IN ('Pending','Posted','Unknown')");
        }
    }
}
