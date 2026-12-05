using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261204_SmartBasket_Retailers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ShopSearchTerm",
                table: "ProductTranslations",
                type: "nvarchar(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ShopSearchTermStatus",
                table: "ProductTranslations",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "TypicalPackAmount",
                table: "Products",
                type: "decimal(10,3)",
                precision: 10,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "TypicalPackAmountMax",
                table: "Products",
                type: "decimal(10,3)",
                precision: 10,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TypicalPackStatus",
                table: "Products",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TypicalPackUnit",
                table: "Products",
                type: "varchar(16)",
                unicode: false,
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Retailers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Name = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    CountryCode = table.Column<string>(type: "char(2)", unicode: false, fixedLength: true, maxLength: 2, nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Visibility = table.Column<int>(type: "int", nullable: false),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    HomeUrl = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    SearchUrlTemplate = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    ProductUrlTemplate = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    SearchLanguage = table.Column<string>(type: "varchar(2)", unicode: false, maxLength: 2, nullable: false),
                    Capabilities = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Retailers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RetailerAccessGrants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RetailerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    GrantedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    GrantedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Note = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RetailerAccessGrants", x => x.Id);
                    table.CheckConstraint("CK_RetailerAccessGrants_OneTarget", "([UserId] IS NOT NULL AND [OrganizationId] IS NULL) OR ([UserId] IS NULL AND [OrganizationId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_RetailerAccessGrants_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_RetailerAccessGrants_Organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_RetailerAccessGrants_Retailers_RetailerId",
                        column: x => x.RetailerId,
                        principalTable: "Retailers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UserShoppingPreferences",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CountryCode = table.Column<string>(type: "char(2)", unicode: false, fixedLength: true, maxLength: 2, nullable: false),
                    RetailerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserShoppingPreferences", x => new { x.UserId, x.CountryCode });
                    table.ForeignKey(
                        name: "FK_UserShoppingPreferences_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_UserShoppingPreferences_Retailers_RetailerId",
                        column: x => x.RetailerId,
                        principalTable: "Retailers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RetailerAccessGrants_OrganizationId",
                table: "RetailerAccessGrants",
                column: "OrganizationId",
                filter: "[OrganizationId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_RetailerAccessGrants_RetailerId_OrganizationId",
                table: "RetailerAccessGrants",
                columns: new[] { "RetailerId", "OrganizationId" },
                unique: true,
                filter: "[OrganizationId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_RetailerAccessGrants_RetailerId_UserId",
                table: "RetailerAccessGrants",
                columns: new[] { "RetailerId", "UserId" },
                unique: true,
                filter: "[UserId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_RetailerAccessGrants_UserId",
                table: "RetailerAccessGrants",
                column: "UserId",
                filter: "[UserId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Retailers_Code",
                table: "Retailers",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Retailers_CountryCode_IsEnabled_SortOrder",
                table: "Retailers",
                columns: new[] { "CountryCode", "IsEnabled", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_UserShoppingPreferences_RetailerId",
                table: "UserShoppingPreferences",
                column: "RetailerId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RetailerAccessGrants");

            migrationBuilder.DropTable(
                name: "UserShoppingPreferences");

            migrationBuilder.DropTable(
                name: "Retailers");

            migrationBuilder.DropColumn(
                name: "ShopSearchTerm",
                table: "ProductTranslations");

            migrationBuilder.DropColumn(
                name: "ShopSearchTermStatus",
                table: "ProductTranslations");

            migrationBuilder.DropColumn(
                name: "TypicalPackAmount",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "TypicalPackAmountMax",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "TypicalPackStatus",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "TypicalPackUnit",
                table: "Products");
        }
    }
}
