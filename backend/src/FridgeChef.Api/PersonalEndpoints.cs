using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace FridgeChef.Api;

public static class PersonalEndpoints
{
    public static void MapPersonalEndpoints(this RouteGroupBuilder api)
    {
        var authenticated = api.MapGroup("").RequireAuthorization();

        authenticated.MapGet("/favorites", async (ClaimsPrincipal principal, FridgeChefDbContext db, IRecommendationService recommendations, CancellationToken ct) =>
        {
            var userId = EndpointMappings.UserId(principal);
            var favorites = await db.Favorites.Where(favorite => favorite.UserId == userId && favorite.Recipe.IsPublished)
                .Select(favorite => new { favorite.RecipeId, favorite.Recipe.CreatedAt }).ToListAsync(ct);
            var allMatches = (await recommendations.GetAsync(userId, null, ct)).ToDictionary(recipe => recipe.Id);
            var result = new List<RecipeDto>();
            foreach (var recipeId in favorites.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.RecipeId).Select(x => x.RecipeId))
                result.Add(allMatches.TryGetValue(recipeId, out var recipe)
                    ? recipe
                    : await recommendations.MatchAsync(recipeId, userId, new RecipeMatchRequest(null), ct));
            return Results.Ok(result);
        });

        authenticated.MapPost("/favorites/{recipeId:guid}", async (Guid recipeId, ClaimsPrincipal principal, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var userId = EndpointMappings.UserId(principal);
            if (!await db.Recipes.AnyAsync(recipe => recipe.Id == recipeId && recipe.IsPublished, ct))
                throw new KeyNotFoundException("Рецепт не найден.");

            if (!await db.Favorites.AnyAsync(favorite => favorite.UserId == userId && favorite.RecipeId == recipeId, ct))
            {
                db.Favorites.Add(new Favorite { UserId = userId, RecipeId = recipeId });
                await db.SaveChangesAsync(ct);
            }

            return Results.NoContent();
        });

        authenticated.MapDelete("/favorites/{recipeId:guid}", async (Guid recipeId, ClaimsPrincipal principal, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var favorite = await db.Favorites.FindAsync([EndpointMappings.UserId(principal), recipeId], ct);
            if (favorite is not null)
            {
                db.Favorites.Remove(favorite);
                await db.SaveChangesAsync(ct);
            }

            return Results.NoContent();
        });

        authenticated.MapGet("/shopping-list", async (ClaimsPrincipal principal, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var userId = EndpointMappings.UserId(principal);
            var items = await db.ShoppingListItems.Where(item => item.UserId == userId)
                .Include(item => item.Ingredient).ThenInclude(ingredient => ingredient.Category)
                .OrderBy(item => item.IsCompleted).ThenBy(item => item.Ingredient.Name)
                .ToListAsync(ct);
            return Results.Ok(items.Select(ToShoppingDto));
        });

        authenticated.MapPost("/shopping-list", async (ShoppingItemRequest request, ClaimsPrincipal principal, FridgeChefDbContext db, CancellationToken ct) =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var item = await AddOrMergeShoppingItemAsync(request.IngredientId, request.Quantity, request.Unit, false, EndpointMappings.UserId(principal), db, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            await db.Entry(item).Reference(shopping => shopping.Ingredient).LoadAsync(ct);
            await db.Entry(item.Ingredient).Reference(ingredient => ingredient.Category).LoadAsync(ct);
            return Results.Created($"/api/v1/shopping-list/{item.Id}", ToShoppingDto(item));
        });

        authenticated.MapPut("/shopping-list/{id:guid}", async (Guid id, ShoppingListUpdateRequest request, ClaimsPrincipal principal, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var userId = EndpointMappings.UserId(principal);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var item = await db.ShoppingListItems.Include(shopping => shopping.Ingredient)
                .FirstOrDefaultAsync(shopping => shopping.Id == id && shopping.UserId == userId, ct);
            if (item is null)
            {
                if (request.IsCompleted == true) return Results.NoContent();
                throw new KeyNotFoundException("Позиция списка покупок не найдена.");
            }
            if (request.Quantity is not null)
            {
                item.Quantity = UnitConversion.ValidatedAmount(request.Quantity.Value,
                    request.Unit ?? UnitConversion.Display(item.Unit), item.Unit);
            }
            if (request.IsCompleted == true)
            {
                db.FridgeItems.Add(new FridgeItem { UserId = userId, IngredientId = item.IngredientId, Quantity = item.Quantity });
                db.ShoppingListItems.Remove(item);
            }
            else if (request.IsCompleted == false) item.IsCompleted = false;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.NoContent();
        });

