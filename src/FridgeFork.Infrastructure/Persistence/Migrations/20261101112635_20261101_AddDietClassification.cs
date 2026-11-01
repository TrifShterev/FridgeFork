using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261101_AddDietClassification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsMediterranean",
                table: "Recipes",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DietStatus",
                table: "Products",
                type: "varchar(16)",
                unicode: false,
                maxLength: 16,
                nullable: false,
                defaultValue: "Unclassified");

            migrationBuilder.AddColumn<int>(
                name: "DietTraits",
                table: "Products",
                type: "int",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsMediterranean",
                table: "Recipes");

            migrationBuilder.DropColumn(
                name: "DietStatus",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "DietTraits",
                table: "Products");
        }
    }
}
