using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRecipeContentSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ContentSource",
                table: "Recipes",
                type: "varchar(16)",
                unicode: false,
                maxLength: 16,
                nullable: false,
                defaultValue: "Gotvach");

            // Backfill. The column starts as 'Gotvach' (the fail-closed default), which is already right for the
            // gotvach.bg import: Origin 'Catalogue' with a numeric ExternalId. Everything else is corrected here.
            migrationBuilder.Sql(
                """
                UPDATE [Recipes]
                SET [ContentSource] = CASE
                    WHEN [Origin] = 'User' THEN 'User'
                    WHEN [Origin] = 'Web' THEN 'Web'
                    WHEN [ExternalId] IS NULL THEN 'Admin'                 -- admin recipe editor: Catalogue without an ExternalId
                    WHEN [ExternalId] LIKE 'epi:%' THEN 'Kaggle'           -- CSV import (Kaggle dataset)
                    WHEN [ExternalId] LIKE 'e2e:%' THEN 'Kaggle'           -- E2E seed stand-in for an indexable catalogue recipe
                    ELSE 'Gotvach'                                         -- gotvach.bg import: numeric source id
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ContentSource",
                table: "Recipes");
        }
    }
}
