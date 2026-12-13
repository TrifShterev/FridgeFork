using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261213_Remove_WebSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Guard: web search was never built, so the table must be empty and no recipe may be of web origin.
            migrationBuilder.Sql(@"
IF EXISTS (SELECT 1 FROM [WebSearchLogs]) THROW 51000, 'Remove_WebSearch: WebSearchLogs is not empty.', 1;
IF EXISTS (SELECT 1 FROM [Recipes] WHERE [Origin] = 'Web') THROW 51001, 'Remove_WebSearch: Recipes with Origin Web exist.', 1;");

            // Idempotent: the reserved AI feature key may be absent (the old seeder may re-add it until W2 lands).
            migrationBuilder.Sql("DELETE FROM [AiModelTestRuns] WHERE [FeatureKey] = 'web-recipe-search'");
            migrationBuilder.Sql("DELETE FROM [AiCallLogs] WHERE [FeatureKey] = 'web-recipe-search'");
            migrationBuilder.Sql("DELETE FROM [AiFeatureRoutes] WHERE [FeatureKey] = 'web-recipe-search'");

            migrationBuilder.DropTable(
                name: "WebSearchLogs");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "WebSearchLogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CacheHit = table.Column<bool>(type: "bit", nullable: false),
                    ClientId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true, collation: "Latin1_General_100_BIN2"),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Lang = table.Column<string>(type: "varchar(2)", unicode: false, maxLength: 2, nullable: false),
                    OutputTokens = table.Column<int>(type: "int", nullable: true),
                    ProductSetHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    PromptTokens = table.Column<int>(type: "int", nullable: true),
                    RecipeIds = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    TotalTokens = table.Column<int>(type: "int", nullable: true),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WebSearchLogs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WebSearchLogs_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WebSearchLogs_ClientId_CreatedAt",
                table: "WebSearchLogs",
                columns: new[] { "ClientId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WebSearchLogs_CreatedAt",
                table: "WebSearchLogs",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_WebSearchLogs_ProductSetHash_Lang",
                table: "WebSearchLogs",
                columns: new[] { "ProductSetHash", "Lang" })
                .Annotation("SqlServer:Include", new[] { "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WebSearchLogs_UserId_CreatedAt",
                table: "WebSearchLogs",
                columns: new[] { "UserId", "CreatedAt" });
        }
    }
}
