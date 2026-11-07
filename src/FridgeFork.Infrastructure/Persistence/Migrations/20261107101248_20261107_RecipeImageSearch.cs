using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261107_RecipeImageSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ImageAttribution",
                table: "Recipes",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ImageSearchStatus",
                table: "Recipes",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ImageSearchedAt",
                table: "Recipes",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImageSourceUrl",
                table: "Recipes",
                type: "nvarchar(400)",
                maxLength: 400,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Recipes_ImageSearchStatus_ImageSearchedAt",
                table: "Recipes",
                columns: new[] { "ImageSearchStatus", "ImageSearchedAt" },
                filter: "[ImageKey] IS NULL AND [DeletedAt] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Recipes_ImageSearchStatus_ImageSearchedAt",
                table: "Recipes");

            migrationBuilder.DropColumn(
                name: "ImageAttribution",
                table: "Recipes");

            migrationBuilder.DropColumn(
                name: "ImageSearchStatus",
                table: "Recipes");

            migrationBuilder.DropColumn(
                name: "ImageSearchedAt",
                table: "Recipes");

            migrationBuilder.DropColumn(
                name: "ImageSourceUrl",
                table: "Recipes");
        }
    }
}
