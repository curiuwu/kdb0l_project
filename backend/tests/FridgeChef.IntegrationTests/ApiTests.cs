using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace FridgeChef.IntegrationTests;

public sealed class TestSite : WebApplicationFactory<Program>
{
    private readonly string _directory = Directory.CreateTempSubdirectory("fridgechef-qa-").FullName;

    public string AdminPassword { get; } = Password();
    public const string AdminEmail = "admin@fridgechef.test";

    public async Task MarkLegacyPurchaseAsync(Guid id)
    {
        await using var db = new SqliteConnection($"Data Source={Path.Combine(_directory, "test.db")};Pooling=False");
        await db.OpenAsync();
        await using var command = db.CreateCommand();
        command.CommandText = "UPDATE ShoppingListItems SET IsCompleted = 1 WHERE Id = $id";
        command.Parameters.AddWithValue("$id", id);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, settings) => settings.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Sqlite"] = $"Data Source={Path.Combine(_directory, "test.db")};Default Timeout=10;Foreign Keys=True;Pooling=False",
            ["Database:Migrate"] = "true",
            ["Database:Seed"] = "true",
            ["DataProtection:KeyPath"] = Path.Combine(_directory, "keys"),
            ["Seed:AdminEmail"] = AdminEmail,
            ["Seed:AdminPassword"] = AdminPassword
        }));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(_directory))
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(_directory, recursive: true);
        }
    }

    public static string Password() => $"F!{Guid.NewGuid():N}8a";
}

public sealed class ApiTests(TestSite site) : IClassFixture<TestSite>
{
    private const string Api = "/api/v1";

