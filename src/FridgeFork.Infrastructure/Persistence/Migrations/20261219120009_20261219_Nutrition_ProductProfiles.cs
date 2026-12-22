using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261219_Nutrition_ProductProfiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProductNutritionProfiles",
                columns: table => new
                {
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FoodNutritionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    MatchStatus = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    MatchMethod = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true),
                    MatchScore = table.Column<int>(type: "int", nullable: true),
                    AiConfidence = table.Column<string>(type: "nvarchar(8)", maxLength: 8, nullable: true),
                    AiReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    IsNegligible = table.Column<bool>(type: "bit", nullable: false),
                    DensityGPerMl = table.Column<decimal>(type: "decimal(9,4)", precision: 9, scale: 4, nullable: true),
                    DensitySource = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true),
                    ReviewedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReviewedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductNutritionProfiles", x => x.ProductId);
                    table.ForeignKey(
                        name: "FK_ProductNutritionProfiles_FoodNutrition_FoodNutritionId",
                        column: x => x.FoodNutritionId,
                        principalTable: "FoodNutrition",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductNutritionProfiles_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProductUnitWeights",
                columns: table => new
                {
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Unit = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    GramsPerUnit = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: false),
                    Source = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    FoodPortionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Status = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductUnitWeights", x => new { x.ProductId, x.Unit });
                    table.ForeignKey(
                        name: "FK_ProductUnitWeights_FoodPortions_FoodPortionId",
                        column: x => x.FoodPortionId,
                        principalTable: "FoodPortions",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_ProductUnitWeights_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProductNutritionProfiles_FoodNutritionId",
                table: "ProductNutritionProfiles",
                column: "FoodNutritionId",
                filter: "[FoodNutritionId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ProductNutritionProfiles_MatchStatus",
                table: "ProductNutritionProfiles",
                column: "MatchStatus");

            migrationBuilder.CreateIndex(
                name: "IX_ProductUnitWeights_FoodPortionId",
                table: "ProductUnitWeights",
                column: "FoodPortionId",
                filter: "[FoodPortionId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProductNutritionProfiles");

            migrationBuilder.DropTable(
                name: "ProductUnitWeights");
        }
    }
}
