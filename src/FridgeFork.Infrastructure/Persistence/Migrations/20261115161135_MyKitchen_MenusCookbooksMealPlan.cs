using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MyKitchen_MenusCookbooksMealPlan : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Name",
                table: "SavedMenus",
                type: "nvarchar(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Cookbooks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    HiddenAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    HiddenFromPlan = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Cookbooks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Cookbooks_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "KitchenMenus",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    HiddenAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    HiddenFromPlan = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KitchenMenus", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KitchenMenus_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CookbookEntries",
                columns: table => new
                {
                    CookbookId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    RecipeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SavedMenuId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    KitchenMenuId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CookbookEntries", x => new { x.CookbookId, x.Position });
                    table.CheckConstraint("CK_CookbookEntries_OneTarget", "([Kind] = 'Recipe' AND [RecipeId] IS NOT NULL AND [SavedMenuId] IS NULL AND [KitchenMenuId] IS NULL) OR ([Kind] = 'SavedMenu' AND [RecipeId] IS NULL AND [SavedMenuId] IS NOT NULL AND [KitchenMenuId] IS NULL) OR ([Kind] = 'KitchenMenu' AND [RecipeId] IS NULL AND [SavedMenuId] IS NULL AND [KitchenMenuId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_CookbookEntries_Cookbooks_CookbookId",
                        column: x => x.CookbookId,
                        principalTable: "Cookbooks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CookbookEntries_KitchenMenus_KitchenMenuId",
                        column: x => x.KitchenMenuId,
                        principalTable: "KitchenMenus",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_CookbookEntries_Recipes_RecipeId",
                        column: x => x.RecipeId,
                        principalTable: "Recipes",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_CookbookEntries_SavedMenus_UserId_SavedMenuId",
                        columns: x => new { x.UserId, x.SavedMenuId },
                        principalTable: "SavedMenus",
                        principalColumns: new[] { "UserId", "MenuId" });
                });

            migrationBuilder.CreateTable(
                name: "KitchenMenuItems",
                columns: table => new
                {
                    KitchenMenuId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    RecipeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Course = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KitchenMenuItems", x => new { x.KitchenMenuId, x.Position });
                    table.ForeignKey(
                        name: "FK_KitchenMenuItems_KitchenMenus_KitchenMenuId",
                        column: x => x.KitchenMenuId,
                        principalTable: "KitchenMenus",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_KitchenMenuItems_Recipes_RecipeId",
                        column: x => x.RecipeId,
                        principalTable: "Recipes",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "MealPlanEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Slot = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    RecipeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SavedMenuId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    KitchenMenuId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Servings = table.Column<int>(type: "int", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MealPlanEntries", x => x.Id);
                    table.CheckConstraint("CK_MealPlanEntries_OneTarget", "([Kind] = 'Recipe' AND [RecipeId] IS NOT NULL AND [SavedMenuId] IS NULL AND [KitchenMenuId] IS NULL) OR ([Kind] = 'SavedMenu' AND [RecipeId] IS NULL AND [SavedMenuId] IS NOT NULL AND [KitchenMenuId] IS NULL) OR ([Kind] = 'KitchenMenu' AND [RecipeId] IS NULL AND [SavedMenuId] IS NULL AND [KitchenMenuId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_MealPlanEntries_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MealPlanEntries_KitchenMenus_KitchenMenuId",
                        column: x => x.KitchenMenuId,
                        principalTable: "KitchenMenus",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_MealPlanEntries_Recipes_RecipeId",
                        column: x => x.RecipeId,
                        principalTable: "Recipes",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_MealPlanEntries_SavedMenus_UserId_SavedMenuId",
                        columns: x => new { x.UserId, x.SavedMenuId },
                        principalTable: "SavedMenus",
                        principalColumns: new[] { "UserId", "MenuId" });
                });

            migrationBuilder.CreateIndex(
                name: "IX_CookbookEntries_KitchenMenuId",
                table: "CookbookEntries",
                column: "KitchenMenuId");

            migrationBuilder.CreateIndex(
                name: "IX_CookbookEntries_RecipeId",
                table: "CookbookEntries",
                column: "RecipeId");

            migrationBuilder.CreateIndex(
                name: "IX_CookbookEntries_UserId_SavedMenuId",
                table: "CookbookEntries",
                columns: new[] { "UserId", "SavedMenuId" });

            migrationBuilder.CreateIndex(
                name: "IX_Cookbooks_UserId_HiddenAt",
                table: "Cookbooks",
                columns: new[] { "UserId", "HiddenAt" });

            migrationBuilder.CreateIndex(
                name: "IX_KitchenMenuItems_RecipeId",
                table: "KitchenMenuItems",
                column: "RecipeId");

            migrationBuilder.CreateIndex(
                name: "IX_KitchenMenus_UserId_HiddenAt",
                table: "KitchenMenus",
                columns: new[] { "UserId", "HiddenAt" });

            migrationBuilder.CreateIndex(
                name: "IX_MealPlanEntries_KitchenMenuId",
                table: "MealPlanEntries",
                column: "KitchenMenuId");

            migrationBuilder.CreateIndex(
                name: "IX_MealPlanEntries_RecipeId",
                table: "MealPlanEntries",
                column: "RecipeId");

            migrationBuilder.CreateIndex(
                name: "IX_MealPlanEntries_UserId_Date",
                table: "MealPlanEntries",
                columns: new[] { "UserId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_MealPlanEntries_UserId_SavedMenuId",
                table: "MealPlanEntries",
                columns: new[] { "UserId", "SavedMenuId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CookbookEntries");

            migrationBuilder.DropTable(
                name: "KitchenMenuItems");

            migrationBuilder.DropTable(
                name: "MealPlanEntries");

            migrationBuilder.DropTable(
                name: "Cookbooks");

            migrationBuilder.DropTable(
                name: "KitchenMenus");

            migrationBuilder.DropColumn(
                name: "Name",
                table: "SavedMenus");
        }
    }
}
