using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ShoppingListItemFridgeQuantity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "FridgeAmount",
                table: "ShoppingListItems",
                type: "decimal(10,3)",
                precision: 10,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "FridgeAmountMax",
                table: "ShoppingListItems",
                type: "decimal(10,3)",
                precision: 10,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FridgeUnit",
                table: "ShoppingListItems",
                type: "varchar(16)",
                unicode: false,
                maxLength: 16,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FridgeAmount",
                table: "ShoppingListItems");

            migrationBuilder.DropColumn(
                name: "FridgeAmountMax",
                table: "ShoppingListItems");

            migrationBuilder.DropColumn(
                name: "FridgeUnit",
                table: "ShoppingListItems");
        }
    }
}
