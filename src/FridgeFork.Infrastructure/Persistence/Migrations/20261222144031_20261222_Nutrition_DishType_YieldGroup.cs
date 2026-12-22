using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261222_Nutrition_DishType_YieldGroup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte>(
                name: "DishType",
                table: "Recipes",
                type: "tinyint",
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "DishTypeConfidence",
                table: "Recipes",
                type: "tinyint",
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "DishTypeSource",
                table: "Recipes",
                type: "tinyint",
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "YieldGroup",
                table: "ProductNutritionProfiles",
                type: "tinyint",
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "YieldGroupConfidence",
                table: "ProductNutritionProfiles",
                type: "tinyint",
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "YieldGroupSource",
                table: "ProductNutritionProfiles",
                type: "tinyint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DishType",
                table: "Recipes");

            migrationBuilder.DropColumn(
                name: "DishTypeConfidence",
                table: "Recipes");

            migrationBuilder.DropColumn(
                name: "DishTypeSource",
                table: "Recipes");

            migrationBuilder.DropColumn(
                name: "YieldGroup",
                table: "ProductNutritionProfiles");

            migrationBuilder.DropColumn(
                name: "YieldGroupConfidence",
                table: "ProductNutritionProfiles");

            migrationBuilder.DropColumn(
                name: "YieldGroupSource",
                table: "ProductNutritionProfiles");
        }
    }
}
