using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeChef.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class IngredientFullTextSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE VIRTUAL TABLE "IngredientSearch" USING fts5(
                    "IngredientId" UNINDEXED,
                    "Name",
                    "Aliases",
                    "Category",
                    tokenize = 'unicode61',
                    prefix = '2 3 4'
                );

                CREATE VIEW "IngredientSearchDocuments" AS
                SELECT
                    ingredient."Id" AS "Id",
                    ingredient."NormalizedName" AS "NormalizedName",
                    COALESCE((
                        SELECT group_concat(json_extract(alias.value, '$.NormalizedAlias'), ' ')
                        FROM json_each(ingredient."AliasesJson") AS alias
                    ), '') AS "Aliases",
                    lower(replace(replace(category."Name", 'Ё', 'е'), 'ё', 'е')) || ' ' || category."Slug" ||
                        CASE WHEN category."Slug" = 'fish' THEN ' рыба рыбы рыб' ELSE '' END AS "Category",
                    ingredient."CategoryId" AS "CategoryId",
                    ingredient."IsActive" AS "IsActive"
                FROM "Ingredients" AS ingredient
                INNER JOIN "IngredientCategories" AS category ON category."Id" = ingredient."CategoryId";

                INSERT INTO "IngredientSearch" ("IngredientId", "Name", "Aliases", "Category")
                SELECT "Id", "NormalizedName", "Aliases", "Category"
                FROM "IngredientSearchDocuments"
                WHERE "IsActive" = 1;

                CREATE TRIGGER "TR_IngredientSearch_Ingredients_Insert"
                AFTER INSERT ON "Ingredients"
                BEGIN
                    INSERT INTO "IngredientSearch" ("IngredientId", "Name", "Aliases", "Category")
                    SELECT "Id", "NormalizedName", "Aliases", "Category"
                    FROM "IngredientSearchDocuments"
                    WHERE "Id" = NEW."Id" AND "IsActive" = 1;
                END;

                CREATE TRIGGER "TR_IngredientSearch_Ingredients_Update"
                AFTER UPDATE ON "Ingredients"
                BEGIN
                    DELETE FROM "IngredientSearch" WHERE "IngredientId" = OLD."Id";
                    INSERT INTO "IngredientSearch" ("IngredientId", "Name", "Aliases", "Category")
                    SELECT "Id", "NormalizedName", "Aliases", "Category"
                    FROM "IngredientSearchDocuments"
                    WHERE "Id" = NEW."Id" AND "IsActive" = 1;
                END;

                CREATE TRIGGER "TR_IngredientSearch_Ingredients_Delete"
                AFTER DELETE ON "Ingredients"
                BEGIN
                    DELETE FROM "IngredientSearch" WHERE "IngredientId" = OLD."Id";
                END;

                CREATE TRIGGER "TR_IngredientSearch_IngredientCategories_Update"
                AFTER UPDATE OF "Name", "Slug" ON "IngredientCategories"
                BEGIN
                    DELETE FROM "IngredientSearch"
                    WHERE "IngredientId" IN (
                        SELECT "Id"
                        FROM "IngredientSearchDocuments"
                        WHERE "CategoryId" = NEW."Id"
                    );
                    INSERT INTO "IngredientSearch" ("IngredientId", "Name", "Aliases", "Category")
                    SELECT "Id", "NormalizedName", "Aliases", "Category"
                    FROM "IngredientSearchDocuments"
                    WHERE "CategoryId" = NEW."Id" AND "IsActive" = 1;
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS "TR_IngredientSearch_IngredientCategories_Update";
                DROP TRIGGER IF EXISTS "TR_IngredientSearch_Ingredients_Delete";
                DROP TRIGGER IF EXISTS "TR_IngredientSearch_Ingredients_Update";
                DROP TRIGGER IF EXISTS "TR_IngredientSearch_Ingredients_Insert";
                DROP VIEW IF EXISTS "IngredientSearchDocuments";
                DROP TABLE IF EXISTS "IngredientSearch";
                """);
        }
    }
}
