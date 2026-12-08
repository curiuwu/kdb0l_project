using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeChef.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InfrastructureIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ShoppingListItems_Quantity",
                table: "ShoppingListItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FridgeItems_Quantity",
                table: "FridgeItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CookingHistoryItems_Quantity",
                table: "CookingHistoryItems");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ShoppingListItems_Quantity",
                table: "ShoppingListItems",
                sql: "CAST(Quantity AS NUMERIC) > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_RecipeIngredients_Quantity",
                table: "RecipeIngredients",
                sql: "CAST(Quantity AS NUMERIC) > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FridgeItems_Quantity",
                table: "FridgeItems",
                sql: "CAST(Quantity AS NUMERIC) > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CookingHistoryItems_Quantity",
                table: "CookingHistoryItems",
                sql: "CAST(Quantity AS NUMERIC) > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ShoppingListItems_Quantity",
                table: "ShoppingListItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_RecipeIngredients_Quantity",
                table: "RecipeIngredients");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FridgeItems_Quantity",
                table: "FridgeItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CookingHistoryItems_Quantity",
                table: "CookingHistoryItems");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ShoppingListItems_Quantity",
                table: "ShoppingListItems",
                sql: "Quantity > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FridgeItems_Quantity",
                table: "FridgeItems",
                sql: "Quantity > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CookingHistoryItems_Quantity",
                table: "CookingHistoryItems",
                sql: "Quantity > 0");
        }
    }
}
