using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
namespace FridgeChef.Api;

public sealed class SeedService(FridgeChefDbContext db, UserManager<ApplicationUser> users, RoleManager<IdentityRole<Guid>> roles, IConfiguration config)
{
    public async Task SeedAsync(CancellationToken ct)
    {
        foreach (var role in new[] { "Admin", "User" }) if (!await roles.RoleExistsAsync(role)) await roles.CreateAsync(new IdentityRole<Guid>(role));
        var adminEmail = config["Seed:AdminEmail"]; var adminPassword = config["Seed:AdminPassword"];
        if (!string.IsNullOrWhiteSpace(adminEmail) && !string.IsNullOrWhiteSpace(adminPassword)) await CreateUser(adminEmail, adminPassword, "Администратор", "Admin");
        var demoEmail = config["Seed:DemoEmail"]; var demoPassword = config["Seed:DemoPassword"];
        var demoIsNew = !string.IsNullOrWhiteSpace(demoEmail) && await users.FindByEmailAsync(demoEmail) is null;
        var demo = !string.IsNullOrWhiteSpace(demoEmail) && !string.IsNullOrWhiteSpace(demoPassword) ? await CreateUser(demoEmail, demoPassword, "Анна", "User") : null;
        var seedPath = Path.Combine(AppContext.BaseDirectory, "seed", "catalog.json");
        if (File.Exists(seedPath) && !await db.Ingredients.AnyAsync(ct)) await LoadCatalog(seedPath, ct);
        if (demo is not null && demoIsNew && File.Exists(seedPath))
        {
            var catalog = await ReadCatalog(seedPath, ct);
            var stock = catalog.DemoFridge ?? [];
            var slugs = stock.Select(x => x.IngredientSlug).Distinct().ToList();
            var ingredients = await db.Ingredients.Where(x => slugs.Contains(x.Slug)).ToDictionaryAsync(x => x.Slug, ct);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTimeOffset.UtcNow, "Europe/Moscow").DateTime);
            foreach (var item in stock)
            {
                if (!ingredients.TryGetValue(item.IngredientSlug, out var ingredient)) continue;
                db.FridgeItems.Add(new FridgeItem
                {
                    UserId = demo.Id,
                    IngredientId = ingredient.Id,
                    Quantity = item.Quantity,
                    ExpirationDate = item.ExpiresInDays is { } days ? today.AddDays(days) : null
                });
            }
            await db.SaveChangesAsync(ct);
        }
    }
    private static async Task<CatalogSeed> ReadCatalog(string path, CancellationToken ct) =>
        JsonSerializer.Deserialize<CatalogSeed>(await File.ReadAllTextAsync(path, ct), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
        ?? throw new InvalidOperationException("Некорректный seed-файл.");
    private async Task<ApplicationUser> CreateUser(string email, string password, string name, string role) { var user = await users.FindByEmailAsync(email); if (user is null) { user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, DisplayName = name }; var result = await users.CreateAsync(user, password); if (!result.Succeeded) throw new InvalidOperationException(string.Join("; ", result.Errors.Select(x => x.Description))); } if (!await users.IsInRoleAsync(user, role)) await users.AddToRoleAsync(user, role); return user; }
    private async Task LoadCatalog(string path, CancellationToken ct) { var catalog = await ReadCatalog(path, ct); await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var categories = catalog.Categories.ToDictionary(x => x.Slug, x => new IngredientCategory { Slug = x.Slug, Name = x.Name }); db.IngredientCategories.AddRange(categories.Values);
        var recipeCategories = catalog.RecipeCategories.ToDictionary(x => x.Slug, x => new RecipeCategory { Slug = x.Slug, Name = x.Name }); db.RecipeCategories.AddRange(recipeCategories.Values); await db.SaveChangesAsync(ct);
        var ingredients = new Dictionary<string, Ingredient>(); foreach (var item in catalog.Ingredients) { var flags = item.Flags ?? []; var ingredient = new Ingredient { Slug = item.Slug, Name = item.Name, NormalizedName = UnitConversion.Normalize(item.Name), CategoryId = categories[item.Category].Id, BaseUnit = UnitConversion.Parse(item.BaseUnit), ImageUrl = item.ImageUrl, IsVegan = flags.Contains("vegan", StringComparer.OrdinalIgnoreCase), IsVegetarian = flags.Contains("vegetarian", StringComparer.OrdinalIgnoreCase) }; ingredients.Add(item.Slug, ingredient); db.Ingredients.Add(ingredient); foreach (var alias in item.Aliases ?? []) db.IngredientAliases.Add(new IngredientAlias { Ingredient = ingredient, Alias = alias, NormalizedAlias = UnitConversion.Normalize(alias) }); foreach (var allergen in item.Allergens ?? []) db.IngredientAllergens.Add(new IngredientAllergen { Ingredient = ingredient, Name = allergen }); } await db.SaveChangesAsync(ct);
        foreach (var item in catalog.Recipes) { var recipe = new Recipe { Title = item.Title, ShortDescription = item.ShortDescription ?? "", Description = item.Description ?? item.ShortDescription ?? "", Cuisine = item.Cuisine ?? "Домашняя", Tags = item.Tags is { Count: > 0 } ? string.Join(',', item.Tags) : null, CategoryId = recipeCategories[item.Category].Id, CookingTimeMinutes = item.CookingTimeMinutes, Difficulty = Enum.TryParse<Difficulty>(item.Difficulty, true, out var difficulty) ? difficulty : Difficulty.Easy, Servings = item.Servings, ImageUrl = item.ImageUrl, IsPublished = item.IsPublished ?? true }; foreach (var ri in item.Ingredients) recipe.Ingredients.Add(new RecipeIngredient { IngredientId = ingredients[ri.IngredientSlug].Id, Quantity = UnitConversion.ToBase(ri.Quantity, ri.Unit), IsOptional = ri.IsOptional }); foreach (var step in item.Steps) recipe.Steps.Add(new RecipeStep { StepNumber = step.Number ?? recipe.Steps.Count + 1, Instruction = step.Instruction, DurationSeconds = step.DurationSeconds }); db.Recipes.Add(recipe); } await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct); }
    private sealed record CatalogSeed(List<CategorySeed> Categories, List<IngredientSeed> Ingredients, List<CategorySeed> RecipeCategories, List<RecipeSeed> Recipes, List<DemoFridgeSeed>? DemoFridge);
    private sealed record DemoFridgeSeed(string IngredientSlug, decimal Quantity, int? ExpiresInDays);
    private sealed record CategorySeed(string Slug, string Name); private sealed record IngredientSeed(string Slug, string Name, string BaseUnit, string Category, List<string>? Aliases, List<string>? Allergens, List<string>? Flags, string? ImageUrl); private sealed record RecipeSeed(string Slug, string Title, string? ShortDescription, string? Description, string? Cuisine, string Category, int CookingTimeMinutes, string? Difficulty, int Servings, string? ImageUrl, bool? IsPublished, List<RecipeIngredientSeed> Ingredients, List<RecipeStepSeed> Steps, List<string>? Tags); private sealed record RecipeIngredientSeed(string IngredientSlug, decimal Quantity, string Unit, bool IsOptional); private sealed record RecipeStepSeed(int? Number, string Instruction, int? DurationSeconds);
}
