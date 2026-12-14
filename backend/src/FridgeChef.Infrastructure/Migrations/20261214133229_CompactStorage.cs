using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeChef.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CompactStorage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TEMP TABLE __compact_guard (
                    Value INTEGER NOT NULL CONSTRAINT CK_CompactStorage_EmptyExternalIdentity CHECK (Value = 0));
                INSERT INTO __compact_guard
                SELECT 1
                WHERE EXISTS (SELECT 1 FROM "AspNetRoleClaims")
                   OR EXISTS (SELECT 1 FROM "AspNetUserClaims")
                   OR EXISTS (SELECT 1 FROM "AspNetUserLogins")
                   OR EXISTS (SELECT 1 FROM "AspNetUserTokens");
                DROP TABLE __compact_guard;
                """);

            migrationBuilder.AddColumn<string>(name: "AliasesJson", table: "Ingredients", type: "TEXT", nullable: false, defaultValue: "[]");
            migrationBuilder.AddColumn<string>(name: "AllergensJson", table: "Ingredients", type: "TEXT", nullable: false, defaultValue: "[]");
            migrationBuilder.AddColumn<string>(name: "ExcludedIngredientIdsJson", table: "Preferences", type: "TEXT", nullable: false, defaultValue: "[]");
            migrationBuilder.AddColumn<string>(name: "AllergensJson", table: "Preferences", type: "TEXT", nullable: false, defaultValue: "[]");
            migrationBuilder.AddColumn<string>(name: "ItemsJson", table: "CookingHistory", type: "TEXT", nullable: false, defaultValue: "[]");

            migrationBuilder.Sql("""
                UPDATE "Ingredients"
                SET "AliasesJson" = COALESCE((
                    SELECT json_group_array(json_object(
                        'Id', "Id", 'Alias', "Alias", 'NormalizedAlias', "NormalizedAlias"))
                    FROM "IngredientAliases" WHERE "IngredientId" = "Ingredients"."Id"), '[]'),
                    "AllergensJson" = COALESCE((
                    SELECT json_group_array(json_object('Id', "Id", 'Name', "Name"))
                    FROM "IngredientAllergens" WHERE "IngredientId" = "Ingredients"."Id"), '[]');
                UPDATE "Preferences"
                SET "ExcludedIngredientIdsJson" = COALESCE((
                    SELECT json_group_array("IngredientId")
                    FROM "UserExcludedIngredients" WHERE "UserPreferencesId" = "Preferences"."Id"), '[]'),
                    "AllergensJson" = COALESCE((
                    SELECT json_group_array("Name")
                    FROM "UserAllergens" WHERE "UserPreferencesId" = "Preferences"."Id"), '[]');
                UPDATE "CookingHistory"
                SET "ItemsJson" = COALESCE((
                    SELECT json_group_array(json_object(
                        'Id', "Id", 'IngredientId', "IngredientId", 'IngredientName', "IngredientName",
                        'Quantity', "Quantity", 'Unit', "Unit"))
                    FROM "CookingHistoryItems" WHERE "CookingHistoryId" = "CookingHistory"."Id"), '[]');
                """);

            migrationBuilder.DropTable(name: "AspNetRoleClaims");
            migrationBuilder.DropTable(name: "AspNetUserClaims");
            migrationBuilder.DropTable(name: "AspNetUserLogins");
            migrationBuilder.DropTable(name: "AspNetUserTokens");
            migrationBuilder.DropTable(name: "IngredientAliases");
            migrationBuilder.DropTable(name: "IngredientAllergens");
            migrationBuilder.DropTable(name: "UserExcludedIngredients");
            migrationBuilder.DropTable(name: "UserAllergens");
            migrationBuilder.DropTable(name: "CookingHistoryItems");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TEMP TABLE __compact_rollback_guard (
                    Value INTEGER NOT NULL CONSTRAINT CK_CompactStorage_UniqueLegacyAliases CHECK (Value = 0));
                INSERT INTO __compact_rollback_guard
                SELECT 1
                FROM "Ingredients", json_each("AliasesJson")
                GROUP BY json_extract(value, '$.NormalizedAlias')
                HAVING COUNT(*) > 1;
                DROP TABLE __compact_rollback_guard;
                """);
            migrationBuilder.CreateTable(
                name: "AspNetRoleClaims",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER").Annotation("Sqlite:Autoincrement", true),
                    ClaimType = table.Column<string>(type: "TEXT", nullable: true),
                    ClaimValue = table.Column<string>(type: "TEXT", nullable: true),
                    RoleId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table => { table.PrimaryKey("PK_AspNetRoleClaims", x => x.Id); table.ForeignKey("FK_AspNetRoleClaims_AspNetRoles_RoleId", x => x.RoleId, "AspNetRoles", "Id", onDelete: ReferentialAction.Cascade); });
            migrationBuilder.CreateTable(
                name: "AspNetUserClaims",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER").Annotation("Sqlite:Autoincrement", true),
                    ClaimType = table.Column<string>(type: "TEXT", nullable: true),
                    ClaimValue = table.Column<string>(type: "TEXT", nullable: true),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table => { table.PrimaryKey("PK_AspNetUserClaims", x => x.Id); table.ForeignKey("FK_AspNetUserClaims_AspNetUsers_UserId", x => x.UserId, "AspNetUsers", "Id", onDelete: ReferentialAction.Cascade); });
            migrationBuilder.CreateTable(
                name: "AspNetUserLogins",
                columns: table => new
                {
                    LoginProvider = table.Column<string>(type: "TEXT", nullable: false),
                    ProviderKey = table.Column<string>(type: "TEXT", nullable: false),
                    ProviderDisplayName = table.Column<string>(type: "TEXT", nullable: true),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table => { table.PrimaryKey("PK_AspNetUserLogins", x => new { x.LoginProvider, x.ProviderKey }); table.ForeignKey("FK_AspNetUserLogins_AspNetUsers_UserId", x => x.UserId, "AspNetUsers", "Id", onDelete: ReferentialAction.Cascade); });
            migrationBuilder.CreateTable(
                name: "AspNetUserTokens",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    LoginProvider = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Value = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table => { table.PrimaryKey("PK_AspNetUserTokens", x => new { x.UserId, x.LoginProvider, x.Name }); table.ForeignKey("FK_AspNetUserTokens_AspNetUsers_UserId", x => x.UserId, "AspNetUsers", "Id", onDelete: ReferentialAction.Cascade); });
            migrationBuilder.CreateTable(
                name: "IngredientAliases",
                columns: table => new { Id = table.Column<Guid>(type: "TEXT", nullable: false), IngredientId = table.Column<Guid>(type: "TEXT", nullable: false), Alias = table.Column<string>(type: "TEXT", nullable: false), NormalizedAlias = table.Column<string>(type: "TEXT", nullable: false) },
                constraints: table => { table.PrimaryKey("PK_IngredientAliases", x => x.Id); table.ForeignKey("FK_IngredientAliases_Ingredients_IngredientId", x => x.IngredientId, "Ingredients", "Id", onDelete: ReferentialAction.Cascade); });
            migrationBuilder.CreateTable(
                name: "IngredientAllergens",
                columns: table => new { Id = table.Column<Guid>(type: "TEXT", nullable: false), IngredientId = table.Column<Guid>(type: "TEXT", nullable: false), Name = table.Column<string>(type: "TEXT", nullable: false) },
                constraints: table => { table.PrimaryKey("PK_IngredientAllergens", x => x.Id); table.ForeignKey("FK_IngredientAllergens_Ingredients_IngredientId", x => x.IngredientId, "Ingredients", "Id", onDelete: ReferentialAction.Cascade); });
            migrationBuilder.CreateTable(
                name: "UserAllergens",
                columns: table => new { Id = table.Column<Guid>(type: "TEXT", nullable: false), UserPreferencesId = table.Column<Guid>(type: "TEXT", nullable: false), Name = table.Column<string>(type: "TEXT", nullable: false) },
                constraints: table => { table.PrimaryKey("PK_UserAllergens", x => x.Id); table.ForeignKey("FK_UserAllergens_Preferences_UserPreferencesId", x => x.UserPreferencesId, "Preferences", "Id", onDelete: ReferentialAction.Cascade); });
            migrationBuilder.CreateTable(
                name: "UserExcludedIngredients",
                columns: table => new { UserPreferencesId = table.Column<Guid>(type: "TEXT", nullable: false), IngredientId = table.Column<Guid>(type: "TEXT", nullable: false) },
                constraints: table => { table.PrimaryKey("PK_UserExcludedIngredients", x => new { x.UserPreferencesId, x.IngredientId }); table.ForeignKey("FK_UserExcludedIngredients_Preferences_UserPreferencesId", x => x.UserPreferencesId, "Preferences", "Id", onDelete: ReferentialAction.Cascade); table.ForeignKey("FK_UserExcludedIngredients_Ingredients_IngredientId", x => x.IngredientId, "Ingredients", "Id", onDelete: ReferentialAction.Cascade); });
            migrationBuilder.CreateTable(
                name: "CookingHistoryItems",
                columns: table => new { Id = table.Column<Guid>(type: "TEXT", nullable: false), CookingHistoryId = table.Column<Guid>(type: "TEXT", nullable: false), IngredientId = table.Column<Guid>(type: "TEXT", nullable: false), IngredientName = table.Column<string>(type: "TEXT", nullable: false), Quantity = table.Column<decimal>(type: "TEXT", nullable: false), Unit = table.Column<int>(type: "INTEGER", nullable: false) },
                constraints: table => { table.PrimaryKey("PK_CookingHistoryItems", x => x.Id); table.ForeignKey("FK_CookingHistoryItems_CookingHistory_CookingHistoryId", x => x.CookingHistoryId, "CookingHistory", "Id", onDelete: ReferentialAction.Cascade); });
            migrationBuilder.CreateIndex(name: "IX_AspNetRoleClaims_RoleId", table: "AspNetRoleClaims", column: "RoleId");
            migrationBuilder.CreateIndex(name: "IX_AspNetUserClaims_UserId", table: "AspNetUserClaims", column: "UserId");
            migrationBuilder.CreateIndex(name: "IX_AspNetUserLogins_UserId", table: "AspNetUserLogins", column: "UserId");
            migrationBuilder.CreateIndex(name: "IX_IngredientAliases_IngredientId", table: "IngredientAliases", column: "IngredientId");
            migrationBuilder.CreateIndex(name: "IX_IngredientAliases_NormalizedAlias", table: "IngredientAliases", column: "NormalizedAlias", unique: true);
            migrationBuilder.CreateIndex(name: "IX_IngredientAllergens_IngredientId", table: "IngredientAllergens", column: "IngredientId");
            migrationBuilder.CreateIndex(name: "IX_UserAllergens_UserPreferencesId", table: "UserAllergens", column: "UserPreferencesId");
            migrationBuilder.CreateIndex(name: "IX_UserExcludedIngredients_IngredientId", table: "UserExcludedIngredients", column: "IngredientId");
            migrationBuilder.CreateIndex(name: "IX_CookingHistoryItems_CookingHistoryId", table: "CookingHistoryItems", column: "CookingHistoryId");
            migrationBuilder.Sql("""
                INSERT INTO "IngredientAliases" ("Id", "IngredientId", "Alias", "NormalizedAlias")
                SELECT upper(json_extract(item.value, '$.Id')), ingredient."Id", json_extract(item.value, '$.Alias'), json_extract(item.value, '$.NormalizedAlias')
                FROM "Ingredients" AS ingredient, json_each(ingredient."AliasesJson") AS item;
                INSERT INTO "IngredientAllergens" ("Id", "IngredientId", "Name")
                SELECT upper(json_extract(item.value, '$.Id')), ingredient."Id", json_extract(item.value, '$.Name')
                FROM "Ingredients" AS ingredient, json_each(ingredient."AllergensJson") AS item;
                INSERT INTO "UserExcludedIngredients" ("UserPreferencesId", "IngredientId")
                SELECT preference."Id", COALESCE(
                    (SELECT ingredient."Id" FROM "Ingredients" AS ingredient WHERE ingredient."Id" = item.value COLLATE NOCASE),
                    item.value)
                FROM "Preferences" AS preference, json_each(preference."ExcludedIngredientIdsJson") AS item;
                INSERT INTO "UserAllergens" ("Id", "UserPreferencesId", "Name")
                SELECT hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' ||
                    hex(randomblob(2)) || '-' || hex(randomblob(6)), preference."Id", item.value
                FROM "Preferences" AS preference, json_each(preference."AllergensJson") AS item;
                INSERT INTO "CookingHistoryItems" ("Id", "CookingHistoryId", "IngredientId", "IngredientName", "Quantity", "Unit")
                SELECT upper(json_extract(item.value, '$.Id')), history."Id", upper(json_extract(item.value, '$.IngredientId')),
                    json_extract(item.value, '$.IngredientName'),
                    CASE WHEN json_type(item.value, '$.Quantity') = 'text' THEN json_extract(item.value, '$.Quantity')
                         ELSE item.value -> '$.Quantity' END, json_extract(item.value, '$.Unit')
                FROM "CookingHistory" AS history, json_each(history."ItemsJson") AS item;
                """);
            migrationBuilder.Sql("""
                ALTER TABLE "Ingredients" DROP COLUMN "AliasesJson";
                ALTER TABLE "Ingredients" DROP COLUMN "AllergensJson";
                ALTER TABLE "Preferences" DROP COLUMN "ExcludedIngredientIdsJson";
                ALTER TABLE "Preferences" DROP COLUMN "AllergensJson";
                ALTER TABLE "CookingHistory" DROP COLUMN "ItemsJson";
                """);
        }
    }
}
