using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261223_Nutrition_RecipeReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ReviewAcceptedAt",
                table: "RecipeNutrition",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ReviewAcceptedBy",
                table: "RecipeNutrition",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ReviewAcceptedKcalPerServing",
                table: "RecipeNutrition",
                type: "decimal(9,3)",
                precision: 9,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "ReviewAcceptedRules",
                table: "RecipeNutrition",
                type: "tinyint",
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "ReviewRules",
                table: "RecipeNutrition",
                type: "tinyint",
                nullable: false,
                defaultValue: (byte)0);

            migrationBuilder.CreateIndex(
                name: "IX_RecipeNutrition_Review",
                table: "RecipeNutrition",
                column: "Status",
                filter: "[ReviewRules] <> 0")
                .Annotation("SqlServer:Include", new[] { "ReviewRules" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_RecipeNutrition_Review",
                table: "RecipeNutrition");

            migrationBuilder.DropColumn(
                name: "ReviewAcceptedAt",
                table: "RecipeNutrition");

            migrationBuilder.DropColumn(
                name: "ReviewAcceptedBy",
                table: "RecipeNutrition");

            migrationBuilder.DropColumn(
                name: "ReviewAcceptedKcalPerServing",
                table: "RecipeNutrition");

            migrationBuilder.DropColumn(
                name: "ReviewAcceptedRules",
                table: "RecipeNutrition");

            migrationBuilder.DropColumn(
                name: "ReviewRules",
                table: "RecipeNutrition");
        }
    }
}