    [Fact]
    public async Task GuestMatchesPartialQuantitiesAndIgnoresExpiredStock()
    {
        using var visitor = site.CreateClient();
        var recipe = await Omelette(visitor);
        var ingredients = recipe.GetProperty("ingredients").EnumerateArray().Where(x => !Bool(x, "isOptional")).ToArray();
        var expired = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-4));
        var items = ingredients.Select((x, index) => new
        {
            ingredientId = Id(x, "ingredientId"), unit = x.GetProperty("unit").GetString(),
            quantity = Amount(x) * (index == 0 ? 0.5m : 1m), expirationDate = index == 1 ? (DateOnly?)expired : null
        });
        var id = Id(recipe);
        var answer = await Mutate(visitor, HttpMethod.Post, $"/recipes/{id}/match", new { items }, HttpStatusCode.OK);
        var match = await Json(answer);
        Assert.False(Bool(match, "canCook"));
        Assert.Equal(62.5m, match.GetProperty("matchPercentage").GetDecimal());
        Assert.Equal(2, match.GetProperty("missingIngredients").GetArrayLength());

        var doubled = await Mutate(visitor, HttpMethod.Post, $"/recipes/{id}/match", new { items, servings = 4 }, HttpStatusCode.OK);
        Assert.Equal(31.25m, (await Json(doubled)).GetProperty("matchPercentage").GetDecimal());
    }

    [Fact]
    public async Task OwnerCanManageBatchesAndAnotherAccountCannotAccessThem()
    {
        using var owner = await NewAccount();
        using var other = await NewAccount();
        var recipe = await Omelette(owner);
        var row = recipe.GetProperty("ingredients").EnumerateArray().First(x => x.GetProperty("unit").GetString() == "g");
        var body = new { ingredientId = Id(row, "ingredientId"), quantity = 0.5m, unit = "kg" };
        var created = await Json(await Mutate(owner, HttpMethod.Post, "/fridge", body, HttpStatusCode.Created));
        Assert.Equal(500m, Amount(created));
        var id = Id(created);
        Assert.Empty((await Read(other, "/fridge")).EnumerateArray());
        await Mutate(other, HttpMethod.Put, $"/fridge/{id}", body, HttpStatusCode.NotFound);
        await Mutate(other, HttpMethod.Delete, $"/fridge/{id}", null, HttpStatusCode.NotFound);
        await Mutate(owner, HttpMethod.Put, $"/fridge/{id}", body with { quantity = 0.25m }, HttpStatusCode.NoContent);
        Assert.Equal(250m, Amount((await Read(owner, "/fridge"))[0]));
        await Mutate(owner, HttpMethod.Delete, $"/fridge/{id}", null, HttpStatusCode.NoContent);
        Assert.Empty((await Read(owner, "/fridge")).EnumerateArray());
    }

    [Fact]
    public async Task MarkingPurchaseAddsItToFridgeImmediatelyAndCanBeRetried()
    {
        using var account = await NewAccount();
        var recipeId = Id(await Omelette(account));
        await Mutate(account, HttpMethod.Post, $"/favorites/{recipeId}", null, HttpStatusCode.NoContent);
        Assert.Single((await Read(account, "/favorites")).EnumerateArray());
        await Mutate(account, HttpMethod.Delete, $"/favorites/{recipeId}", null, HttpStatusCode.NoContent);
        Assert.Empty((await Read(account, "/favorites")).EnumerateArray());

        await Mutate(account, HttpMethod.Post, "/shopping-list/from-recipes", new { recipeIds = new[] { recipeId } }, HttpStatusCode.NoContent);
        var list = await Read(account, "/shopping-list");
        Assert.Equal(4, list.GetArrayLength());
        var purchasedEggs = list.EnumerateArray().Single(x => x.GetProperty("unit").GetString() == "pcs");
        Assert.Equal(3m, Amount(purchasedEggs));
        var purchaseId = Id(purchasedEggs);
        await Mutate(account, HttpMethod.Put, $"/shopping-list/{purchaseId}", new { isCompleted = true }, HttpStatusCode.NoContent);
        var batch = Assert.Single((await Read(account, "/fridge")).EnumerateArray());
        Assert.Equal(Id(purchasedEggs, "ingredientId"), Id(batch, "ingredientId"));
        Assert.Equal(3m, Amount(batch));
        Assert.DoesNotContain((await Read(account, "/shopping-list")).EnumerateArray(), item => Id(item) == purchaseId);
        await Mutate(account, HttpMethod.Put, $"/shopping-list/{purchaseId}", new { isCompleted = true }, HttpStatusCode.NoContent);
        Assert.Single((await Read(account, "/fridge")).EnumerateArray());
    }

    [Fact]
    public async Task ShoppingSubtractsStockOnceForSeveralRecipesAndPartialTransferIsIdempotent()
    {
        using var account = await NewAccount();
        var omelette = await Omelette(account);
        var fried = await FindRecipe(account, "Яичница с помидорами");
        var eggs = omelette.GetProperty("ingredients").EnumerateArray().Single(x => x.GetProperty("unit").GetString() == "pcs");
        var eggId = Id(eggs, "ingredientId");
        var secondAmount = Amount(fried.GetProperty("ingredients").EnumerateArray().Single(x => Id(x, "ingredientId") == eggId));
        await Mutate(account, HttpMethod.Post, "/fridge", new { ingredientId = eggId, quantity = 1m, unit = "pcs" }, HttpStatusCode.Created);

        await Mutate(account, HttpMethod.Post, "/shopping-list/from-recipes",
            new { recipeIds = new[] { Id(omelette), Id(fried) } }, HttpStatusCode.NoContent);
        var purchase = (await Read(account, "/shopping-list")).EnumerateArray().Single(x => Id(x, "ingredientId") == eggId);
        var itemId = Id(purchase);
        Assert.Equal(Amount(eggs) + secondAmount - 1m, Amount(purchase));
        await site.MarkLegacyPurchaseAsync(itemId);
        var transfer = new { confirmed = true, items = new[] { new { itemId, quantity = 1m } } };
        await Mutate(account, HttpMethod.Post, "/shopping-list/transfer-to-fridge", transfer, HttpStatusCode.NoContent);
        await Mutate(account, HttpMethod.Post, "/shopping-list/transfer-to-fridge", transfer, HttpStatusCode.NoContent);
        Assert.Equal(2m, (await Read(account, "/fridge")).EnumerateArray().Where(x => Id(x, "ingredientId") == eggId).Sum(Amount));
        var remainder = (await Read(account, "/shopping-list")).EnumerateArray().Single(x => Id(x, "ingredientId") == eggId);
        Assert.False(Bool(remainder, "isCompleted"));
        Assert.NotEqual(itemId, Id(remainder));
        Assert.Equal(Amount(purchase) - 1m, Amount(remainder));
    }

    [Fact]
    public async Task ConcurrentCookingCanDeductTheSameStockOnlyOnceAndKeepsSnapshot()
    {
        using var account = await NewAccount();
        var recipe = await Omelette(account);
        var id = Id(recipe);
        foreach (var ingredient in recipe.GetProperty("ingredients").EnumerateArray().Where(x => !Bool(x, "isOptional")))
        {
            await Mutate(account, HttpMethod.Post, "/fridge", new
            {
                ingredientId = Id(ingredient, "ingredientId"), quantity = Amount(ingredient), unit = ingredient.GetProperty("unit").GetString()
            }, HttpStatusCode.Created);
        }
        var recommendations = await Read(account, "/recommendations");
        Assert.True(Bool(recommendations.EnumerateArray().Single(x => Id(x) == id), "canCook"));

        var path = $"/recipes/{id}/cook";
        var servings = recipe.GetProperty("servings").GetInt32();
        var first = new { servings, idempotencyKey = Guid.NewGuid().ToString() };
        var second = first with { idempotencyKey = Guid.NewGuid().ToString() };
        var results = await Task.WhenAll(Send(account, HttpMethod.Post, path, first), Send(account, HttpMethod.Post, path, second));
        Assert.Contains(results, x => x.StatusCode == HttpStatusCode.NoContent);
        Assert.Contains(results, x => x.StatusCode == HttpStatusCode.Conflict);
        await Mutate(account, HttpMethod.Post, path, results[0].IsSuccessStatusCode ? first : second, HttpStatusCode.NoContent);
        Assert.Empty((await Read(account, "/fridge")).EnumerateArray());
        var history = await Read(account, "/history");
        Assert.Single(history.EnumerateArray());
        Assert.Equal("Омлет с сыром", history[0].GetProperty("recipeTitle").GetString());
        Assert.Equal(4, history[0].GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task HttpMutationRequiresCsrfAndAdminRequiresRole()
    {
        using var visitor = site.CreateClient();
        using var normal = await NewAccount();
        using var admin = site.CreateClient();
        var unauthenticated = await visitor.GetAsync($"{Api}/fridge");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        var csrf = await visitor.PostAsJsonAsync($"{Api}/auth/login", new { email = TestSite.AdminEmail, password = TestSite.Password() });
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await normal.GetAsync($"{Api}/admin/dashboard")).StatusCode);
        await Mutate(admin, HttpMethod.Post, "/auth/login", new { email = TestSite.AdminEmail, password = site.AdminPassword }, HttpStatusCode.NoContent);
        Assert.True((await admin.GetAsync($"{Api}/admin/dashboard")).IsSuccessStatusCode);
    }

    [Fact]
    public async Task FishSearchReturnsTheCategoryAndSubstitutionsDriveShoppingAndDeduction()
    {
        using var account = await NewAccount();
        var fish = (await Read(account, $"/ingredients/search?query={Uri.EscapeDataString("рыба")}")).EnumerateArray().ToArray();
        Assert.Equal(8, fish.Length);
        Assert.Contains(fish, item => item.GetProperty("name").GetString() == "Треска");
        Assert.All(fish, item => Assert.Equal("Рыба", item.GetProperty("category").GetString()));

        var oliveOil = await FindIngredient(account, "Оливковое масло");
        var vegetableOil = await FindIngredient(account, "Растительное масло");
        var cod = await FindIngredient(account, "Треска");
        var recipe = await FindRecipe(account, "Запечённая рыба с лимоном");
        var recipeId = Id(recipe);
        foreach (var item in recipe.GetProperty("ingredients").EnumerateArray().Where(item => !Bool(item, "isOptional")))
        {
            var originalId = Id(item, "ingredientId");
            var replacementId = originalId == Id(oliveOil) ? Id(vegetableOil)
                : item.GetProperty("name").GetString() == "Белая рыба" ? Id(cod)
                : originalId;
            await Mutate(account, HttpMethod.Post, "/fridge", new
            {
                ingredientId = replacementId, quantity = Amount(item), unit = item.GetProperty("unit").GetString()
            }, HttpStatusCode.Created);
        }

        var match = await Json(await Mutate(account, HttpMethod.Post, $"/recipes/{recipeId}/match", new { }, HttpStatusCode.OK));
        Assert.True(Bool(match, "canCook"));
        var oil = match.GetProperty("ingredients").EnumerateArray().Single(item => Id(item, "ingredientId") == Id(oliveOil));
        Assert.Equal(Id(vegetableOil), Id(oil.GetProperty("substitutions")[0], "ingredientId"));
        await Mutate(account, HttpMethod.Post, "/shopping-list/from-recipes", new { recipeIds = new[] { recipeId } }, HttpStatusCode.NoContent);
        Assert.Empty((await Read(account, "/shopping-list")).EnumerateArray());

        await Mutate(account, HttpMethod.Post, $"/recipes/{recipeId}/cook",
            new { servings = recipe.GetProperty("servings").GetInt32(), idempotencyKey = "fish-with-substitutions" }, HttpStatusCode.NoContent);
        Assert.Empty((await Read(account, "/fridge")).EnumerateArray());
        var cooked = Assert.Single((await Read(account, "/history")).EnumerateArray());
        Assert.Contains(cooked.GetProperty("items").EnumerateArray(), item => Id(item, "ingredientId") == Id(vegetableOil));
        Assert.Contains(cooked.GetProperty("items").EnumerateArray(), item => Id(item, "ingredientId") == Id(cod));
    }

    [Fact]
    public async Task FullTextIngredientSearchFindsFishPrefixesAndTreatsPunctuationAsText()
    {
        using var visitor = site.CreateClient();

        var fish = await SearchIngredients(visitor, "рыба");
        Assert.Contains(fish, item => item.GetProperty("name").GetString() == "Лосось");
        Assert.Contains(fish, item => item.GetProperty("name").GetString() == "Треска");

        var exactName = await SearchIngredients(visitor, "лосось");
        Assert.Equal("Лосось", exactName[0].GetProperty("name").GetString());

        foreach (var query in new[] { "мас раст", "раст мас" })
        {
            Assert.Contains(await SearchIngredients(visitor, query),
                item => item.GetProperty("name").GetString() == "Растительное масло");
        }

        Assert.Contains(await SearchIngredients(visitor, "рыба, !*"),
            item => item.GetProperty("name").GetString() == "Лосось");
    }

    [Fact]
    public async Task RecipeSearchExpandsFishCategoryToSpeciesInRecipeTitles()
    {
        // Use a recipe whose only ingredient is not fish: the category expansion must also apply to its title.
        using var searchSite = new TestSite();
        using var admin = searchSite.CreateClient();
        using var visitor = searchSite.CreateClient();
        await Mutate(admin, HttpMethod.Post, "/auth/login",
            new { email = TestSite.AdminEmail, password = searchSite.AdminPassword }, HttpStatusCode.NoContent);

        var asparagus = await FindIngredient(visitor, "Спаржа");
        await Mutate(admin, HttpMethod.Post, "/admin/recipes", new
        {
            title = "Треска жареная", shortDescription = "Хрустящее блюдо.", description = "Простое блюдо к ужину.",
            cuisine = "Домашняя", categorySlug = "main", cookingTimeMinutes = 20, difficulty = "easy", servings = 2,
            isPublished = true,
            ingredients = new[] { new { ingredientId = Id(asparagus), quantity = 200m, isOptional = false } },
            steps = new[] { new { instruction = "Обжарьте до готовности." } }
        }, HttpStatusCode.Created);

        var items = (await Read(visitor, $"/recipes?search={Uri.EscapeDataString("рыба")}"))
            .GetProperty("items").EnumerateArray().ToArray();
        Assert.Contains(items, item => item.GetProperty("title").GetString() == "Лосось со спаржей");
        Assert.Contains(items, item => item.GetProperty("title").GetString() == "Запечённая рыба с лимоном");
        Assert.Contains(items, item => item.GetProperty("title").GetString() == "Треска жареная");
        Assert.DoesNotContain(items, item => item.GetProperty("title").GetString() == "Омлет с сыром");
    }

    [Fact]
    public async Task RecipeFullTextSearchFindsCategoriesAliasesAndEveryRecipeTextField()
    {
        // The title contains none of the indexed terms. Each query below exercises a different search document field.
        using var searchSite = new TestSite();
        using var admin = searchSite.CreateClient();
        using var visitor = searchSite.CreateClient();
        await Mutate(admin, HttpMethod.Post, "/auth/login",
            new { email = TestSite.AdminEmail, password = searchSite.AdminPassword }, HttpStatusCode.NoContent);

        var potato = await FindIngredient(visitor, "Картофель");
        var tomato = await FindIngredient(visitor, "Помидор");
        var created = await Json(await Mutate(admin, HttpMethod.Post, "/admin/recipes", new
        {
            title = "Нейтральный семейный ужин", shortDescription = "Обычное блюдо.",
            description = "Секретный соус для буднего вечера.", cuisine = "Домашняя", categorySlug = "main",
            cookingTimeMinutes = 20, difficulty = "easy", servings = 2, isPublished = true,
            ingredients = new[]
            {
                new { ingredientId = Id(potato), quantity = 200m, isOptional = false },
                new { ingredientId = Id(tomato), quantity = 100m, isOptional = false }
            },
            steps = new[] { new { instruction = "Тщательно перемешайте ингредиенты." } },
            tags = new[] { "авторская метка" }
        }, HttpStatusCode.Created));
        var recipeId = Id(created);

        foreach (var query in new[] { "овощей", "картошкой томатом", "секретный перемешайте", "авторская" })
        {
            var matches = (await Read(visitor, $"/recipes?search={Uri.EscapeDataString(query)}&pageSize=100"))
                .GetProperty("items").EnumerateArray().ToArray();
            Assert.True(matches.Any(item => Id(item) == recipeId),
                $"Запрос «{query}» не нашёл созданный рецепт.");
        }

        var vegetables = await Read(visitor, $"/ingredients/search?query={Uri.EscapeDataString("овощей")}");
        Assert.Contains(vegetables.EnumerateArray(), item => Id(item) == Id(potato));

        var fruitTitle = await Json(await Mutate(admin, HttpMethod.Post, "/admin/recipes", new
        {
            title = "Десерт с бананами", description = "Блюдо к чаю.", cuisine = "Домашняя", categorySlug = "main",
            cookingTimeMinutes = 20, difficulty = "easy", servings = 2, isPublished = true,
            ingredients = new[] { new { ingredientId = Id(potato), quantity = 200m, isOptional = false } },
            steps = new[] { new { instruction = "Переложите на тарелку." } }
        }, HttpStatusCode.Created));
        var fruitRecipes = await Read(visitor, $"/recipes?search={Uri.EscapeDataString("фрукт")}&pageSize=100");
        Assert.Contains(fruitRecipes.GetProperty("items").EnumerateArray(), item => Id(item) == Id(fruitTitle));
    }

    [Fact]
    public async Task RecipeFullTextSearchTracksPublicationAndRecipeEdits()
    {
        using var searchSite = new TestSite();
        using var admin = searchSite.CreateClient();
        using var visitor = searchSite.CreateClient();
        await Mutate(admin, HttpMethod.Post, "/auth/login",
            new { email = TestSite.AdminEmail, password = searchSite.AdminPassword }, HttpStatusCode.NoContent);

        var potato = await FindIngredient(visitor, "Картофель");
        var carrot = await FindIngredient(visitor, "Морковь");
        var created = await Json(await Mutate(admin, HttpMethod.Post, "/admin/recipes", new
        {
            title = "Тест публикации", shortDescription = "Первый текст.", description = "Старый сигнал.",
            cuisine = "Домашняя", categorySlug = "main", cookingTimeMinutes = 20, difficulty = "easy",
            servings = 2, isPublished = false,
            ingredients = new[] { new { ingredientId = Id(potato), quantity = 200m, isOptional = false } },
            steps = new[] { new { instruction = "Старый шаг." } }, tags = new[] { "старая метка" }
        }, HttpStatusCode.Created));
        var recipeId = Id(created);

        Assert.DoesNotContain((await Read(visitor, "/recipes?search=%D1%81%D0%B8%D0%B3%D0%BD%D0%B0%D0%BB"))
            .GetProperty("items").EnumerateArray(), item => Id(item) == recipeId);
        await Mutate(admin, HttpMethod.Post, $"/admin/recipes/{recipeId}/publish", new { isPublished = true }, HttpStatusCode.NoContent);
        Assert.Contains((await Read(visitor, "/recipes?search=%D1%81%D0%B8%D0%B3%D0%BD%D0%B0%D0%BB"))
            .GetProperty("items").EnumerateArray(), item => Id(item) == recipeId);

        await Mutate(admin, HttpMethod.Put, $"/admin/recipes/{recipeId}", new
        {
            title = "Тест публикации", shortDescription = "Новый текст.", description = "Свежий маркер.",
            cuisine = "Домашняя", categorySlug = "main", cookingTimeMinutes = 20, difficulty = "easy",
            servings = 2, isPublished = true,
            ingredients = new[] { new { ingredientId = Id(carrot), quantity = 200m, isOptional = false } },
            steps = new[] { new { instruction = "Новый шаг." } }, tags = new[] { "новая метка" }
        }, HttpStatusCode.OK);

        Assert.DoesNotContain((await Read(visitor, "/recipes?search=%D1%81%D0%B8%D0%B3%D0%BD%D0%B0%D0%BB"))
            .GetProperty("items").EnumerateArray(), item => Id(item) == recipeId);
        foreach (var query in new[] { "свежий", "новый шаг", "новая метка", "морковь" })
        {
            Assert.Contains((await Read(visitor, $"/recipes?search={Uri.EscapeDataString(query)}"))
                .GetProperty("items").EnumerateArray(), item => Id(item) == recipeId);
        }
    }

    [Fact]
    public async Task FullTextIngredientSearchTracksAdminIngredientCategoryAndActivationEdits()
    {
        // A separate factory keeps the shared fixture's authentication rate limit out of this admin flow.
        using var searchSite = new TestSite();
        using var admin = searchSite.CreateClient();
        using var visitor = searchSite.CreateClient();
        await Mutate(admin, HttpMethod.Post, "/auth/login",
            new { email = TestSite.AdminEmail, password = searchSite.AdminPassword }, HttpStatusCode.NoContent);

        var salmon = (await Read(admin, "/admin/ingredients")).EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == "Лосось");
        var salmonId = Id(salmon);
        var categoryId = Id(salmon, "categoryId");
        var category = (await Read(admin, "/admin/ingredient-categories")).EnumerateArray()
            .Single(item => Id(item) == categoryId);
        var aliases = new[] { "арктический выбор" };
        var allergens = salmon.GetProperty("allergens").EnumerateArray().Select(item => item.GetString()!).ToArray();
        var revised = new
        {
            name = "Тестовый улов", slug = salmon.GetProperty("slug").GetString(),
            categorySlug = category.GetProperty("slug").GetString(), baseUnit = salmon.GetProperty("baseUnit").GetString(),
            isActive = true, aliases, imageUrl = salmon.GetProperty("imageUrl").GetString(),
            isVegetarian = Bool(salmon, "isVegetarian"), isVegan = Bool(salmon, "isVegan"), allergens
        };
        await Mutate(admin, HttpMethod.Put, $"/admin/ingredients/{salmonId}", revised, HttpStatusCode.OK);

        Assert.DoesNotContain(await SearchIngredients(visitor, "лосось"), item => Id(item) == salmonId);
        Assert.Contains(await SearchIngredients(visitor, "арктич"), item => Id(item) == salmonId);

        var renamedCategory = await Json(await Mutate(admin, HttpMethod.Put,
            $"/admin/ingredient-categories/{categoryId}", new { name = "Океанские продукты" }, HttpStatusCode.OK));
        Assert.DoesNotContain(await SearchIngredients(visitor, "рыба"), item => Id(item) == salmonId);
        Assert.Contains(await SearchIngredients(visitor, "океанск"), item => Id(item) == salmonId);

        var disabled = revised with { categorySlug = renamedCategory.GetProperty("slug").GetString(), isActive = false };
        await Mutate(admin, HttpMethod.Put, $"/admin/ingredients/{salmonId}", disabled, HttpStatusCode.OK);
        Assert.DoesNotContain(await SearchIngredients(visitor, "океанск"), item => Id(item) == salmonId);
        Assert.DoesNotContain(await SearchIngredients(visitor, "арктич"), item => Id(item) == salmonId);
    }

    [Fact]
    public async Task GuestMatchUsesDriedHerbsAtTheRightRatioAlongsideFreshBasil()
    {
        using var visitor = site.CreateClient();
        var basil = await FindIngredient(visitor, "Базилик");
        var herbs = await FindIngredient(visitor, "Итальянские травы");
        var recipe = await FindRecipe(visitor, "Паста с томатным соусом");
        var response = await Mutate(visitor, HttpMethod.Post, $"/recipes/{Id(recipe)}/match", new
        {
            items = new[]
            {
                new { ingredientId = Id(basil), quantity = 2m, unit = "g" },
                new { ingredientId = Id(herbs), quantity = 1m, unit = "g" }
            }
        }, HttpStatusCode.OK);
        var row = (await Json(response)).GetProperty("ingredients").EnumerateArray()
            .Single(item => Id(item, "ingredientId") == Id(basil));
        Assert.Equal(0m, row.GetProperty("missingQuantity").GetDecimal());
        var substitute = Assert.Single(row.GetProperty("substitutions").EnumerateArray());
        Assert.Equal(Id(herbs), Id(substitute, "ingredientId"));
        Assert.Equal(1m, Amount(substitute));
    }

    [Fact]
    public async Task CatalogEditorCanEditCatalogAndCannotManageAccounts()
    {
        using var roleSite = new TestSite();
        using var editor = roleSite.CreateClient();
        using var admin = roleSite.CreateClient();
        var email = $"editor-{Guid.NewGuid():N}@test.local";
        var password = TestSite.Password();
        var account = await Json(await Mutate(editor, HttpMethod.Post, "/auth/register",
            new { displayName = "Редактор", email, password, confirmPassword = password }, HttpStatusCode.Created));
        var id = Id(account);
        await Mutate(admin, HttpMethod.Post, "/auth/login", new { email = TestSite.AdminEmail, password = roleSite.AdminPassword }, HttpStatusCode.NoContent);
        await Mutate(admin, HttpMethod.Put, $"/admin/users/{id}/role", new { role = "CatalogEditor" }, HttpStatusCode.NoContent);
        await Mutate(editor, HttpMethod.Post, "/auth/login", new { email, password }, HttpStatusCode.NoContent);
        Assert.Contains((await Read(editor, "/auth/me")).GetProperty("roles").EnumerateArray(), role => role.GetString() == "CatalogEditor");
        await Mutate(editor, HttpMethod.Post, "/admin/ingredient-categories",
            new { name = $"Редакторская категория {Guid.NewGuid():N}" }, HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.GetAsync($"{Api}/admin/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.GetAsync($"{Api}/admin/dashboard")).StatusCode);
        await Mutate(editor, HttpMethod.Put, $"/admin/users/{id}/role", new { role = "Admin" }, HttpStatusCode.Forbidden);
        await Mutate(admin, HttpMethod.Put, $"/admin/users/{id}/role", new { role = "User" }, HttpStatusCode.NoContent);
        var access = await editor.GetAsync($"{Api}/admin/ingredients");
        Assert.Contains(access.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
    }

    private static async Task<JsonElement> FindIngredient(HttpClient client, string name) =>
        (await Read(client, $"/ingredients/search?query={Uri.EscapeDataString(name)}"))
            .EnumerateArray().Single(item => item.GetProperty("name").GetString() == name);

    private static async Task<JsonElement[]> SearchIngredients(HttpClient client, string query) =>
        (await Read(client, $"/ingredients/search?query={Uri.EscapeDataString(query)}")).EnumerateArray().ToArray();

    private async Task<HttpClient> NewAccount()
    {
        var client = site.CreateClient();
        var email = $"{Guid.NewGuid():N}@test.local";
        var password = TestSite.Password();
        await Mutate(client, HttpMethod.Post, "/auth/register", new { displayName = "Тест", email, password, confirmPassword = password }, HttpStatusCode.Created);
        await Mutate(client, HttpMethod.Post, "/auth/login", new { email, password }, HttpStatusCode.NoContent);
        return client;
    }

    private static async Task<JsonElement> Omelette(HttpClient client)
        => await FindRecipe(client, "Омлет с сыром");

    private static async Task<JsonElement> FindRecipe(HttpClient client, string title)
    {
        var catalog = await Read(client, $"/recipes?search={Uri.EscapeDataString(title)}");
        var id = Id(catalog.GetProperty("items")[0]);
        return await Read(client, $"/recipes/{id}");
    }

    private static async Task<JsonElement> Read(HttpClient client, string path)
    {
        using var response = await client.GetAsync(Api + path);
        Assert.True(response.IsSuccessStatusCode, $"GET {path} → {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await Json(response);
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string path, object? body)
    {
        var token = (await Read(client, "/auth/csrf")).GetProperty("token").GetString();
        using var request = new HttpRequestMessage(method, Api + path);
        request.Headers.Add("X-CSRF-TOKEN", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> Mutate(HttpClient client, HttpMethod method, string path,
        object? body, HttpStatusCode expected)
    {
        var response = await Send(client, method, path, body);
        Assert.True(response.StatusCode == expected,
            $"{method} {path} → {(int)response.StatusCode}, ожидался {(int)expected}: {await response.Content.ReadAsStringAsync()}");
        return response;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();
    private static Guid Id(JsonElement element, string key = "id") => element.GetProperty(key).GetGuid();
    private static decimal Amount(JsonElement element) => element.GetProperty("quantity").GetDecimal();
    private static bool Bool(JsonElement element, string key) => element.GetProperty(key).GetBoolean();
}
