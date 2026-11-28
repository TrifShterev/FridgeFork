using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CompanyAdmin_UserLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CompanyUserLimit",
                table: "AspNetUsers",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CreatedBy",
                table: "AspNetUsers",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUsers_CreatedBy_DeletedAt",
                table: "AspNetUsers",
                columns: new[] { "CreatedBy", "DeletedAt" },
                filter: "[CreatedBy] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AspNetUsers_CompanyUserLimit",
                table: "AspNetUsers",
                sql: "[CompanyUserLimit] IS NULL OR ([CompanyUserLimit] >= 0 AND [CompanyUserLimit] <= 10000)");

            // Backfill CreatedBy from the audit trail (company users and admin-created users), only where the creator
            // still exists and the target is a live-or-deleted account. The earliest audit row per target wins.
            migrationBuilder.Sql(@"
UPDATE u SET u.CreatedBy = a.ActorId
FROM AspNetUsers u
JOIN (
    SELECT TRY_CONVERT(uniqueidentifier, l.TargetId) AS TargetUserId, l.ActorId,
           ROW_NUMBER() OVER (PARTITION BY l.TargetId ORDER BY l.Id) AS rn
    FROM AuditLogs l
    WHERE l.Action IN ('company.users.create', 'users.create')
      AND l.TargetType = 'User' AND l.ActorId IS NOT NULL
) a ON a.TargetUserId = u.Id AND a.rn = 1
WHERE u.CreatedBy IS NULL AND a.ActorId <> u.Id
  AND EXISTS (SELECT 1 FROM AspNetUsers c WHERE c.Id = a.ActorId);");

            // Every existing company admin starts exactly full: limit = live accounts they created.
            migrationBuilder.Sql(@"
UPDATE ca SET ca.CompanyUserLimit = (
    SELECT COUNT(*) FROM AspNetUsers m WHERE m.CreatedBy = ca.Id AND m.DeletedAt IS NULL)
FROM AspNetUsers ca
WHERE EXISTS (
    SELECT 1 FROM AspNetUserRoles ur
    WHERE ur.UserId = ca.Id AND ur.RoleId = '3e8f6a10-5b7d-4c29-a1e4-8d9c0b2f7a65');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AspNetUsers_CreatedBy_DeletedAt",
                table: "AspNetUsers");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AspNetUsers_CompanyUserLimit",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "CompanyUserLimit",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "CreatedBy",
                table: "AspNetUsers");
        }
    }
}
