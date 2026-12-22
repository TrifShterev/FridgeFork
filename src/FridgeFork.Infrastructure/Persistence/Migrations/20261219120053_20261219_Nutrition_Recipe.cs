using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261219_Nutrition_Recipe : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "FinalWeightGrams",
                table: "Recipes",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ServingsSource",
                table: "Recipes",
                type: "varchar(16)",
                unicode: false,
                maxLength: 16,
                nullable: false,
                defaultValue: "Source");

            // Backfill (nutrition plan 5.6): Kaggle servings were estimated by the AI structuring step; everything else came from the source.
            // The 62 gotvach rows without a source PortionsCount are set later by the verify-servings stage.
            migrationBuilder.Sql("UPDATE [Recipes] SET [ServingsSource] = 'AiEstimated' WHERE [ContentSource] = 'Kaggle'");

            migrationBuilder.CreateTable(
                name: "RecipeNutrition",
                columns: table => new
                {
                    RecipeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CalcVersion = table.Column<int>(type: "int", nullable: false),
                    InputHash = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: false),
                    Status = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    EnergyKcal = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    ProteinG = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    CarbohydrateG = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    FatG = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    FibreG = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    SugarsG = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    SaltG = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    BaseServings = table.Column<int>(type: "int", nullable: false),
                    ExcludedJson = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    LinesTotal = table.Column<int>(type: "int", nullable: false),
                    LinesCalculated = table.Column<int>(type: "int", nullable: false),
                    IsStale = table.Column<bool>(type: "bit", nullable: false),
                    NeedsReview = table.Column<bool>(type: "bit", nullable: false),
                    CalculatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecipeNutrition", x => x.RecipeId);
                    table.ForeignKey(
                        name: "FK_RecipeNutrition_Recipes_RecipeId",
                        column: x => x.RecipeId,
                        principalTable: "Recipes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RecipeNutritionHistory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecipeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CalcVersion = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    EnergyKcal = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    Trigger = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    CalculatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecipeNutritionHistory", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RecipeNutritionHistory_Recipes_RecipeId",
                        column: x => x.RecipeId,
                        principalTable: "Recipes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RecipeNutrition_IsStale",
                table: "RecipeNutrition",
                column: "IsStale",
                filter: "[IsStale] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_RecipeNutrition_Status",
                table: "RecipeNutrition",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_RecipeNutritionHistory_RecipeId_CalculatedAt",
                table: "RecipeNutritionHistory",
                columns: new[] { "RecipeId", "CalculatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RecipeNutrition");

            migrationBuilder.DropTable(
                name: "RecipeNutritionHistory");

            migrationBuilder.DropColumn(
                name: "FinalWeightGrams",
                table: "Recipes");

            migrationBuilder.DropColumn(
                name: "ServingsSource",
                table: "Recipes");
        }
    }
}
