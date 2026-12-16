using FridgeChef.Api;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeChef.Infrastructure.Migrations;

[DbContext(typeof(FridgeChefDbContext))]
[Migration("20261216100000_RecipeFullTextSearch")]
public partial class RecipeFullTextSearch : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP VIEW "IngredientSearchDocuments";
            CREATE VIEW "IngredientSearchDocuments" AS
            SELECT
                ingredient."Id" AS "Id",
                ingredient."NormalizedName" AS "NormalizedName",
                COALESCE((
                    SELECT group_concat(json_extract(alias.value, '$.NormalizedAlias'), ' ')
                    FROM json_each(ingredient."AliasesJson") AS alias
                ), '') AS "Aliases",
                lower(replace(replace(category."Name", 'Ё', 'е'), 'ё', 'е')) || ' ' || category."Slug" AS "Category",
                ingredient."CategoryId" AS "CategoryId",
                ingredient."IsActive" AS "IsActive"
            FROM "Ingredients" AS ingredient
            INNER JOIN "IngredientCategories" AS category ON category."Id" = ingredient."CategoryId";

            DELETE FROM "IngredientSearch";
            INSERT INTO "IngredientSearch" ("IngredientId", "Name", "Aliases", "Category")
            SELECT "Id", "NormalizedName", "Aliases", "Category"
            FROM "IngredientSearchDocuments"
            WHERE "IsActive" = 1;

            CREATE VIRTUAL TABLE "IngredientSearchVocabulary" USING fts5vocab("IngredientSearch", 'row');

            CREATE VIRTUAL TABLE "RecipeSearch" USING fts5(
                "RecipeId" UNINDEXED,
                "Title",
                "Body",
                "Context",
                "Ingredients",
                tokenize = 'unicode61',
                prefix = '2 3 4'
            );

            CREATE VIEW "RecipeSearchDocuments" AS
            SELECT
                recipe."Id" AS "Id",
                lower(replace(replace(recipe."Title", 'Ё', 'е'), 'ё', 'е')) AS "Title",
                lower(replace(replace(
                    recipe."ShortDescription" || ' ' || recipe."Description" || ' ' || COALESCE((
                        SELECT group_concat(step."Instruction", ' ')
                        FROM "RecipeSteps" AS step
                        WHERE step."RecipeId" = recipe."Id"
                    ), ''), 'Ё', 'е'), 'ё', 'е')) AS "Body",
                lower(replace(replace(
                    recipe."Cuisine" || ' ' || category."Name" || ' ' || category."Slug" || ' ' || COALESCE(
                        CASE WHEN json_valid(recipe."Tags") THEN
                            CASE WHEN json_type(recipe."Tags") = 'array' THEN (
                                SELECT group_concat(value, ' ') FROM json_each(recipe."Tags"))
                            ELSE recipe."Tags" END
                        ELSE recipe."Tags" END, ''),
                    'Ё', 'е'), 'ё', 'е')) AS "Context",
                COALESCE((
                    SELECT group_concat(
                        ingredient."NormalizedName" || ' ' || ingredient."Aliases" || ' ' || ingredient."Category", ' ')
                    FROM "RecipeIngredients" AS recipeIngredient
                    INNER JOIN "IngredientSearchDocuments" AS ingredient ON ingredient."Id" = recipeIngredient."IngredientId"
                    WHERE recipeIngredient."RecipeId" = recipe."Id" AND ingredient."IsActive" = 1
                ), '') AS "Ingredients",
                recipe."CategoryId" AS "CategoryId",
                recipe."IsPublished" AS "IsPublished"
            FROM "Recipes" AS recipe
            INNER JOIN "RecipeCategories" AS category ON category."Id" = recipe."CategoryId";

            INSERT INTO "RecipeSearch" ("RecipeId", "Title", "Body", "Context", "Ingredients")
            SELECT "Id", "Title", "Body", "Context", "Ingredients"
            FROM "RecipeSearchDocuments"
            WHERE "IsPublished" = 1;

            CREATE VIRTUAL TABLE "RecipeSearchVocabulary" USING fts5vocab("RecipeSearch", 'col');

            CREATE TRIGGER "TR_RecipeSearch_Recipes_Insert"
            AFTER INSERT ON "Recipes"
            BEGIN
                INSERT INTO "RecipeSearch" ("RecipeId", "Title", "Body", "Context", "Ingredients")
                SELECT "Id", "Title", "Body", "Context", "Ingredients"
                FROM "RecipeSearchDocuments" WHERE "Id" = NEW."Id" AND "IsPublished" = 1;
            END;

            CREATE TRIGGER "TR_RecipeSearch_Recipes_Update"
            AFTER UPDATE ON "Recipes"
            BEGIN
                DELETE FROM "RecipeSearch" WHERE "RecipeId" = OLD."Id";
                INSERT INTO "RecipeSearch" ("RecipeId", "Title", "Body", "Context", "Ingredients")
                SELECT "Id", "Title", "Body", "Context", "Ingredients"
                FROM "RecipeSearchDocuments" WHERE "Id" = NEW."Id" AND "IsPublished" = 1;
            END;

            CREATE TRIGGER "TR_RecipeSearch_Recipes_Delete"
            AFTER DELETE ON "Recipes"
            BEGIN
                DELETE FROM "RecipeSearch" WHERE "RecipeId" = OLD."Id";
            END;

            CREATE TRIGGER "TR_RecipeSearch_RecipeIngredients_Insert"
            AFTER INSERT ON "RecipeIngredients"
            BEGIN
                DELETE FROM "RecipeSearch" WHERE "RecipeId" = NEW."RecipeId";
                INSERT INTO "RecipeSearch" ("RecipeId", "Title", "Body", "Context", "Ingredients")
                SELECT "Id", "Title", "Body", "Context", "Ingredients"
                FROM "RecipeSearchDocuments" WHERE "Id" = NEW."RecipeId" AND "IsPublished" = 1;
            END;

            CREATE TRIGGER "TR_RecipeSearch_RecipeIngredients_Update"
            AFTER UPDATE ON "RecipeIngredients"
            BEGIN
                DELETE FROM "RecipeSearch" WHERE "RecipeId" IN (OLD."RecipeId", NEW."RecipeId");
                INSERT INTO "RecipeSearch" ("RecipeId", "Title", "Body", "Context", "Ingredients")
                SELECT "Id", "Title", "Body", "Context", "Ingredients"
                FROM "RecipeSearchDocuments" WHERE "Id" IN (OLD."RecipeId", NEW."RecipeId") AND "IsPublished" = 1;
            END;

            CREATE TRIGGER "TR_RecipeSearch_RecipeIngredients_Delete"
            AFTER DELETE ON "RecipeIngredients"
            BEGIN
                DELETE FROM "RecipeSearch" WHERE "RecipeId" = OLD."RecipeId";
                INSERT INTO "RecipeSearch" ("RecipeId", "Title", "Body", "Context", "Ingredients")
                SELECT "Id", "Title", "Body", "Context", "Ingredients"
                FROM "RecipeSearchDocuments" WHERE "Id" = OLD."RecipeId" AND "IsPublished" = 1;
            END;

            CREATE TRIGGER "TR_RecipeSearch_RecipeSteps_Insert"
            AFTER INSERT ON "RecipeSteps"
            BEGIN
                DELETE FROM "RecipeSearch" WHERE "RecipeId" = NEW."RecipeId";
                INSERT INTO "RecipeSearch" ("RecipeId", "Title", "Body", "Context", "Ingredients")
                SELECT "Id", "Title", "Body", "Context", "Ingredients"
                FROM "RecipeSearchDocuments" WHERE "Id" = NEW."RecipeId" AND "IsPublished" = 1;
            END;

            CREATE TRIGGER "TR_RecipeSearch_RecipeSteps_Update"
            AFTER UPDATE ON "RecipeSteps"
            BEGIN
                DELETE FROM "RecipeSearch" WHERE "RecipeId" IN (OLD."RecipeId", NEW."RecipeId");
                INSERT INTO "RecipeSearch" ("RecipeId", "Title", "Body", "Context", "Ingredients")
                SELECT "Id", "Title", "Body", "Context", "Ingredients"
                FROM "RecipeSearchDocuments" WHERE "Id" IN (OLD."RecipeId", NEW."RecipeId") AND "IsPublished" = 1;
            END;

            CREATE TRIGGER "TR_RecipeSearch_RecipeSteps_Delete"
            AFTER DELETE ON "RecipeSteps"
            BEGIN
                DELETE FROM "RecipeSearch" WHERE "RecipeId" = OLD."RecipeId";
                INSERT INTO "RecipeSearch" ("RecipeId", "Title", "Body", "Context", "Ingredients")
                SELECT "Id", "Title", "Body", "Context", "Ingredients"
                FROM "RecipeSearchDocuments" WHERE "Id" = OLD."RecipeId" AND "IsPublished" = 1;
            END;

            CREATE TRIGGER "TR_RecipeSearch_Ingredients_Update"
            AFTER UPDATE ON "Ingredients"
            BEGIN
                DELETE FROM "RecipeSearch" WHERE "RecipeId" IN (
                    SELECT "RecipeId" FROM "RecipeIngredients" WHERE "IngredientId" = NEW."Id");
                INSERT INTO "RecipeSearch" ("RecipeId", "Title", "Body", "Context", "Ingredients")
                SELECT "Id", "Title", "Body", "Context", "Ingredients"
                FROM "RecipeSearchDocuments" WHERE "Id" IN (
                    SELECT "RecipeId" FROM "RecipeIngredients" WHERE "IngredientId" = NEW."Id") AND "IsPublished" = 1;
            END;

            CREATE TRIGGER "TR_RecipeSearch_IngredientCategories_Update"
            AFTER UPDATE ON "IngredientCategories"
            BEGIN
                DELETE FROM "RecipeSearch" WHERE "RecipeId" IN (
                    SELECT recipeIngredient."RecipeId"
                    FROM "RecipeIngredients" AS recipeIngredient
                    INNER JOIN "Ingredients" AS ingredient ON ingredient."Id" = recipeIngredient."IngredientId"
                    WHERE ingredient."CategoryId" = NEW."Id");
                INSERT INTO "RecipeSearch" ("RecipeId", "Title", "Body", "Context", "Ingredients")
                SELECT "Id", "Title", "Body", "Context", "Ingredients"
                FROM "RecipeSearchDocuments" WHERE "Id" IN (
                    SELECT recipeIngredient."RecipeId"
                    FROM "RecipeIngredients" AS recipeIngredient
                    INNER JOIN "Ingredients" AS ingredient ON ingredient."Id" = recipeIngredient."IngredientId"
                    WHERE ingredient."CategoryId" = NEW."Id") AND "IsPublished" = 1;
            END;

            CREATE TRIGGER "TR_RecipeSearch_RecipeCategories_Update"
            AFTER UPDATE ON "RecipeCategories"
            BEGIN
                DELETE FROM "RecipeSearch" WHERE "RecipeId" IN (
                    SELECT "Id" FROM "Recipes" WHERE "CategoryId" = NEW."Id");
                INSERT INTO "RecipeSearch" ("RecipeId", "Title", "Body", "Context", "Ingredients")
                SELECT "Id", "Title", "Body", "Context", "Ingredients"
                FROM "RecipeSearchDocuments" WHERE "CategoryId" = NEW."Id" AND "IsPublished" = 1;
            END;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS "TR_RecipeSearch_RecipeCategories_Update";
            DROP TRIGGER IF EXISTS "TR_RecipeSearch_IngredientCategories_Update";
            DROP TRIGGER IF EXISTS "TR_RecipeSearch_Ingredients_Update";
            DROP TRIGGER IF EXISTS "TR_RecipeSearch_RecipeSteps_Delete";
            DROP TRIGGER IF EXISTS "TR_RecipeSearch_RecipeSteps_Update";
            DROP TRIGGER IF EXISTS "TR_RecipeSearch_RecipeSteps_Insert";
            DROP TRIGGER IF EXISTS "TR_RecipeSearch_RecipeIngredients_Delete";
            DROP TRIGGER IF EXISTS "TR_RecipeSearch_RecipeIngredients_Update";
            DROP TRIGGER IF EXISTS "TR_RecipeSearch_RecipeIngredients_Insert";
            DROP TRIGGER IF EXISTS "TR_RecipeSearch_Recipes_Delete";
            DROP TRIGGER IF EXISTS "TR_RecipeSearch_Recipes_Update";
            DROP TRIGGER IF EXISTS "TR_RecipeSearch_Recipes_Insert";
            DROP VIEW IF EXISTS "RecipeSearchDocuments";
            DROP TABLE IF EXISTS "RecipeSearchVocabulary";
            DROP TABLE IF EXISTS "RecipeSearch";
            DROP TABLE IF EXISTS "IngredientSearchVocabulary";

            DROP VIEW "IngredientSearchDocuments";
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

            DELETE FROM "IngredientSearch";
            INSERT INTO "IngredientSearch" ("IngredientId", "Name", "Aliases", "Category")
            SELECT "Id", "NormalizedName", "Aliases", "Category"
            FROM "IngredientSearchDocuments"
            WHERE "IsActive" = 1;
            """);
    }
}
