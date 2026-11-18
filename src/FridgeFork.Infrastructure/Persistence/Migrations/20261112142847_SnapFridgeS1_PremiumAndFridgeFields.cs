using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SnapFridgeS1_PremiumAndFridgeFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AddedAt",
                table: "UserFridgeItems",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<DateOnly>(
                name: "ExpiresOn",
                table: "UserFridgeItems",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "UserFridgeItems",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Manual");

            // Existing rows: AddedAt = last update. Constant SQL only.
            migrationBuilder.Sql("UPDATE [UserFridgeItems] SET [AddedAt] = [UpdatedAt];");

            // Seed the Premium Identity role when missing (same fixed id as FridgeFork.Importer.Seeding.IdentitySupport).
            migrationBuilder.Sql("""
                IF NOT EXISTS (SELECT 1 FROM [AspNetRoles] WHERE [NormalizedName] = N'PREMIUM')
                    INSERT INTO [AspNetRoles] ([Id], [Name], [NormalizedName], [ConcurrencyStamp])
                    VALUES ('7d3b9e52-4a1c-4f6e-9b8a-5c2e1f0a6d44', N'Premium', N'PREMIUM', N'b6a1c0de-2f43-4d7a-8e15-93c4a7d0f1e2');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM [AspNetUserRoles] WHERE [RoleId] IN (SELECT [Id] FROM [AspNetRoles] WHERE [NormalizedName] = N'PREMIUM');
                DELETE FROM [AspNetRoleClaims] WHERE [RoleId] IN (SELECT [Id] FROM [AspNetRoles] WHERE [NormalizedName] = N'PREMIUM');
                DELETE FROM [AspNetRoles] WHERE [NormalizedName] = N'PREMIUM';
                """);

            migrationBuilder.DropColumn(
                name: "AddedAt",
                table: "UserFridgeItems");

            migrationBuilder.DropColumn(
                name: "ExpiresOn",
                table: "UserFridgeItems");

            migrationBuilder.DropColumn(
                name: "Source",
                table: "UserFridgeItems");
        }
    }
}
