using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261219_Nutrition_StaleSince_AdminHidden : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "HiddenAt",
                table: "RecipeNutrition",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "HiddenBy",
                table: "RecipeNutrition",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "HiddenByAdmin",
                table: "RecipeNutrition",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "StaleSince",
                table: "RecipeNutrition",
                type: "datetime2",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HiddenAt",
                table: "RecipeNutrition");

            migrationBuilder.DropColumn(
                name: "HiddenBy",
                table: "RecipeNutrition");

            migrationBuilder.DropColumn(
                name: "HiddenByAdmin",
                table: "RecipeNutrition");

            migrationBuilder.DropColumn(
                name: "StaleSince",
                table: "RecipeNutrition");
        }
    }
}
