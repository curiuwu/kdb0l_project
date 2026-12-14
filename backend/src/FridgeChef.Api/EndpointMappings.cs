using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FridgeChef.Api;

public static class EndpointMappings
{
    internal static Guid UserId(ClaimsPrincipal principal) =>
        Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static Guid? OptionalUser(ClaimsPrincipal principal) =>
        principal.Identity?.IsAuthenticated == true ? UserId(principal) : null;

    internal static async Task<DateOnly> FridgeDateAsync(
        FridgeChefDbContext db, Guid userId, CancellationToken ct)
    {
        var zone = await db.Preferences.Where(x => x.UserId == userId).Select(x => x.TimeZone).SingleOrDefaultAsync(ct);
        return LocalDate(zone);
    }

    internal static DateOnly LocalDate(string? timeZone)
    {
        var zone = string.IsNullOrWhiteSpace(timeZone) ? "Europe/Moscow" : timeZone;
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var timeZoneInfo))
            throw new ArgumentException("Укажите допустимый часовой пояс.");
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, timeZoneInfo).DateTime);
    }

    internal static ExpirationStatus Status(DateOnly? expires, DateOnly today)
    {
        if (expires is null) return ExpirationStatus.Unknown;
        return (expires.Value.DayNumber - today.DayNumber) switch
        {
            < 0 => ExpirationStatus.Expired,
            <= 1 => ExpirationStatus.TodayOrTomorrow,
            <= 3 => ExpirationStatus.Soon,
            _ => ExpirationStatus.Fresh
        };
    }

    public static void MapFridge(this RouteGroupBuilder api)
    {
        api.MapGet("/allergens", async (FridgeChefDbContext db, CancellationToken ct) =>
        {
            var allergens = (await db.Ingredients.AsNoTracking().Select(x => x.AllergensJson).ToListAsync(ct))
                .SelectMany(json => System.Text.Json.JsonSerializer.Deserialize<List<IngredientAllergen>>(json) ?? [])
                .Select(x => new { x.Id, x.Name }).ToList();
            return Results.Ok(allergens.GroupBy(x => UnitConversion.Normalize(x.Name))
                .OrderBy(x => x.Key).Select(x => x.OrderBy(y => y.Id).First()));
        }).AllowAnonymous();

        var group = api.MapGroup("/fridge").RequireAuthorization();
        group.MapGet("", (ClaimsPrincipal principal, FridgeChefDbContext db, CancellationToken ct) =>
            ReadFridge(UserId(principal), false, db, ct));
        group.MapGet("/expiring", (ClaimsPrincipal principal, FridgeChefDbContext db, CancellationToken ct) =>
            ReadFridge(UserId(principal), true, db, ct));

        group.MapPost("", async (FridgeItemRequest request, ClaimsPrincipal principal, FridgeChefDbContext db,
            CancellationToken ct) =>
        {
            var userId = UserId(principal);
            var ingredient = await db.Ingredients.Include(x => x.Category)
                .SingleOrDefaultAsync(x => x.Id == request.IngredientId && x.IsActive, ct)
                ?? throw new KeyNotFoundException("Ингредиент не найден.");
            var item = NewFridgeItem(userId, ingredient, request);
            db.FridgeItems.Add(item);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/fridge/{item.Id}", Fridge(item, await FridgeDateAsync(db, userId, ct)));
        });

        group.MapPut("/{id:guid}", async (Guid id, FridgeItemRequest request, ClaimsPrincipal principal,
            FridgeChefDbContext db, CancellationToken ct) =>
        {
            var userId = UserId(principal);
            var item = await db.FridgeItems.Include(x => x.Ingredient)
                .SingleOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct)
                ?? throw new KeyNotFoundException("Продукт не найден.");
            if (request.IngredientId != item.IngredientId)
                throw new ArgumentException("Ингредиент партии изменить нельзя.");
            item.Quantity = UnitConversion.ValidatedAmount(request.Quantity, request.Unit, item.Ingredient.BaseUnit);
            item.ExpirationDate = request.ExpirationDate;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal principal, FridgeChefDbContext db,
            CancellationToken ct) =>
        {
            var userId = UserId(principal);
            var item = await db.FridgeItems.SingleOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct)
                ?? throw new KeyNotFoundException("Продукт не найден.");
            db.Remove(item);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        group.MapPost("/import", async (IReadOnlyList<FridgeItemRequest> items, ClaimsPrincipal principal,
            FridgeChefDbContext db, CancellationToken ct) =>
        {
            if (items.Count > 250) throw new ArgumentException("Разрешено перенести до 250 партий за один запрос.");
            var userId = UserId(principal);
            var ids = items.Select(x => x.IngredientId).Distinct().ToList();
            var ingredients = await db.Ingredients.Where(x => ids.Contains(x.Id) && x.IsActive)
                .ToDictionaryAsync(x => x.Id, ct);
            if (ingredients.Count != ids.Count) throw new ArgumentException("Один из ингредиентов недоступен.");
            db.FridgeItems.AddRange(items.Select(x => NewFridgeItem(userId, ingredients[x.IngredientId], x)));
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static FridgeItem NewFridgeItem(Guid userId, Ingredient ingredient, FridgeItemRequest request) =>
        new()
        {
            UserId = userId,
            Ingredient = ingredient,
            Quantity = UnitConversion.ValidatedAmount(request.Quantity, request.Unit, ingredient.BaseUnit),
            ExpirationDate = request.ExpirationDate
        };

    private static async Task<IResult> ReadFridge(Guid userId, bool expiring, FridgeChefDbContext db, CancellationToken ct)
    {
        var today = await FridgeDateAsync(db, userId, ct);
        var query = db.FridgeItems.AsNoTracking().Where(x => x.UserId == userId);
        if (expiring)
        {
            var lastDate = today.AddDays(3);
            query = query.Where(x => x.ExpirationDate >= today && x.ExpirationDate <= lastDate);
        }
        var items = await query.Include(x => x.Ingredient).ThenInclude(x => x.Category)
            .OrderBy(x => x.ExpirationDate == null).ThenBy(x => x.ExpirationDate).ThenBy(x => x.Id).ToListAsync(ct);
        return Results.Ok(items.Select(x => Fridge(x, today)));
    }

    private static FridgeItemDto Fridge(FridgeItem item, DateOnly today) =>
        new(item.Id, item.IngredientId, item.Ingredient.Name, item.Ingredient.Category.Name, item.Quantity,
            UnitConversion.Display(item.Ingredient.BaseUnit), item.ExpirationDate, item.CreatedAt,
            Status(item.ExpirationDate, today).ToString());

    public static void MapRecipes(this RouteGroupBuilder api)
    {
        api.MapGet("/recipe-categories", async (FridgeChefDbContext db, CancellationToken ct) =>
            Results.Ok(await db.RecipeCategories.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct))).AllowAnonymous();

        api.MapGet("/recipes", async ([AsParameters] CatalogParameters filter, ClaimsPrincipal principal,
            IRecommendationService recommendations, CancellationToken ct) =>
            Results.Ok(await recommendations.CatalogAsync(OptionalUser(principal), filter, ct))).AllowAnonymous();

        api.MapGet("/recipes/{id:guid}", async (Guid id, FridgeChefDbContext db, CancellationToken ct) =>
        {
            var recipe = await db.Recipes.AsNoTracking().AsSplitQuery().Include(x => x.Category)
                .Include(x => x.Ingredients).ThenInclude(x => x.Ingredient).Include(x => x.Steps)
                .SingleOrDefaultAsync(x => x.Id == id && x.IsPublished, ct)
                ?? throw new KeyNotFoundException("Рецепт не найден.");
            return Results.Ok(RecommendationService.Describe(recipe) with
            {
                Ingredients = recipe.Ingredients.Select(x => new RecipeIngredientDto(
                    x.IngredientId, x.Ingredient.Name, x.Quantity, UnitConversion.Display(x.Ingredient.BaseUnit),
                    x.IsOptional)).ToList(),
                Steps = recipe.Steps.OrderBy(x => x.StepNumber)
                    .Select(x => new RecipeStepDto(x.StepNumber, x.Instruction, x.DurationSeconds)).ToList()
            });
        }).AllowAnonymous();

        api.MapPost("/recipes/{id:guid}/match", async (Guid id, RecipeMatchRequest request, ClaimsPrincipal principal,
            IRecommendationService recommendations, CancellationToken ct) =>
            Results.Ok(await recommendations.MatchAsync(id, OptionalUser(principal), request, ct))).AllowAnonymous();

        api.MapPost("/recipes/{id:guid}/cook", Cook).RequireAuthorization();

        api.MapGet("/recommendations", async (ClaimsPrincipal principal, int? servings,
            IRecommendationService recommendations, CancellationToken ct) =>
            Results.Ok(await recommendations.GetAsync(UserId(principal), servings, ct))).RequireAuthorization();

        api.MapPost("/recommendations/preview", async (RecommendationPreviewRequest request,
            IRecommendationService recommendations, CancellationToken ct) =>
            Results.Ok(await recommendations.PreviewAsync(request.Items, request.Servings, ct, request.TimeZone))).AllowAnonymous();
    }

    private static async Task<IResult> Cook(Guid id, CookRequest request, ClaimsPrincipal principal,
        FridgeChefDbContext db, CancellationToken ct)
    {
        if (request.Servings is < 1 or > 100 || string.IsNullOrWhiteSpace(request.IdempotencyKey)
            || request.IdempotencyKey.Length > 120)
            throw new ArgumentException("Некорректное количество порций или ключ операции.");

        var userId = UserId(principal);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var history = await db.CookingHistory.SingleOrDefaultAsync(
            x => x.UserId == userId && x.IdempotencyKey == request.IdempotencyKey, ct);
        if (history is not null)
        {
            if (history.RecipeId != id || history.Servings != request.Servings || history.ProductsDeducted != request.Deduct)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Ключ уже использован для другой операции.");
            return Results.NoContent();
        }

        var recipe = await db.Recipes.Include(x => x.Ingredients).ThenInclude(x => x.Ingredient)
            .SingleOrDefaultAsync(x => x.Id == id && x.IsPublished, ct)
            ?? throw new KeyNotFoundException("Рецепт не найден.");
        var selected = (request.OptionalIngredientIds ?? []).ToHashSet();
        if (selected.Except(recipe.Ingredients.Where(x => x.IsOptional).Select(x => x.IngredientId)).Any())
            throw new ArgumentException("Выбранный необязательный ингредиент отсутствует в рецепте.");

        var required = recipe.Ingredients.Where(x => !x.IsOptional || selected.Contains(x.IngredientId))
            .Select(x => new IngredientDemand(x.Ingredient,
                RecommendationService.Scale(x.Quantity, request.Servings, recipe.Servings), x.IsOptional))
            .ToList();

        IReadOnlyList<IngredientUse> used;
        if (request.Deduct)
        {
            var preferences = await db.Preferences.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId, ct);
            var today = LocalDate(preferences?.TimeZone);
            var stock = await db.FridgeItems.Where(x => x.UserId == userId
                && (x.ExpirationDate == null || x.ExpirationDate >= today)).ToListAsync(ct);
            var byIngredient = stock.OrderBy(x => x.ExpirationDate is null).ThenBy(x => x.ExpirationDate)
                .ThenBy(x => x.CreatedAt).ThenBy(x => x.Id).ToLookup(x => x.IngredientId);
            var amounts = IngredientAllocator.CombineStock(stock.Select(x => (x.IngredientId, x.Quantity, x.ExpirationDate)), today);
            var substitutes = await IngredientAllocator.LoadSubstitutesAsync(db, amounts, ct);
            var allocation = IngredientAllocator.Plan(required, amounts, substitutes, RecommendationService.AllowedFor(preferences));
            if (allocation.Any(row => row.Missing > 0m))
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "Недостаточно подходящих продуктов. Проверьте остатки, сроки и пищевые ограничения.");

            used = allocation.SelectMany(row => row.Uses).ToList();
            foreach (var entry in used)
            {
                var remaining = entry.Quantity;
                foreach (var lot in byIngredient[entry.Ingredient.Id])
                {
                    if (remaining == 0) break;
                    if (lot.Quantity == 0) continue;
                    var deducted = Math.Min(lot.Quantity, remaining);
                    lot.Quantity -= deducted;
                    remaining -= deducted;
                    if (lot.Quantity == 0) db.Remove(lot);
                }
            }
        }
        else used = required.Select(row => new IngredientUse(row.Ingredient, row.Quantity, false)).ToList();

        history = new CookingHistory
        {
            UserId = userId,
            RecipeId = recipe.Id,
            RecipeTitle = recipe.Title,
            Servings = request.Servings,
            ProductsDeducted = request.Deduct,
            IdempotencyKey = request.IdempotencyKey,
            Items = used.GroupBy(entry => entry.Ingredient.Id).Select(entries => new CookingHistoryItem
            {
                IngredientId = entries.Key,
                IngredientName = entries.First().Ingredient.Name,
                Unit = entries.First().Ingredient.BaseUnit,
                Quantity = entries.Sum(entry => entry.Quantity)
            }).ToList()
        };
        db.CookingHistory.Add(history);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    internal static RecipeDto Recipe(Recipe recipe) => RecommendationService.Describe(recipe);
}
