using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261129_Billing_CheckoutUnique : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Subscriptions_ProviderCheckoutId",
                table: "Subscriptions");

            migrationBuilder.CreateIndex(
                name: "IX_Subscriptions_Provider_ProviderCheckoutId",
                table: "Subscriptions",
                columns: new[] { "Provider", "ProviderCheckoutId" },
                unique: true,
                filter: "[ProviderCheckoutId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Subscriptions_Provider_ProviderCheckoutId",
                table: "Subscriptions");

            migrationBuilder.CreateIndex(
                name: "IX_Subscriptions_ProviderCheckoutId",
                table: "Subscriptions",
                column: "ProviderCheckoutId");
        }
    }
}
