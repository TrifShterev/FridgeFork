using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RecipeRequestedVisibility : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RequestedVisibility",
                table: "Recipes",
                type: "varchar(16)",
                unicode: false,
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Recipes_RequestedVisibility",
                table: "Recipes",
                column: "RequestedVisibility",
                filter: "[RequestedVisibility] IS NOT NULL AND [DeletedAt] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Recipes_RequestedVisibility",
                table: "Recipes");

            migrationBuilder.DropColumn(
                name: "RequestedVisibility",
                table: "Recipes");
        }
    }
}
