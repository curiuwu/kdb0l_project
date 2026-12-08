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
    public async Task FavoritesShoppingAndTransferPersistAndTransferCanBeRetried()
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
        var purchaseId = Id(list[0]);
        await Mutate(account, HttpMethod.Put, $"/shopping-list/{purchaseId}", new { isCompleted = true }, HttpStatusCode.NoContent);
        var transfer = new { itemIds = new[] { purchaseId }, confirmed = true };
        await Mutate(account, HttpMethod.Post, "/shopping-list/transfer-to-fridge", transfer, HttpStatusCode.NoContent);
        await Mutate(account, HttpMethod.Post, "/shopping-list/transfer-to-fridge", transfer, HttpStatusCode.NoContent);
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
        await Mutate(account, HttpMethod.Put, $"/shopping-list/{itemId}", new { isCompleted = true }, HttpStatusCode.NoContent);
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
