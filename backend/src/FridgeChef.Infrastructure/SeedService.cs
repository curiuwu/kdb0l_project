using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
namespace FridgeChef.Api;

public sealed class SeedService(FridgeChefDbContext db, UserManager<ApplicationUser> users, RoleManager<IdentityRole<Guid>> roles, IConfiguration config)
{
    public async Task EnsureRolesAsync()
    {
        foreach (var role in new[] { "Admin", "CatalogEditor", "User" })
        {
            if (await roles.RoleExistsAsync(role)) continue;
            var result = await roles.CreateAsync(new IdentityRole<Guid>(role));
            if (!result.Succeeded && !await roles.RoleExistsAsync(role))
                throw new InvalidOperationException($"Не удалось создать роль {role}.");
        }
    }

    public async Task SeedAsync(CancellationToken ct)
    {
        var adminEmail = config["Seed:AdminEmail"]; var adminPassword = config["Seed:AdminPassword"];
        if (!string.IsNullOrWhiteSpace(adminEmail) && !string.IsNullOrWhiteSpace(adminPassword)) await CreateUser(adminEmail, adminPassword, "Администратор", "Admin");
        var demoEmail = config["Seed:DemoEmail"]; var demoPassword = config["Seed:DemoPassword"];
        var demoIsNew = !string.IsNullOrWhiteSpace(demoEmail) && await users.FindByEmailAsync(demoEmail) is null;
        var demo = !string.IsNullOrWhiteSpace(demoEmail) && !string.IsNullOrWhiteSpace(demoPassword) ? await CreateUser(demoEmail, demoPassword, "Анна", "User") : null;
        var seedPath = Path.Combine(AppContext.BaseDirectory, "seed", "catalog.json");
        if (File.Exists(seedPath))
        {
            if (!await db.Ingredients.AnyAsync(ct)) await LoadCatalog(seedPath, ct);
            else await AddAdditionalIngredientsAsync(seedPath, ct);
        }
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
    private async Task<ApplicationUser> CreateUser(string email, string password, string name, string role)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var user = await users.FindByEmailAsync(email);
        if (user is null)
        {
            user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, DisplayName = name };
            RequireSuccess(await users.CreateAsync(user, password));
        }
        if ((await users.GetRolesAsync(user)).Count == 0) RequireSuccess(await users.AddToRoleAsync(user, role));
        await tx.CommitAsync();
        return user;
    }

    private static void RequireSuccess(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(string.Join("; ", result.Errors.Select(error => error.Description)));
    }
    private async Task LoadCatalog(string path, CancellationToken ct) { var catalog = await ReadCatalog(path, ct); await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var categories = catalog.Categories.ToDictionary(x => x.Slug, x => new IngredientCategory { Slug = x.Slug, Name = x.Name }); db.IngredientCategories.AddRange(categories.Values);
        var recipeCategories = catalog.RecipeCategories.ToDictionary(x => x.Slug, x => new RecipeCategory { Slug = x.Slug, Name = x.Name }); db.RecipeCategories.AddRange(recipeCategories.Values); await db.SaveChangesAsync(ct);
        var ingredients = new Dictionary<string, Ingredient>(); foreach (var item in catalog.Ingredients.Concat(catalog.AdditionalIngredients ?? [])) { var ingredient = CreateIngredient(item, categories[item.Category].Id); ingredients.Add(item.Slug, ingredient); db.Ingredients.Add(ingredient); } await db.SaveChangesAsync(ct);
        foreach (var item in catalog.Recipes) { var recipe = new Recipe { Title = item.Title, ShortDescription = item.ShortDescription ?? "", Description = item.Description ?? item.ShortDescription ?? "", Cuisine = item.Cuisine ?? "Домашняя", Tags = item.Tags is { Count: > 0 } ? string.Join(',', item.Tags) : null, CategoryId = recipeCategories[item.Category].Id, CookingTimeMinutes = item.CookingTimeMinutes, Difficulty = Enum.TryParse<Difficulty>(item.Difficulty, true, out var difficulty) ? difficulty : Difficulty.Easy, Servings = item.Servings, ImageUrl = item.ImageUrl, IsPublished = item.IsPublished ?? true }; foreach (var ri in item.Ingredients) recipe.Ingredients.Add(new RecipeIngredient { IngredientId = ingredients[ri.IngredientSlug].Id, Quantity = UnitConversion.ToBase(ri.Quantity, ri.Unit), IsOptional = ri.IsOptional }); foreach (var step in item.Steps) recipe.Steps.Add(new RecipeStep { StepNumber = step.Number ?? recipe.Steps.Count + 1, Instruction = step.Instruction, DurationSeconds = step.DurationSeconds }); db.Recipes.Add(recipe); } await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct); }
    private async Task AddAdditionalIngredientsAsync(string path, CancellationToken ct)
    {
        var catalog = await ReadCatalog(path, ct);
        var additions = catalog.AdditionalIngredients ?? [];
        if (additions.Count == 0) return;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var slugs = additions.Select(item => item.Slug).ToArray();
        var names = additions.Select(item => UnitConversion.Normalize(item.Name)).ToArray();
        var present = await db.Ingredients.Where(item => slugs.Contains(item.Slug) || names.Contains(item.NormalizedName))
            .Select(item => new { item.Slug, item.NormalizedName }).ToListAsync(ct);
        foreach (var item in additions.Where(item => !present.Any(found =>
            found.Slug == item.Slug || found.NormalizedName == UnitConversion.Normalize(item.Name))))
        {
            var category = await db.IngredientCategories.FirstOrDefaultAsync(row => row.Slug == item.Category, ct);
            if (category is null)
            {
                var matchingSeed = catalog.Categories.Single(row => row.Slug == item.Category);
                category = new IngredientCategory { Slug = matchingSeed.Slug, Name = matchingSeed.Name };
                db.IngredientCategories.Add(category);
                await db.SaveChangesAsync(ct);
            }
            db.Ingredients.Add(CreateIngredient(item, category.Id));
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static Ingredient CreateIngredient(IngredientSeed item, Guid categoryId)
    {
        var flags = item.Flags ?? [];
        return new Ingredient
        {
            Slug = item.Slug, Name = item.Name, NormalizedName = UnitConversion.Normalize(item.Name), CategoryId = categoryId,
            BaseUnit = UnitConversion.Parse(item.BaseUnit), ImageUrl = item.ImageUrl,
            IsVegan = flags.Contains("vegan", StringComparer.OrdinalIgnoreCase),
            IsVegetarian = flags.Contains("vegetarian", StringComparer.OrdinalIgnoreCase),
            Aliases = (item.Aliases ?? []).Select(alias => new IngredientAlias { Alias = alias, NormalizedAlias = UnitConversion.Normalize(alias) }).ToList(),
            Allergens = (item.Allergens ?? []).Select(allergen => new IngredientAllergen { Name = UnitConversion.Normalize(allergen) }).ToList()
        };
    }

    private sealed record CatalogSeed(List<CategorySeed> Categories, List<IngredientSeed> Ingredients, List<CategorySeed> RecipeCategories, List<RecipeSeed> Recipes, List<DemoFridgeSeed>? DemoFridge, List<IngredientSeed>? AdditionalIngredients = null);
    private sealed record DemoFridgeSeed(string IngredientSlug, decimal Quantity, int? ExpiresInDays);
    private sealed record CategorySeed(string Slug, string Name); private sealed record IngredientSeed(string Slug, string Name, string BaseUnit, string Category, List<string>? Aliases, List<string>? Allergens, List<string>? Flags, string? ImageUrl); private sealed record RecipeSeed(string Slug, string Title, string? ShortDescription, string? Description, string? Cuisine, string Category, int CookingTimeMinutes, string? Difficulty, int Servings, string? ImageUrl, bool? IsPublished, List<RecipeIngredientSeed> Ingredients, List<RecipeStepSeed> Steps, List<string>? Tags); private sealed record RecipeIngredientSeed(string IngredientSlug, decimal Quantity, string Unit, bool IsOptional); private sealed record RecipeStepSeed(int? Number, string Instruction, int? DurationSeconds);
}
