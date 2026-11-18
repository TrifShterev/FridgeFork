using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PlanLimitsAndUserDeletion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "HiddenAt",
                table: "SavedRecipes",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HiddenFromPlan",
                table: "SavedRecipes",
                type: "varchar(16)",
                unicode: false,
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "HiddenAt",
                table: "SavedMenus",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HiddenFromPlan",
                table: "SavedMenus",
                type: "varchar(16)",
                unicode: false,
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAt",
                table: "AspNetUsers",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DeletedBy",
                table: "AspNetUsers",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SavedItemsPlan",
                table: "AspNetUsers",
                type: "varchar(16)",
                unicode: false,
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SpinUses",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "varchar(8)", unicode: false, maxLength: 8, nullable: false),
                    QueryKey = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    Round = table.Column<byte>(type: "tinyint", nullable: false),
                    At = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpinUses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SpinUses_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SavedRecipes_UserId_HiddenAt",
                table: "SavedRecipes",
                columns: new[] { "UserId", "HiddenAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SavedMenus_UserId_HiddenAt",
                table: "SavedMenus",
                columns: new[] { "UserId", "HiddenAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUsers_DeletedAt",
                table: "AspNetUsers",
                column: "DeletedAt");

            migrationBuilder.CreateIndex(
                name: "IX_SpinUses_At",
                table: "SpinUses",
                column: "At");

            migrationBuilder.CreateIndex(
                name: "IX_SpinUses_UserId_Kind_At",
                table: "SpinUses",
                columns: new[] { "UserId", "Kind", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_SpinUses_UserId_Kind_QueryKey_Round_At",
                table: "SpinUses",
                columns: new[] { "UserId", "Kind", "QueryKey", "Round", "At" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SpinUses");

            migrationBuilder.DropIndex(
                name: "IX_SavedRecipes_UserId_HiddenAt",
                table: "SavedRecipes");

            migrationBuilder.DropIndex(
                name: "IX_SavedMenus_UserId_HiddenAt",
                table: "SavedMenus");

            migrationBuilder.DropIndex(
                name: "IX_AspNetUsers_DeletedAt",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "HiddenAt",
                table: "SavedRecipes");

            migrationBuilder.DropColumn(
                name: "HiddenFromPlan",
                table: "SavedRecipes");

            migrationBuilder.DropColumn(
                name: "HiddenAt",
                table: "SavedMenus");

            migrationBuilder.DropColumn(
                name: "HiddenFromPlan",
                table: "SavedMenus");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "DeletedBy",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "SavedItemsPlan",
                table: "AspNetUsers");
        }
    }
}
