using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Extra fridges. Adds <c>Fridges</c>, gives every user (soft-deleted ones included) one main, active fridge, moves each
    /// user's <c>UserFridgeItems</c> into it and re-keys the items from <c>(UserId, ProductId)</c> to <c>(FridgeId, ProductId)</c>.
    /// Nothing is lost on the way up. The way down keeps only the main fridge's items (extra fridges and their items are
    /// dropped, because the old model had one fridge per user).
    /// </summary>
    public partial class ExtraFridges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Fridges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    IsMain = table.Column<bool>(type: "bit", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    HiddenAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    HiddenFromPlan = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Fridges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Fridges_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Fridges_UserId_Active",
                table: "Fridges",
                column: "UserId",
                unique: true,
                filter: "[IsActive] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_Fridges_UserId_HiddenAt",
                table: "Fridges",
                columns: new[] { "UserId", "HiddenAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Fridges_UserId_Main",
                table: "Fridges",
                column: "UserId",
                unique: true,
                filter: "[IsMain] = 1");

            // One main, active fridge for EVERY user. Its CreatedAt is the user's oldest fridge item, else now.
            migrationBuilder.Sql(@"
INSERT INTO Fridges (Id, UserId, Name, IsMain, IsActive, CreatedAt, UpdatedAt, HiddenAt, HiddenFromPlan)
SELECT NEWID(), u.Id, NULL, 1, 1,
       ISNULL((SELECT MIN(i.AddedAt) FROM UserFridgeItems i WHERE i.UserId = u.Id), SYSUTCDATETIME()),
       SYSUTCDATETIME(), NULL, NULL
FROM AspNetUsers u;");

            migrationBuilder.AddColumn<Guid>(
                name: "FridgeId",
                table: "UserFridgeItems",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.Sql(@"
UPDATE i SET i.FridgeId = f.Id
FROM UserFridgeItems i
JOIN Fridges f ON f.UserId = i.UserId AND f.IsMain = 1;");

            // Orphans: an item whose user row is gone (impossible while the old foreign key was enforced) has no fridge to move to.
            migrationBuilder.Sql("DELETE FROM UserFridgeItems WHERE FridgeId IS NULL;");

            migrationBuilder.AlterColumn<Guid>(
                name: "FridgeId",
                table: "UserFridgeItems",
                type: "uniqueidentifier",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);

            migrationBuilder.DropForeignKey(
                name: "FK_UserFridgeItems_AspNetUsers_UserId",
                table: "UserFridgeItems");

            migrationBuilder.DropPrimaryKey(
                name: "PK_UserFridgeItems",
                table: "UserFridgeItems");

            migrationBuilder.DropColumn(
                name: "UserId",
                table: "UserFridgeItems");

            migrationBuilder.AddPrimaryKey(
                name: "PK_UserFridgeItems",
                table: "UserFridgeItems",
                columns: new[] { "FridgeId", "ProductId" });

            migrationBuilder.AddForeignKey(
                name: "FK_UserFridgeItems_Fridges_FridgeId",
                table: "UserFridgeItems",
                column: "FridgeId",
                principalTable: "Fridges",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The old model has one fridge per user: keep the main fridge's items only.
            migrationBuilder.Sql(@"
DELETE i FROM UserFridgeItems i
WHERE NOT EXISTS (SELECT 1 FROM Fridges f WHERE f.Id = i.FridgeId AND f.IsMain = 1);");

            migrationBuilder.AddColumn<Guid>(
                name: "UserId",
                table: "UserFridgeItems",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.Sql(@"
UPDATE i SET i.UserId = f.UserId
FROM UserFridgeItems i
JOIN Fridges f ON f.Id = i.FridgeId;");

            migrationBuilder.AlterColumn<Guid>(
                name: "UserId",
                table: "UserFridgeItems",
                type: "uniqueidentifier",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);

            migrationBuilder.DropForeignKey(
                name: "FK_UserFridgeItems_Fridges_FridgeId",
                table: "UserFridgeItems");

            migrationBuilder.DropPrimaryKey(
                name: "PK_UserFridgeItems",
                table: "UserFridgeItems");

            migrationBuilder.DropColumn(
                name: "FridgeId",
                table: "UserFridgeItems");

            migrationBuilder.AddPrimaryKey(
                name: "PK_UserFridgeItems",
                table: "UserFridgeItems",
                columns: new[] { "UserId", "ProductId" });

            migrationBuilder.AddForeignKey(
                name: "FK_UserFridgeItems_AspNetUsers_UserId",
                table: "UserFridgeItems",
                column: "UserId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.DropTable(
                name: "Fridges");
        }
    }
}
