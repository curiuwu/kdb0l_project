using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Security.Claims;
using System.Text.Json;

namespace FridgeChef.Api;

public static class AdminEndpoints
{
    public static void MapAdminEndpoints(this RouteGroupBuilder api)
    {
        var admin = api.MapGroup("/admin").RequireAuthorization(policy => policy.RequireRole(AdminRoles.Admin, AdminRoles.Editor));

        admin.MapGet("/dashboard", async (FridgeChefDbContext db, CancellationToken ct) => Results.Ok(new AdminDashboardDto(
            await db.Users.CountAsync(ct),
            await db.Users.CountAsync(user => user.IsDisabled, ct),
            await db.Recipes.CountAsync(ct),
            await db.Recipes.CountAsync(recipe => recipe.IsPublished, ct),
            await db.Ingredients.CountAsync(ingredient => ingredient.IsActive, ct),
            await db.CookingHistory.CountAsync(ct))))
            .RequireAuthorization(policy => policy.RequireRole(AdminRoles.Admin));

        admin.MapGet("/users", async (string? search, int? page, int? pageSize, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var query = db.Users.AsQueryable();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLower();
                query = query.Where(user => user.Email!.ToLower().Contains(term) || user.DisplayName.ToLower().Contains(term));
            }
            var size = Math.Clamp(pageSize.GetValueOrDefault(20), 1, 100);
            var current = Math.Clamp(page.GetValueOrDefault(1), 1, 1_000_000);
            var total = await query.CountAsync(ct);
            var users = await query.OrderBy(user => user.Email).Skip((current - 1) * size).Take(size)
                .Select(user => new { user.Id, user.DisplayName, user.Email, user.IsDisabled })
                .ToListAsync(ct);
            var roles = await AdminRoles.ForUsersAsync(db, users.Select(user => user.Id).ToArray(), ct);
            return Results.Ok(new PagedResult<AdminUserDto>(users.Select(user => new AdminUserDto(
                user.Id, user.DisplayName, user.Email ?? "", user.IsDisabled, roles[user.Id].ToArray())).ToList(),
                total, current, size));
        }).RequireAuthorization(policy => policy.RequireRole(AdminRoles.Admin));

        admin.MapPut("/users/{id:guid}/role", AdminRoles.UpdateAsync)
            .RequireAuthorization(policy => policy.RequireRole(AdminRoles.Admin));

