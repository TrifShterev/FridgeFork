using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261219_Nutrition_Foods : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "NutritionSources",
                columns: table => new
                {
                    Id = table.Column<short>(type: "smallint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Code = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Licence = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    AttributionText = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    Url = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    ReleaseLabel = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    ImportedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NutritionSources", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FoodNutrition",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceId = table.Column<short>(type: "smallint", nullable: false),
                    SourceFoodId = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false, collation: "Latin1_General_100_BIN2"),
                    State = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    IsDish = table.Column<bool>(type: "bit", nullable: false),
                    EdiblePercent = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    EnergyKcal = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    SourceEnergyKcal = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    ProteinG = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    CarbohydrateG = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    FatG = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    FibreG = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    SugarsG = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    AlcoholG = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    SaltG = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true),
                    IsEnergyFlagged = table.Column<bool>(type: "bit", nullable: false),
                    Citation = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    IsRetired = table.Column<bool>(type: "bit", nullable: false),
                    ImportedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoodNutrition", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FoodNutrition_NutritionSources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "NutritionSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FoodNutritionNames",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FoodNutritionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Lang = table.Column<string>(type: "varchar(2)", unicode: false, maxLength: 2, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    IsAlias = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoodNutritionNames", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FoodNutritionNames_FoodNutrition_FoodNutritionId",
                        column: x => x.FoodNutritionId,
                        principalTable: "FoodNutrition",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FoodPortions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FoodNutritionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Description = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Unit = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true),
                    Amount = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: false),
                    GramWeight = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: false),
                    MillilitreVolume = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoodPortions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FoodPortions_FoodNutrition_FoodNutritionId",
                        column: x => x.FoodNutritionId,
                        principalTable: "FoodNutrition",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FoodNutrition_SourceId_SourceFoodId",
                table: "FoodNutrition",
                columns: new[] { "SourceId", "SourceFoodId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FoodNutritionNames_FoodNutritionId",
                table: "FoodNutritionNames",
                column: "FoodNutritionId");

            migrationBuilder.CreateIndex(
                name: "IX_FoodNutritionNames_Lang_Name",
                table: "FoodNutritionNames",
                columns: new[] { "Lang", "Name" });

            migrationBuilder.CreateIndex(
                name: "IX_FoodPortions_FoodNutritionId",
                table: "FoodPortions",
                column: "FoodNutritionId");

            migrationBuilder.CreateIndex(
                name: "IX_NutritionSources_Code",
                table: "NutritionSources",
                column: "Code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FoodNutritionNames");

            migrationBuilder.DropTable(
                name: "FoodPortions");

            migrationBuilder.DropTable(
                name: "FoodNutrition");

            migrationBuilder.DropTable(
                name: "NutritionSources");
        }
    }
}
