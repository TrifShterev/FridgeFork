using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261027_AdminRecipeManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AdminEditedAt",
                table: "Recipes",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAt",
                table: "Recipes",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DeletedBy",
                table: "Recipes",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "Recipes",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.CreateIndex(
                name: "IX_Recipes_DeletedAt_UpdatedAt",
                table: "Recipes",
                columns: new[] { "DeletedAt", "UpdatedAt" },
                descending: new[] { false, true })
                .Annotation("SqlServer:Include", new[] { "Origin", "Visibility", "Course", "Cuisine", "Difficulty", "ClassificationStatus", "Minutes" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Recipes_DeletedAt_UpdatedAt",
                table: "Recipes");

            migrationBuilder.DropColumn(
                name: "AdminEditedAt",
                table: "Recipes");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "Recipes");

            migrationBuilder.DropColumn(
                name: "DeletedBy",
                table: "Recipes");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "Recipes");
        }
    }
}
