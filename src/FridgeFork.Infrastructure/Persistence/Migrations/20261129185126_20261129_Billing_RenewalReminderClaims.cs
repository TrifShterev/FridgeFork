using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261129_Billing_RenewalReminderClaims : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RenewalReminderClaims",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubscriptionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DaysBefore = table.Column<int>(type: "int", nullable: false),
                    ClaimedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RenewalReminderClaims", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RenewalReminderClaims_SubscriptionId_DaysBefore",
                table: "RenewalReminderClaims",
                columns: new[] { "SubscriptionId", "DaysBefore" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RenewalReminderClaims");
        }
    }
}
