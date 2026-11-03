using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261103_AddShoppingListRecipeServings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ShoppingListRecipes",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecipeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Servings = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShoppingListRecipes", x => new { x.UserId, x.RecipeId });
                    table.ForeignKey(
                        name: "FK_ShoppingListRecipes_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ShoppingListRecipes_Recipes_RecipeId",
                        column: x => x.RecipeId,
                        principalTable: "Recipes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ShoppingListRecipes_RecipeId",
                table: "ShoppingListRecipes",
                column: "RecipeId");

            // Backfill: one row per (user, recipe) already on a list, at the recipe's base servings (clamped to 1..50).
            migrationBuilder.Sql(@"
INSERT INTO ShoppingListRecipes (UserId, RecipeId, Servings, UpdatedAt)
SELECT s.UserId, s.RecipeId,
       CASE WHEN r.BaseServings < 1 THEN 1 WHEN r.BaseServings > 50 THEN 50 ELSE r.BaseServings END,
       SYSUTCDATETIME()
FROM (SELECT DISTINCT UserId, RecipeId FROM ShoppingListItemSources) s
JOIN Recipes r ON r.Id = s.RecipeId;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ShoppingListRecipes");
        }
    }
}
