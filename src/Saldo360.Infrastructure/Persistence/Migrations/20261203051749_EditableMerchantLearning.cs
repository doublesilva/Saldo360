using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saldo360.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EditableMerchantLearning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "learned_merchant_category_id",
                table: "pluggy_postings",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_pluggy_postings_learned_merchant_category_id",
                table: "pluggy_postings",
                column: "learned_merchant_category_id");

            migrationBuilder.AddForeignKey(
                name: "fk_pluggy_postings_financial_categories_learned_merchant_categ",
                table: "pluggy_postings",
                column: "learned_merchant_category_id",
                principalTable: "financial_categories",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_pluggy_postings_financial_categories_learned_merchant_categ",
                table: "pluggy_postings");

            migrationBuilder.DropIndex(
                name: "ix_pluggy_postings_learned_merchant_category_id",
                table: "pluggy_postings");

            migrationBuilder.DropColumn(
                name: "learned_merchant_category_id",
                table: "pluggy_postings");
        }
    }
}
