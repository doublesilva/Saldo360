using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saldo360.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddGoalTargetMonths : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "target_months",
                table: "financial_goals",
                type: "integer",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_financial_goals_target_months",
                table: "financial_goals",
                sql: "target_months IS NULL OR (target_months BETWEEN 1 AND 36 AND goal_type = 0)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_financial_goals_target_months",
                table: "financial_goals");

            migrationBuilder.DropColumn(
                name: "target_months",
                table: "financial_goals");
        }
    }
}
