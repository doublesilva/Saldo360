using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saldo360.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNetWorth : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "financial_assets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    is_paid_off = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    archived_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_financial_assets", x => x.id);
                    table.UniqueConstraint("ak_financial_assets_workspace_id_id", x => new { x.workspace_id, x.id });
                    table.CheckConstraint("ck_financial_assets_name_not_blank", "btrim(name) <> ''");
                    table.ForeignKey(
                        name: "fk_financial_assets_financial_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalTable: "financial_workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "financial_net_worth_snapshots",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    competence = table.Column<DateOnly>(type: "date", nullable: false),
                    reference_date = table.Column<DateOnly>(type: "date", nullable: false),
                    assets = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    liabilities = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    lines = table.Column<string>(type: "jsonb", nullable: false),
                    reasons = table.Column<string>(type: "jsonb", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_financial_net_worth_snapshots", x => x.id);
                    table.CheckConstraint("ck_financial_net_worth_snapshots_amounts", "assets >= 0 AND liabilities >= 0");
                    table.CheckConstraint("ck_financial_net_worth_snapshots_month", "competence = date_trunc('month', reference_date)::date");
                    table.ForeignKey(
                        name: "fk_financial_net_worth_snapshots_financial_workspaces_workspac",
                        column: x => x.workspace_id,
                        principalTable: "financial_workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "financial_asset_valuations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reference_date = table.Column<DateOnly>(type: "date", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_financial_asset_valuations", x => x.id);
                    table.CheckConstraint("ck_financial_asset_valuations_amount", "amount >= 0");
                    table.ForeignKey(
                        name: "fk_financial_asset_valuations_asset_same_workspace",
                        columns: x => new { x.workspace_id, x.asset_id },
                        principalTable: "financial_assets",
                        principalColumns: new[] { "workspace_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_financial_asset_valuations_workspace_id_asset_id_reference_",
                table: "financial_asset_valuations",
                columns: new[] { "workspace_id", "asset_id", "reference_date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_financial_net_worth_snapshots_workspace_id_competence",
                table: "financial_net_worth_snapshots",
                columns: new[] { "workspace_id", "competence" },
                unique: true);

            // Mesma trava das demais tabelas do orçamento: uma gravação iniciada antes de "zerar orçamento" não deixa sobras.
            migrationBuilder.Sql("CREATE TRIGGER saldo360_financial_write_guard BEFORE INSERT OR UPDATE OR DELETE ON financial_assets FOR EACH ROW EXECUTE FUNCTION saldo360_financial_write_guard();");
            migrationBuilder.Sql("CREATE TRIGGER saldo360_financial_write_guard BEFORE INSERT OR UPDATE OR DELETE ON financial_asset_valuations FOR EACH ROW EXECUTE FUNCTION saldo360_financial_write_guard();");
            migrationBuilder.Sql("CREATE TRIGGER saldo360_financial_write_guard BEFORE INSERT OR UPDATE OR DELETE ON financial_net_worth_snapshots FOR EACH ROW EXECUTE FUNCTION saldo360_financial_write_guard();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "financial_asset_valuations");

            migrationBuilder.DropTable(
                name: "financial_net_worth_snapshots");

            migrationBuilder.DropTable(
                name: "financial_assets");
        }
    }
}