        authenticated.MapDelete("/shopping-list/{id:guid}", async (Guid id, ClaimsPrincipal principal, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var item = await db.ShoppingListItems.FirstOrDefaultAsync(shopping => shopping.Id == id && shopping.UserId == EndpointMappings.UserId(principal), ct)
                ?? throw new KeyNotFoundException("Позиция списка покупок не найдена.");
            db.ShoppingListItems.Remove(item);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        authenticated.MapDelete("/shopping-list/completed", async (ClaimsPrincipal principal, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var userId = EndpointMappings.UserId(principal);
            db.ShoppingListItems.RemoveRange(db.ShoppingListItems.Where(item => item.UserId == userId && item.IsCompleted));
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        authenticated.MapPost("/shopping-list/from-recipes", async (ShoppingFromRecipesRequest request, ClaimsPrincipal principal, FridgeChefDbContext db, CancellationToken ct) =>
        {
            if (request.RecipeIds is null || request.RecipeIds.Count is 0 or > 100)
                throw new ArgumentException("Выберите от одного до ста рецептов.");
            var userId = EndpointMappings.UserId(principal);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var recipes = await db.Recipes.Where(recipe => request.RecipeIds.Contains(recipe.Id) && recipe.IsPublished)
                .Include(recipe => recipe.Ingredients).ThenInclude(ingredient => ingredient.Ingredient)
                .ToListAsync(ct);
            if (recipes.Count != request.RecipeIds.Distinct().Count()) throw new KeyNotFoundException("Один или несколько рецептов не найдены.");

            var needed = recipes.SelectMany(recipe => recipe.Ingredients.Where(ingredient => !ingredient.IsOptional)
                    .Select(ingredient => new
                    {
                        ingredient.IngredientId,
                        ingredient.Ingredient,
                        Quantity = RecommendationService.Scale(ingredient.Quantity, request.ServingsFor(recipe.Id, recipe.Servings), recipe.Servings)
                    }))
                .GroupBy(item => item.IngredientId)
                .OrderBy(group => group.Key)
                .Select(group => new IngredientDemand(group.First().Ingredient, group.Sum(item => item.Quantity)));
            var preferences = await db.Preferences.AsNoTracking().SingleOrDefaultAsync(item => item.UserId == userId, ct);
            var localToday = EndpointMappings.LocalDate(preferences?.TimeZone);
            var stock = await db.FridgeItems.AsNoTracking().Where(item => item.UserId == userId)
                .Where(item => item.ExpirationDate == null || item.ExpirationDate >= localToday)
                .Select(item => new { item.IngredientId, item.Quantity, item.ExpirationDate }).ToListAsync(ct);
            var available = IngredientAllocator.CombineStock(stock.Select(item =>
                (item.IngredientId, item.Quantity, item.ExpirationDate)), localToday);
            var substitutes = await IngredientAllocator.LoadSubstitutesAsync(db, available, ct);
            var plan = IngredientAllocator.Plan(needed, available, substitutes, RecommendationService.AllowedFor(preferences));

            foreach (var row in plan.Where(row => row.Missing > 0m))
                await AddOrMergeShoppingItemAsync(row.Demand.Ingredient.Id, Math.Ceiling(row.Missing * 1000m) / 1000m,
                    null, false, userId, db, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.NoContent();
        });

        authenticated.MapPost("/shopping-list/transfer-to-fridge", async (ShoppingTransferRequest request, ClaimsPrincipal principal, FridgeChefDbContext db, CancellationToken ct) =>
        {
            if (!request.Confirmed) throw new ArgumentException("Подтвердите перенос покупок в холодильник.");
            var userId = EndpointMappings.UserId(principal);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var requestedItems = request.Items?.ToList() ?? request.ItemIds?.Select(id => new ShoppingTransferItemRequest(id, null, request.ExpirationDates?.GetValueOrDefault(id))).ToList() ?? new List<ShoppingTransferItemRequest>();
            if (requestedItems.Count is 0 or > 250) throw new ArgumentException("Выберите от одной до 250 позиций для переноса.");
            if (requestedItems.GroupBy(item => item.ItemId).Any(group => group.Count() > 1)) throw new ArgumentException("Позиция передана повторно.");
            var requestedIds = requestedItems.Select(item => item.ItemId).ToList();
            var items = await db.ShoppingListItems.Where(item => item.UserId == userId && item.IsCompleted && requestedIds.Contains(item.Id))
                .Include(item => item.Ingredient).ToListAsync(ct);
            if (items.Count == 0) return Results.NoContent();
            if (items.Count != requestedIds.Count) throw new ArgumentException("Можно перенести только отмеченные позиции.");

            foreach (var item in items)
            {
                var submitted = requestedItems.Single(requested => requested.ItemId == item.Id);
                var quantity = UnitConversion.ValidatedAmount(submitted.Quantity ?? item.Quantity,
                    UnitConversion.Display(item.Unit), item.Unit);
                db.FridgeItems.Add(new FridgeItem { UserId = userId, IngredientId = item.IngredientId, Quantity = quantity, ExpirationDate = submitted.ExpirationDate });
                if (quantity < item.Quantity)
                    await AddOrMergeShoppingItemAsync(item.IngredientId, item.Quantity - quantity, null, false, userId, db, ct);
                db.ShoppingListItems.Remove(item);
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.NoContent();
        });

        authenticated.MapGet("/history", async (ClaimsPrincipal principal, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var userId = EndpointMappings.UserId(principal);
            var history = await db.CookingHistory.Where(item => item.UserId == userId).ToListAsync(ct);
            return Results.Ok(history.OrderByDescending(item => item.CookedAt).ThenBy(item => item.Id).Select(item => new CookingHistoryDto(item.Id, item.RecipeId, item.RecipeTitle, item.Servings, item.CookedAt, item.ProductsDeducted,
                item.Items.Select(snapshot => new CookingHistoryItemDto(snapshot.IngredientId, snapshot.IngredientName, snapshot.Quantity, UnitConversion.Display(snapshot.Unit))).ToList())));
        });

        authenticated.MapGet("/preferences", async (ClaimsPrincipal principal, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var userId = EndpointMappings.UserId(principal);
            var preferences = await db.Preferences.FirstOrDefaultAsync(preference => preference.UserId == userId, ct);
            if (preferences is null) return Results.Ok(new PreferencesDto(null, false, false, false, "Europe/Moscow", [], [], []));
            return Results.Ok(ToPreferencesDto(preferences));
        });

        authenticated.MapPut("/preferences", async (PersonalPreferencesRequest request, ClaimsPrincipal principal, FridgeChefDbContext db, CancellationToken ct) =>
        {
            if (request.PreferredCookingTimeMinutes is <= 0) throw new ArgumentException("Предпочтительное время должно быть положительным.");
            var zone = string.IsNullOrWhiteSpace(request.TimeZone) ? "Europe/Moscow" : request.TimeZone.Trim();
            _ = EndpointMappings.LocalDate(zone);
            var categoryIds = request.PreferredCategoryIds?.Distinct().ToArray() ?? [];
            if (categoryIds.Length != 0 && await db.RecipeCategories.CountAsync(category => categoryIds.Contains(category.Id), ct) != categoryIds.Length)
                throw new ArgumentException("Указана несуществующая категория рецептов.");
            var excludedIds = request.ExcludedIngredientIds?.Distinct().ToArray() ?? [];
            if (excludedIds.Length != 0 && await db.Ingredients.CountAsync(ingredient => excludedIds.Contains(ingredient.Id), ct) != excludedIds.Length)
                throw new ArgumentException("Указан несуществующий исключённый ингредиент.");
            var allergenIds = request.AllergenIds?.Distinct().ToArray() ?? [];
            var selectedAllergens = allergenIds.Length == 0 ? new List<IngredientAllergen>()
                : (await db.Ingredients.AsNoTracking().Select(ingredient => ingredient.AllergensJson).ToListAsync(ct))
                    .SelectMany(json => JsonSerializer.Deserialize<List<IngredientAllergen>>(json) ?? [])
                    .Where(allergen => allergenIds.Contains(allergen.Id)).ToList();
            if (selectedAllergens.Count != allergenIds.Length) throw new ArgumentException("Указан несуществующий аллерген.");
            var allergens = selectedAllergens.Select(allergen => allergen.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var userId = EndpointMappings.UserId(principal);
            var preferences = await db.Preferences.FirstOrDefaultAsync(preference => preference.UserId == userId, ct);
            if (preferences is null)
            {
                preferences = new UserPreferences { UserId = userId };
                db.Preferences.Add(preferences);
            }
            preferences.PreferredCookingTimeMinutes = request.PreferredCookingTimeMinutes;
            preferences.StrictTimeLimit = request.StrictTimeLimit;
            preferences.Vegetarian = request.Vegetarian;
            preferences.Vegan = request.Vegan;
            preferences.TimeZone = zone;
            preferences.PreferredCategoryIds = JsonSerializer.Serialize(categoryIds);
            preferences.ExcludedIngredients = excludedIds.Select(ingredientId => new UserExcludedIngredient { IngredientId = ingredientId }).ToList();
            preferences.Allergens = allergens.Select(name => new UserAllergen { Name = name }).ToList();
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static async Task<ShoppingListItem> AddOrMergeShoppingItemAsync(Guid ingredientId, decimal quantity, string? unit, bool completed, Guid userId, FridgeChefDbContext db, CancellationToken ct)
    {
        var ingredient = await db.Ingredients.FindAsync([ingredientId], ct) ?? throw new KeyNotFoundException("Ингредиент не найден.");
        var baseQuantity = UnitConversion.ValidatedAmount(quantity, unit ?? UnitConversion.Display(ingredient.BaseUnit), ingredient.BaseUnit);
        var existing = await db.ShoppingListItems.FirstOrDefaultAsync(item => item.UserId == userId && item.IngredientId == ingredientId && item.IsCompleted == completed, ct);
        if (existing is not null)
        {
            existing.Quantity = UnitConversion.ValidatedAmount(existing.Quantity + baseQuantity,
                UnitConversion.Display(ingredient.BaseUnit), ingredient.BaseUnit);
            return existing;
        }
        var item = new ShoppingListItem { UserId = userId, IngredientId = ingredientId, Quantity = baseQuantity, Unit = ingredient.BaseUnit, IsCompleted = completed };
        db.ShoppingListItems.Add(item);
        return item;
    }

    private static ShoppingListItemDto ToShoppingDto(ShoppingListItem item) => new(item.Id, item.IngredientId, item.Ingredient.Name, item.Ingredient.Category.Name, item.Quantity, UnitConversion.Display(item.Unit), item.IsCompleted);
    private static PreferencesDto ToPreferencesDto(UserPreferences preferences) => new(preferences.PreferredCookingTimeMinutes, preferences.StrictTimeLimit, preferences.Vegetarian, preferences.Vegan, preferences.TimeZone, ParseCategoryIds(preferences.PreferredCategoryIds), preferences.ExcludedIngredients.Select(item => item.IngredientId).ToList(), preferences.Allergens.Select(item => item.Name).ToList());
    private static IReadOnlyList<Guid> ParseCategoryIds(string? value)
    {
        try { return string.IsNullOrWhiteSpace(value) ? [] : JsonSerializer.Deserialize<Guid[]>(value) ?? []; }
        catch (JsonException) { return []; }
    }
}

public record ShoppingListUpdateRequest(decimal? Quantity, string? Unit, bool? IsCompleted);
public record ShoppingListItemDto(Guid Id, Guid IngredientId, string Name, string Category, decimal Quantity, string Unit, bool IsCompleted);
public record ShoppingFromRecipesRequest(IReadOnlyList<Guid> RecipeIds, IReadOnlyDictionary<Guid, int>? Servings)
{
    public int ServingsFor(Guid recipeId, int defaultServings) => Servings?.GetValueOrDefault(recipeId) is > 0 and <= 100 ? Servings[recipeId] : defaultServings;
}
public record ShoppingTransferRequest(IReadOnlyList<Guid>? ItemIds, bool Confirmed, IReadOnlyDictionary<Guid, DateOnly?>? ExpirationDates, IReadOnlyList<ShoppingTransferItemRequest>? Items = null);
public record ShoppingTransferItemRequest(Guid ItemId, decimal? Quantity, DateOnly? ExpirationDate);
public record CookingHistoryDto(Guid Id, Guid RecipeId, string RecipeTitle, int Servings, DateTimeOffset CookedAt, bool ProductsDeducted, IReadOnlyList<CookingHistoryItemDto> Items);
public record CookingHistoryItemDto(Guid IngredientId, string IngredientName, decimal Quantity, string Unit);
public record PersonalPreferencesRequest(int? PreferredCookingTimeMinutes, bool StrictTimeLimit, bool Vegetarian, bool Vegan, string? TimeZone, IReadOnlyList<Guid>? PreferredCategoryIds = null, IReadOnlyList<Guid>? ExcludedIngredientIds = null, IReadOnlyList<Guid>? AllergenIds = null);
public record PreferencesDto(int? PreferredCookingTimeMinutes, bool StrictTimeLimit, bool Vegetarian, bool Vegan, string TimeZone, IReadOnlyList<Guid> PreferredCategoryIds, IReadOnlyList<Guid> ExcludedIngredientIds, IReadOnlyList<string> Allergens);