        admin.MapPatch("/users/{id:guid}/status", async (Guid id, AdminUserStatusRequest request, ClaimsPrincipal principal,
            FridgeChefDbContext db, UserManager<ApplicationUser> users, CancellationToken ct) =>
        {
            var actorId = EndpointMappings.UserId(principal);
            if (request.IsDisabled && id == actorId)
                throw new ArgumentException("Администратор не может отключить собственную учётную запись.");
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var actor = await db.Users.FindAsync([actorId], ct);
            if (actor is null || actor.IsDisabled || !await users.IsInRoleAsync(actor, AdminRoles.Admin)) return Results.Forbid();
            var user = await db.Users.FindAsync([id], ct) ?? throw new KeyNotFoundException("Пользователь не найден.");
            user.IsDisabled = request.IsDisabled;
            AdminRoles.EnsureUpdated(await users.UpdateSecurityStampAsync(user));
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole(AdminRoles.Admin));

        admin.MapGet("/ingredients", async (FridgeChefDbContext db, CancellationToken ct) =>
        {
            var ingredients = await db.Ingredients.AsNoTracking().Include(ingredient => ingredient.Category)
                .OrderBy(ingredient => ingredient.Name).ToListAsync(ct);
            return Results.Ok(ingredients.Select(ToIngredientDto));
        });

        admin.MapPost("/ingredients", async (AdminIngredientUpsertRequest request, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var ingredient = await CreateIngredientAsync(request, db, ct);
            await db.SaveChangesAsync(ct);
            await db.Entry(ingredient).Reference(item => item.Category).LoadAsync(ct);
            return Results.Created($"/api/v1/admin/ingredients/{ingredient.Id}", ToIngredientDto(ingredient));
        });

        admin.MapPut("/ingredients/{id:guid}", async (Guid id, AdminIngredientUpsertRequest request, FridgeChefDbContext db, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var ingredient = await db.Ingredients.FirstOrDefaultAsync(item => item.Id == id, ct)
                ?? throw new KeyNotFoundException("Ингредиент не найден.");
            if (UnitConversion.Parse(request.BaseUnit) != ingredient.BaseUnit
                && (await db.FridgeItems.AnyAsync(x => x.IngredientId == id, ct)
                    || await db.RecipeIngredients.AnyAsync(x => x.IngredientId == id, ct)
                    || await db.ShoppingListItems.AnyAsync(x => x.IngredientId == id, ct)))
                throw new ArgumentException("Единицу измерения ингредиента с существующими записями изменить нельзя.");
            var category = await CategoryAsync(request.CategorySlug, db, ct);
            ApplyIngredient(ingredient, request, category);
            ingredient.Aliases = CreateAliases(request.Aliases);
            ingredient.Allergens = CreateAllergens(request.Allergens);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            await db.Entry(ingredient).Reference(item => item.Category).LoadAsync(ct);
            return Results.Ok(ToIngredientDto(ingredient));
        });

        admin.MapDelete("/ingredients/{id:guid}", async (Guid id, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var ingredient = await db.Ingredients.FindAsync([id], ct) ?? throw new KeyNotFoundException("Ингредиент не найден.");
            ingredient.IsActive = false;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        admin.MapGet("/ingredient-categories", async (FridgeChefDbContext db, CancellationToken ct) => Results.Ok(await db.IngredientCategories.OrderBy(category => category.Name).ToListAsync(ct)));
        admin.MapPost("/ingredient-categories", async (AdminCategoryRequest request, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var category = new IngredientCategory { Name = Required(request.Name, "Название категории"), Slug = Slug(request.Name) };
            db.IngredientCategories.Add(category);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/admin/ingredient-categories/{category.Id}", category);
        });
        admin.MapPut("/ingredient-categories/{id:guid}", async (Guid id, AdminCategoryRequest request, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var category = await db.IngredientCategories.FindAsync([id], ct) ?? throw new KeyNotFoundException("Категория не найдена.");
            category.Name = Required(request.Name, "Название категории"); category.Slug = Slug(request.Name);
            await db.SaveChangesAsync(ct); return Results.Ok(category);
        });

        admin.MapGet("/recipe-categories", async (FridgeChefDbContext db, CancellationToken ct) => Results.Ok(await db.RecipeCategories.OrderBy(category => category.Name).ToListAsync(ct)));
        admin.MapPost("/recipe-categories", async (AdminCategoryRequest request, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var category = new RecipeCategory { Name = Required(request.Name, "Название категории"), Slug = Slug(request.Name) };
            db.RecipeCategories.Add(category); await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/admin/recipe-categories/{category.Id}", category);
        });
        admin.MapPut("/recipe-categories/{id:guid}", async (Guid id, AdminCategoryRequest request, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var category = await db.RecipeCategories.FindAsync([id], ct) ?? throw new KeyNotFoundException("Категория не найдена.");
            category.Name = Required(request.Name, "Название категории"); category.Slug = Slug(request.Name);
            await db.SaveChangesAsync(ct); return Results.Ok(category);
        });

        admin.MapGet("/recipes", async (FridgeChefDbContext db, CancellationToken ct) =>
        {
            var recipes = await db.Recipes.AsNoTracking().Include(recipe => recipe.Category).ToListAsync(ct);
            return Results.Ok(recipes.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Select(ToRecipeListDto));
        });
        admin.MapGet("/recipes/{id:guid}", async (Guid id, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var recipe = await RecipeWithDetailsAsync(id, db, ct);
            return Results.Ok(ToRecipeEditorDto(recipe));
        });
        admin.MapPost("/recipes", async (AdminRecipeRequest request, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var recipe = new Recipe();
            await ApplyRecipeAsync(recipe, request, db, ct);
            db.Recipes.Add(recipe);
            await db.SaveChangesAsync(ct);
            await db.Entry(recipe).Reference(item => item.Category).LoadAsync(ct);
            return Results.Created($"/api/v1/admin/recipes/{recipe.Id}", ToRecipeListDto(recipe));
        });
        admin.MapPut("/recipes/{id:guid}", async (Guid id, AdminRecipeRequest request, FridgeChefDbContext db, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var recipe = await RecipeWithDetailsAsync(id, db, ct);
            db.RecipeIngredients.RemoveRange(recipe.Ingredients);
            db.RecipeSteps.RemoveRange(recipe.Steps);
            await db.SaveChangesAsync(ct);
            recipe.Ingredients.Clear(); recipe.Steps.Clear();
            await ApplyRecipeAsync(recipe, request, db, ct);
            db.RecipeIngredients.AddRange(recipe.Ingredients);
            db.RecipeSteps.AddRange(recipe.Steps);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            await db.Entry(recipe).Reference(item => item.Category).LoadAsync(ct);
            return Results.Ok(ToRecipeListDto(recipe));
        });
        admin.MapDelete("/recipes/{id:guid}", async (Guid id, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var recipe = await db.Recipes.FindAsync([id], ct) ?? throw new KeyNotFoundException("Рецепт не найден.");
            recipe.IsPublished = false;
            recipe.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
        admin.MapPost("/recipes/{id:guid}/publish", async (Guid id, AdminPublishRecipeRequest request, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var recipe = await db.Recipes.FindAsync([id], ct) ?? throw new KeyNotFoundException("Рецепт не найден.");
            recipe.IsPublished = request.IsPublished;
            recipe.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static async Task<Ingredient> CreateIngredientAsync(AdminIngredientUpsertRequest request, FridgeChefDbContext db, CancellationToken ct)
    {
        var ingredient = new Ingredient();
        ApplyIngredient(ingredient, request, await CategoryAsync(request.CategorySlug, db, ct));
        ingredient.Aliases = CreateAliases(request.Aliases);
        ingredient.Allergens = CreateAllergens(request.Allergens);
        db.Ingredients.Add(ingredient);
        return ingredient;
    }

    private static void ApplyIngredient(Ingredient ingredient, AdminIngredientUpsertRequest request, IngredientCategory category)
    {
        ingredient.Name = Required(request.Name, "Название ингредиента");
        ingredient.NormalizedName = UnitConversion.Normalize(request.Name);
        ingredient.Slug = string.IsNullOrWhiteSpace(request.Slug) ? Slug(request.Name) : Slug(request.Slug);
        ingredient.BaseUnit = UnitConversion.Parse(request.BaseUnit);
        ingredient.CategoryId = category.Id;
        ingredient.IsActive = request.IsActive;
        ingredient.ImageUrl = string.IsNullOrWhiteSpace(request.ImageUrl) ? null : request.ImageUrl.Trim();
        ingredient.IsVegetarian = request.IsVegetarian;
        ingredient.IsVegan = request.IsVegan;
        if (ingredient.IsVegan) ingredient.IsVegetarian = true;
    }

    private static List<IngredientAlias> CreateAliases(IReadOnlyList<string>? aliases) => (aliases ?? [])
        .Where(alias => !string.IsNullOrWhiteSpace(alias)).Select(alias => new IngredientAlias { Alias = alias.Trim(), NormalizedAlias = UnitConversion.Normalize(alias) })
        .GroupBy(alias => alias.NormalizedAlias).Select(group => group.First()).ToList();
    private static List<IngredientAllergen> CreateAllergens(IReadOnlyList<string>? allergens) => (allergens ?? [])
        .Where(allergen => !string.IsNullOrWhiteSpace(allergen)).Select(allergen => new IngredientAllergen { Name = UnitConversion.Normalize(allergen) })
        .GroupBy(allergen => allergen.Name).Select(group => group.First()).ToList();

    private static async Task<IngredientCategory> CategoryAsync(string slug, FridgeChefDbContext db, CancellationToken ct) =>
        await db.IngredientCategories.FirstOrDefaultAsync(category => category.Slug == slug, ct) ?? throw new KeyNotFoundException("Категория не найдена.");

    private static async Task<Recipe> RecipeWithDetailsAsync(Guid id, FridgeChefDbContext db, CancellationToken ct) =>
        await db.Recipes.AsSplitQuery().Include(recipe => recipe.Category).Include(recipe => recipe.Ingredients).ThenInclude(ingredient => ingredient.Ingredient)
            .Include(recipe => recipe.Steps).FirstOrDefaultAsync(recipe => recipe.Id == id, ct) ?? throw new KeyNotFoundException("Рецепт не найден.");

    private static async Task ApplyRecipeAsync(Recipe recipe, AdminRecipeRequest request, FridgeChefDbContext db, CancellationToken ct)
    {
        if (request.Servings is < 1 or > 100 || request.CookingTimeMinutes is < 1 or > 1440) throw new ArgumentException("Проверьте количество порций и время приготовления.");
        var category = await db.RecipeCategories.FirstOrDefaultAsync(item => item.Slug == request.CategorySlug, ct) ?? throw new KeyNotFoundException("Категория рецепта не найдена.");
        var ingredientRequests = request.Ingredients ?? [];
        if (ingredientRequests.Count > 100 || !ingredientRequests.Any(x => !x.IsOptional))
            throw new ArgumentException("Добавьте от 1 до 100 ингредиентов. Хотя бы один должен быть обязательным.");
        if (ingredientRequests.GroupBy(item => item.IngredientId).Any(group => group.Count() > 1)) throw new ArgumentException("Ингредиент не должен повторяться в рецепте.");
        var ingredientIds = ingredientRequests.Select(item => item.IngredientId).ToList();
        var ingredients = await db.Ingredients.Where(item => ingredientIds.Contains(item.Id) && item.IsActive).ToDictionaryAsync(item => item.Id, ct);
        if (ingredients.Count != ingredientIds.Count) throw new KeyNotFoundException("Один или несколько ингредиентов не найдены.");
        recipe.Title = Required(request.Title, "Название рецепта"); recipe.ShortDescription = string.IsNullOrWhiteSpace(request.ShortDescription) ? recipe.Title : request.ShortDescription.Trim(); recipe.Description = Required(request.Description, "Описание рецепта");
        recipe.ImageUrl = string.IsNullOrWhiteSpace(request.ImageUrl) ? null : request.ImageUrl.Trim(); recipe.Cuisine = Required(request.Cuisine, "Кухня");
        recipe.CategoryId = category.Id; recipe.CookingTimeMinutes = request.CookingTimeMinutes; recipe.Difficulty = ParseDifficulty(request.Difficulty); recipe.Servings = request.Servings;
        recipe.IsPublished = request.IsPublished;
        recipe.UpdatedAt = DateTimeOffset.UtcNow;
        recipe.Tags = JsonSerializer.Serialize((request.Tags ?? []).Where(tag => !string.IsNullOrWhiteSpace(tag)).Select(tag => tag.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        recipe.Ingredients = ingredientRequests.Select(item => new RecipeIngredient
        {
            Recipe = recipe, IngredientId = item.IngredientId, IsOptional = item.IsOptional,
            Quantity = UnitConversion.ValidatedAmount(item.Quantity, UnitConversion.Display(ingredients[item.IngredientId].BaseUnit), ingredients[item.IngredientId].BaseUnit)
        }).ToList();
        var steps = request.Steps ?? [];
        if (steps.Count is 0 or > 100) throw new ArgumentException("Добавьте от 1 до 100 шагов приготовления.");
        recipe.Steps = steps.Select((step, index) => new RecipeStep { Recipe = recipe, StepNumber = index + 1, Instruction = Required(step.Instruction, "Текст шага"), DurationSeconds = step.DurationSeconds is > 0 ? step.DurationSeconds : null }).ToList();
    }

    private static AdminIngredientDto ToIngredientDto(Ingredient ingredient) => new(ingredient.Id, ingredient.Name, ingredient.Slug, ingredient.CategoryId, ingredient.Category.Name, UnitConversion.Display(ingredient.BaseUnit), ingredient.IsActive, ingredient.ImageUrl, ingredient.IsVegetarian, ingredient.IsVegan, ingredient.Aliases.Select(alias => alias.Alias).ToList(), ingredient.Allergens.Select(allergen => allergen.Name).ToList());
    private static AdminRecipeListDto ToRecipeListDto(Recipe recipe) => new(recipe.Id, recipe.Title, recipe.ShortDescription, recipe.Description, recipe.ImageUrl, recipe.Category.Name, recipe.Cuisine, recipe.CookingTimeMinutes, recipe.Difficulty.ToString(), recipe.Servings, recipe.IsPublished, RecommendationService.ReadTags(recipe.Tags));
    private static AdminRecipeEditorDto ToRecipeEditorDto(Recipe recipe) => new(ToRecipeListDto(recipe), recipe.Ingredients.OrderBy(item => item.Ingredient.Name).Select(item => new AdminRecipeIngredientDto(item.IngredientId, item.Ingredient.Name, item.Quantity, UnitConversion.Display(item.Ingredient.BaseUnit), item.IsOptional)).ToList(), recipe.Steps.OrderBy(step => step.StepNumber).Select(step => new AdminRecipeStepDto(step.StepNumber, step.Instruction, step.DurationSeconds)).ToList());
    private static Difficulty ParseDifficulty(string? value) => value?.Trim().ToLowerInvariant() switch { "easy" or "лёгкий" or "легкий" => Difficulty.Easy, "medium" or "средний" => Difficulty.Medium, "hard" or "сложный" => Difficulty.Hard, _ => throw new ArgumentException("Недопустимая сложность.") };
    private static string Required(string? value, string field) => string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"{field} обязательно.") : value.Trim();
    private static string Slug(string value) => UnitConversion.Normalize(Required(value, "Slug")).Replace(' ', '-');
}

public record AdminDashboardDto(int Users, int DisabledUsers, int Recipes, int PublishedRecipes, int ActiveIngredients, int CookedMeals);
public record AdminUserDto(Guid Id, string DisplayName, string Email, bool IsDisabled, IReadOnlyList<string> Roles);
public record AdminUserStatusRequest(bool IsDisabled);
public record AdminIngredientUpsertRequest(string Name, string? Slug, string CategorySlug, string BaseUnit, bool IsActive = true, IReadOnlyList<string>? Aliases = null, string? ImageUrl = null, bool IsVegetarian = false, bool IsVegan = false, IReadOnlyList<string>? Allergens = null);
public record AdminIngredientDto(Guid Id, string Name, string Slug, Guid CategoryId, string Category, string BaseUnit, bool IsActive, string? ImageUrl, bool IsVegetarian, bool IsVegan, IReadOnlyList<string> Aliases, IReadOnlyList<string> Allergens);
public record AdminCategoryRequest(string Name);
public record AdminRecipeIngredientRequest(Guid IngredientId, decimal Quantity, bool IsOptional = false);
public record AdminRecipeStepRequest(string Instruction, int? DurationSeconds);
public record AdminRecipeRequest(string Title, string Description, string? ImageUrl, string Cuisine, string CategorySlug, int CookingTimeMinutes, string Difficulty, int Servings, bool IsPublished, IReadOnlyList<AdminRecipeIngredientRequest>? Ingredients, IReadOnlyList<AdminRecipeStepRequest>? Steps, string? ShortDescription = null, IReadOnlyList<string>? Tags = null);
public record AdminRecipeListDto(Guid Id, string Title, string ShortDescription, string Description, string? ImageUrl, string Category, string Cuisine, int CookingTimeMinutes, string Difficulty, int Servings, bool IsPublished, IReadOnlyList<string> Tags);
public record AdminRecipeIngredientDto(Guid IngredientId, string Name, decimal Quantity, string Unit, bool IsOptional);
public record AdminRecipeStepDto(int Number, string Instruction, int? DurationSeconds);
public record AdminRecipeEditorDto(AdminRecipeListDto Recipe, IReadOnlyList<AdminRecipeIngredientDto> Ingredients, IReadOnlyList<AdminRecipeStepDto> Steps);
public record AdminPublishRecipeRequest(bool IsPublished = true);
