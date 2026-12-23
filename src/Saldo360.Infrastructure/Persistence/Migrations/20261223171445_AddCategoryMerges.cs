using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saldo360.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCategoryMerges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "financial_category_merges",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_category_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_category_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_was_active = table.Column<bool>(type: "boolean", nullable: false),
                    record_count = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    undone_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    undone_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_financial_category_merges", x => x.id);
                    table.CheckConstraint("ck_financial_category_merges_distinct", "source_category_id <> target_category_id");
                    table.CheckConstraint("ck_financial_category_merges_undone", "(undone_at IS NULL) = (undone_by_user_id IS NULL)");
                    table.ForeignKey(
                        name: "fk_financial_category_merges_source",
                        column: x => x.source_category_id,
                        principalTable: "financial_categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_financial_category_merges_target",
                        column: x => x.target_category_id,
                        principalTable: "financial_categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "financial_category_merge_items",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    merge_id = table.Column<Guid>(type: "uuid", nullable: false),
                    slot = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    removed_row = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_financial_category_merge_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_financial_category_merge_items_merge",
                        column: x => x.merge_id,
                        principalTable: "financial_category_merges",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_financial_category_merge_items_merge_id_slot_record_id",
                table: "financial_category_merge_items",
                columns: new[] { "merge_id", "slot", "record_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_financial_category_merges_target_category_id",
                table: "financial_category_merges",
                column: "target_category_id");

            migrationBuilder.CreateIndex(
                name: "ix_financial_category_merges_workspace_id_target_category_id",
                table: "financial_category_merges",
                columns: new[] { "workspace_id", "target_category_id" });

            migrationBuilder.CreateIndex(
                name: "ux_financial_category_merges_active_source",
                table: "financial_category_merges",
                column: "source_category_id",
                unique: true,
                filter: "undone_at IS NULL");

            // Mesma trava das demais tabelas do orçamento: uma gravação iniciada antes de "zerar orçamento" não deixa sobras.
            migrationBuilder.Sql("CREATE TRIGGER saldo360_financial_write_guard BEFORE INSERT OR UPDATE OR DELETE ON financial_category_merges FOR EACH ROW EXECUTE FUNCTION saldo360_financial_write_guard();");
            migrationBuilder.Sql("CREATE TRIGGER saldo360_financial_write_guard BEFORE INSERT OR UPDATE OR DELETE ON financial_category_merge_items FOR EACH ROW EXECUTE FUNCTION saldo360_financial_write_guard();");
            migrationBuilder.Sql(OfficialInvoiceCategoryException.Up);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(OfficialInvoiceCategoryException.Down);
            migrationBuilder.DropTable(
                name: "financial_category_merge_items");

            migrationBuilder.DropTable(
                name: "financial_category_merges");
        }
    }
}
