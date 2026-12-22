using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saldo360.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTelegramSummaryValues : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "values_account_id",
                table: "telegram_summary_subscriptions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "values_consent_version",
                table: "telegram_summary_subscriptions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "values_consented_at",
                table: "telegram_summary_subscriptions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "values_indicators",
                table: "telegram_summary_subscriptions",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "values_version",
                table: "telegram_summary_deliveries",
                type: "integer",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_telegram_summary_subscriptions_values",
                table: "telegram_summary_subscriptions",
                sql: "num_nonnulls(values_indicators, values_account_id, values_consented_at, values_consent_version) IN (0, 4) AND (values_indicators IS NULL OR status = 'Active')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_telegram_summary_subscriptions_values",
                table: "telegram_summary_subscriptions");

            migrationBuilder.DropColumn(
                name: "values_account_id",
                table: "telegram_summary_subscriptions");

            migrationBuilder.DropColumn(
                name: "values_consent_version",
                table: "telegram_summary_subscriptions");

            migrationBuilder.DropColumn(
                name: "values_consented_at",
                table: "telegram_summary_subscriptions");

            migrationBuilder.DropColumn(
                name: "values_indicators",
                table: "telegram_summary_subscriptions");

            migrationBuilder.DropColumn(
                name: "values_version",
                table: "telegram_summary_deliveries");
        }
    }
}
