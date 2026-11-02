using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261101_AddRoleHierarchy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ProExpiresAt",
                table: "AspNetUsers",
                type: "datetime2",
                nullable: true);

            // Seed the two new Identity roles when missing. Constant SQL only. The ids are the same fixed ids
            // as FridgeFork.Importer.Seeding.IdentitySupport.
            migrationBuilder.Sql("""
                IF NOT EXISTS (SELECT 1 FROM [AspNetRoles] WHERE [NormalizedName] = N'SUPERADMIN')
                    INSERT INTO [AspNetRoles] ([Id], [Name], [NormalizedName], [ConcurrencyStamp])
                    VALUES ('fa504a2b-649d-4022-bba4-ea73dcb1e5b5', N'SuperAdmin', N'SUPERADMIN', N'f32a38da-1e71-4312-9c64-1501d36db3cf');
                """);
            migrationBuilder.Sql("""
                IF NOT EXISTS (SELECT 1 FROM [AspNetRoles] WHERE [NormalizedName] = N'PRO')
                    INSERT INTO [AspNetRoles] ([Id], [Name], [NormalizedName], [ConcurrencyStamp])
                    VALUES ('c2183b3c-9af1-4f31-b2b0-acacf1bc83b0', N'Pro', N'PRO', N'e25b35e1-3d96-40b9-8433-2c991c448af7');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Remove the assignments first (FK), then the roles.
            migrationBuilder.Sql("""
                DELETE FROM [AspNetUserRoles] WHERE [RoleId] IN (SELECT [Id] FROM [AspNetRoles] WHERE [NormalizedName] IN (N'SUPERADMIN', N'PRO'));
                DELETE FROM [AspNetRoleClaims] WHERE [RoleId] IN (SELECT [Id] FROM [AspNetRoles] WHERE [NormalizedName] IN (N'SUPERADMIN', N'PRO'));
                DELETE FROM [AspNetRoles] WHERE [NormalizedName] IN (N'SUPERADMIN', N'PRO');
                """);

            migrationBuilder.DropColumn(
                name: "ProExpiresAt",
                table: "AspNetUsers");
        }
    }
}
