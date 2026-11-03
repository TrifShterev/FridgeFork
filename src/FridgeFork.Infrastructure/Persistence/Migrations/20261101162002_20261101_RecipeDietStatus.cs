using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261101_RecipeDietStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DietStatus",
                table: "Recipes",
                type: "varchar(16)",
                unicode: false,
                maxLength: 16,
                nullable: false,
                defaultValue: "Unclassified");

            // Existing flags came from AI/fake suggestions: mark them Suggested so they can be re-run.
            migrationBuilder.Sql("UPDATE [Recipes] SET [DietStatus] = 'Suggested' WHERE [IsMediterranean] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DietStatus",
                table: "Recipes");
        }
    }
}
