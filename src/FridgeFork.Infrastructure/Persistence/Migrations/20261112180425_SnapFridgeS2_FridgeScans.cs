using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SnapFridgeS2_FridgeScans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FridgeScans",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Status = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    ImageSha256 = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    ImageWidth = table.Column<int>(type: "int", nullable: false),
                    ImageHeight = table.Column<int>(type: "int", nullable: false),
                    ImageQuality = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    Model = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: true),
                    FromFallback = table.Column<bool>(type: "bit", nullable: false),
                    PromptTokens = table.Column<int>(type: "int", nullable: false),
                    CompletionTokens = table.Column<int>(type: "int", nullable: false),
                    CostUsd = table.Column<decimal>(type: "decimal(12,6)", precision: 12, scale: 6, nullable: true),
                    LatencyMs = table.Column<int>(type: "int", nullable: false),
                    FailureCode = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: true),
                    CountsTowardQuota = table.Column<bool>(type: "bit", nullable: false),
                    ClientKey = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    ConfirmedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FridgeScans", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FridgeScans_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FridgeScanDetections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ScanId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    Label = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                    Category = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    Confidence = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    Evidence = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    VisibleCount = table.Column<int>(type: "int", nullable: false),
                    MatchKind = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AlternativeProductIds = table.Column<string>(type: "varchar(120)", unicode: false, maxLength: 120, nullable: false),
                    Review = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    Outcome = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true),
                    FinalProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FridgeScanDetections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FridgeScanDetections_FridgeScans_ScanId",
                        column: x => x.ScanId,
                        principalTable: "FridgeScans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_FridgeScanDetections_Products_FinalProductId",
                        column: x => x.FinalProductId,
                        principalTable: "Products",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_FridgeScanDetections_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_FridgeScanDetections_FinalProductId",
                table: "FridgeScanDetections",
                column: "FinalProductId");

            migrationBuilder.CreateIndex(
                name: "IX_FridgeScanDetections_ProductId",
                table: "FridgeScanDetections",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_FridgeScanDetections_ScanId",
                table: "FridgeScanDetections",
                column: "ScanId");

            migrationBuilder.CreateIndex(
                name: "IX_FridgeScans_CreatedAt",
                table: "FridgeScans",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_FridgeScans_UserId_ClientKey",
                table: "FridgeScans",
                columns: new[] { "UserId", "ClientKey" },
                unique: true,
                filter: "[ClientKey] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FridgeScans_UserId_CreatedAt",
                table: "FridgeScans",
                columns: new[] { "UserId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_FridgeScans_UserId_ImageSha256_CreatedAt",
                table: "FridgeScans",
                columns: new[] { "UserId", "ImageSha256", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FridgeScanDetections");

            migrationBuilder.DropTable(
                name: "FridgeScans");
        }
    }
}
