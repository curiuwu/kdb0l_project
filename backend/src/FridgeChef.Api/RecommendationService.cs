using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace FridgeChef.Api;

public sealed class CatalogParameters
{
    public string? Search { get; set; }
    public string? Category { get; set; }
    public string? Cuisine { get; set; }
    public string? Difficulty { get; set; }
    public int? MaxTime { get; set; }
    public decimal? MinMatch { get; set; }
    public int? MaxMissing { get; set; }
    public bool? CanCook { get; set; }
    public bool? Expiring { get; set; }
    public string? Diet { get; set; }
    public string? Sort { get; set; }
    public int? Page { get; set; }
    public int? PageSize { get; set; }
}

public interface IRecommendationService
{
    Task<IReadOnlyList<RecipeDto>> GetAsync(Guid userId, int? servings, CancellationToken ct);
    Task<IReadOnlyList<RecipeDto>> PreviewAsync(IReadOnlyList<PreviewFridgeItem> items, int? servings,
        CancellationToken ct, string? timeZone = null);
    Task<RecipeDto> MatchAsync(Guid recipeId, Guid? userId, RecipeMatchRequest request, CancellationToken ct);
    Task<PagedResult<RecipeDto>> CatalogAsync(Guid? userId, CatalogParameters filter, CancellationToken ct);
}

public sealed class RecommendationService(FridgeChefDbContext db, IConfiguration configuration) : IRecommendationService
{
    private readonly decimal _matchWeight = configuration.GetValue("Recommendation:MatchWeight", 0.65m);
    private readonly decimal _expiryWeight = configuration.GetValue("Recommendation:ExpiryWeight", 0.20m);
    private readonly decimal _categoryWeight = configuration.GetValue("Recommendation:CategoryWeight", 0.10m);
    private readonly decimal _timeWeight = configuration.GetValue("Recommendation:TimeWeight", 0.05m);

    private sealed record Diet(bool Vegetarian, bool Vegan, HashSet<Guid> Excluded, HashSet<string> Allergens);

    public async Task<IReadOnlyList<RecipeDto>> GetAsync(Guid userId, int? servings, CancellationToken ct)
    {
        ValidateServings(servings);
        var preferences = await PreferencesAsync(userId, ct);
        var stock = await UserStockAsync(userId, EndpointMappings.LocalDate(preferences?.TimeZone), ct);
        var alternatives = await IngredientAllocator.LoadSubstitutesAsync(db, stock, ct);
        return Rank(await PublishedRecipes().ToListAsync(ct), stock, alternatives, servings, preferences);
    }

    public async Task<IReadOnlyList<RecipeDto>> PreviewAsync(IReadOnlyList<PreviewFridgeItem> items, int? servings,
        CancellationToken ct, string? timeZone = null)
    {
        ValidateServings(servings);
        var stock = await GuestStockAsync(items, EndpointMappings.LocalDate(timeZone), ct);
        var alternatives = await IngredientAllocator.LoadSubstitutesAsync(db, stock, ct);
        return Rank(await PublishedRecipes().ToListAsync(ct), stock, alternatives, servings, null);
    }

    public async Task<RecipeDto> MatchAsync(Guid recipeId, Guid? userId, RecipeMatchRequest request, CancellationToken ct)
    {
        ValidateServings(request.Servings);
        var recipe = await PublishedRecipes().SingleOrDefaultAsync(x => x.Id == recipeId, ct)
            ?? throw new KeyNotFoundException("Рецепт не найден.");
        var preferences = userId is { } id ? await PreferencesAsync(id, ct) : null;
        var today = EndpointMappings.LocalDate(preferences?.TimeZone ?? request.TimeZone);
        var stock = userId is { } owner
            ? await UserStockAsync(owner, today, ct)
            : await GuestStockAsync(request.Items ?? [], today, ct);
        var alternatives = await IngredientAllocator.LoadSubstitutesAsync(db, stock, ct);
        return Calculate(recipe, stock, alternatives, request.Servings, preferences, Restrictions(preferences),
            Categories(preferences), request.OptionalIngredientIds?.ToHashSet());
    }

    public async Task<PagedResult<RecipeDto>> CatalogAsync(Guid? userId, CatalogParameters filter, CancellationToken ct)
    {
        var query = PublishedRecipes();
        if (filter.MaxTime is { } limit) query = query.Where(x => x.CookingTimeMinutes <= limit);
        if (!string.IsNullOrWhiteSpace(filter.Difficulty))
        {
            if (!Enum.TryParse<Difficulty>(filter.Difficulty, true, out var difficulty) || !Enum.IsDefined(difficulty))
                throw new ArgumentException("Некорректная сложность.");
            query = query.Where(x => x.Difficulty == difficulty);
        }

        var search = UnitConversion.Normalize(filter.Search ?? "");
        var matchingIngredients = await IngredientTextSearch.FindIngredientsAsync(db, search, ct);
        var ingredientIds = matchingIngredients.Select(ingredient => ingredient.Id).ToHashSet();
        var ingredientNames = matchingIngredients
            .SelectMany(ingredient => ingredient.Aliases.Select(alias => alias.NormalizedAlias).Prepend(ingredient.NormalizedName))
            .Select(WholeWords).Where(words => words.Length > 2).Distinct(StringComparer.Ordinal).ToArray();
        var recipes = (await query.ToListAsync(ct)).Where(x =>
            MatchesSearch(x, search, ingredientIds, ingredientNames) &&
            (string.IsNullOrWhiteSpace(filter.Category) || x.Category.Slug == filter.Category
                || x.CategoryId.ToString() == filter.Category || x.Category.Name == filter.Category) &&
            (string.IsNullOrWhiteSpace(filter.Cuisine) || string.Equals(x.Cuisine, filter.Cuisine, StringComparison.OrdinalIgnoreCase)));

        var preferences = userId is { } id ? await PreferencesAsync(id, ct) : null;
        var diet = Restrictions(preferences, filter.Diet);
        if (filter.Diet is "vegan" or "vegetarian" or "preferences")
            recipes = recipes.Where(x => x.Ingredients.Where(i => !i.IsOptional).All(i => IsAllowed(i.Ingredient, diet)));

        var needsMatch = userId is not null || filter.CanCook == true || filter.Expiring == true
            || filter.MinMatch is not null || filter.MaxMissing is not null || filter.Sort == "match";
        IEnumerable<RecipeDto> entries;
        if (needsMatch)
        {
            var today = EndpointMappings.LocalDate(preferences?.TimeZone);
            var stock = userId is { } owner ? await UserStockAsync(owner, today, ct) : [];
            var alternatives = await IngredientAllocator.LoadSubstitutesAsync(db, stock, ct);
            var categories = Categories(preferences);
            entries = recipes.Select(x => Calculate(x, stock, alternatives, null, preferences, diet, categories));
        }
        else entries = recipes.Select(Describe);

        entries = entries.Where(x =>
            (filter.MinMatch is null || x.MatchPercentage >= filter.MinMatch) &&
            (filter.MaxMissing is null || x.MissingIngredients?.Count <= filter.MaxMissing) &&
            (filter.CanCook != true || x.CanCook == true) &&
            (filter.Expiring != true || x.ExpiringIngredients?.Count > 0));
        var ordered = filter.Sort switch
        {
            "featured" => entries.OrderByDescending(x => x.Tags?.Contains("рекомендация дня") == true)
                .ThenByDescending(x => x.Tags?.Contains("на главной") == true).ThenBy(x => x.Title),
            "time" => entries.OrderBy(x => x.CookingTimeMinutes).ThenBy(x => x.Title),
            "match" => entries.OrderByDescending(x => x.CanCook).ThenByDescending(x => x.Score).ThenBy(x => x.Title),
            _ => entries.OrderBy(x => x.Title)
        };
        var all = ordered.ThenBy(x => x.Id).ToList();
        var pageSize = Math.Clamp(filter.PageSize ?? 12, 1, 100);
        var page = Math.Clamp(filter.Page ?? 1, 1, 1_000_000);
        return new(all.Skip((page - 1) * pageSize).Take(pageSize).ToArray(), all.Count, page, pageSize);
    }

    private static bool MatchesSearch(Recipe recipe, string search, HashSet<Guid> ingredientIds, string[] ingredientNames)
    {
        if (search.Length == 0) return true;

        var title = UnitConversion.Normalize(recipe.Title);
        if (title.Contains(search, StringComparison.Ordinal) || recipe.Ingredients.Any(item => ingredientIds.Contains(item.IngredientId)))
            return true;

        var words = WholeWords(title);
        return ingredientNames.Any(name => words.Contains(name, StringComparison.Ordinal));
    }

    private static string WholeWords(string text) => $" {string.Join(' ', IngredientTextSearch.Tokenize(text))} ";

    private IReadOnlyList<RecipeDto> Rank(IEnumerable<Recipe> recipes, Dictionary<Guid, IngredientStock> stock,
        IReadOnlyList<Ingredient> alternatives, int? servings, UserPreferences? preferences)
    {
        var diet = Restrictions(preferences);
        var categories = Categories(preferences);
        return recipes
            .Where(x => preferences is not { StrictTimeLimit: true, PreferredCookingTimeMinutes: { } limit }
                || x.CookingTimeMinutes <= limit)
            .Where(x => x.Ingredients.Where(i => !i.IsOptional).All(i => IsAllowed(i.Ingredient, diet)))
            .Select(x => Calculate(x, stock, alternatives, servings, preferences, diet, categories))
            .OrderByDescending(x => x.CanCook).ThenByDescending(x => x.Score)
            .ThenBy(x => x.MissingIngredients!.Count).ThenBy(x => x.CookingTimeMinutes).ThenBy(x => x.Id)
            .ToList();
    }

    private IQueryable<Recipe> PublishedRecipes() =>
        db.Recipes.AsNoTracking().AsSplitQuery().Where(x => x.IsPublished)
            .Include(x => x.Category).Include(x => x.Ingredients).ThenInclude(x => x.Ingredient);

    private Task<UserPreferences?> PreferencesAsync(Guid userId, CancellationToken ct) =>
        db.Preferences.AsNoTracking()
            .SingleOrDefaultAsync(x => x.UserId == userId, ct);

    private async Task<Dictionary<Guid, IngredientStock>> UserStockAsync(Guid userId, DateOnly today, CancellationToken ct)
    {
        var items = await db.FridgeItems.AsNoTracking()
            .Where(x => x.UserId == userId && (x.ExpirationDate == null || x.ExpirationDate >= today))
            .Select(x => new { x.IngredientId, x.Quantity, x.ExpirationDate }).ToListAsync(ct);
        return IngredientAllocator.CombineStock(items.Select(x => (x.IngredientId, x.Quantity, x.ExpirationDate)), today);
    }

    private async Task<Dictionary<Guid, IngredientStock>> GuestStockAsync(IReadOnlyList<PreviewFridgeItem>? items, DateOnly today,
        CancellationToken ct)
    {
        if (items is null || items.Count > 250)
            throw new ArgumentException("Передайте список из не более чем 250 партий.");
        if (items.Count == 0) return [];

        var ids = items.Select(x => x.IngredientId).Distinct().ToList();
        var units = await db.Ingredients.AsNoTracking().Where(x => ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.BaseUnit, ct);
        if (units.Count != ids.Count) throw new ArgumentException("Один из ингредиентов отсутствует в справочнике.");
        return IngredientAllocator.CombineStock(items.Select(x => (x.IngredientId,
            UnitConversion.ValidatedAmount(x.Quantity, x.Unit, units[x.IngredientId]), x.ExpirationDate)), today);
    }

    private RecipeDto Calculate(Recipe recipe, Dictionary<Guid, IngredientStock> stock, IReadOnlyList<Ingredient> alternatives,
        int? requestedServings, UserPreferences? preferences, Diet diet, HashSet<Guid> categories,
        HashSet<Guid>? selectedOptional = null)
    {
        var servings = requestedServings ?? recipe.Servings;
        var ingredients = new List<RecipeIngredientDto>();
        var missing = new List<RecipeIngredientDto>();
        var expiring = new List<string>();
        var excluded = new List<string>();
        var requiredCount = 0;
        var prohibitedRequired = false;
        decimal totalRatio = 0;
        var demands = recipe.Ingredients
            .Where(item => !item.IsOptional || selectedOptional is null || selectedOptional.Contains(item.IngredientId))
            .Select(item => new IngredientDemand(item.Ingredient,
                Scale(item.Quantity, servings, recipe.Servings), item.IsOptional));
        var allocations = IngredientAllocator.Plan(demands, stock, alternatives, ingredient => IsAllowed(ingredient, diet))
            .ToDictionary(row => row.Demand.Ingredient.Id);

        foreach (var item in recipe.Ingredients)
        {
            var allowed = IsAllowed(item.Ingredient, diet);
            if (item.IsOptional && !allowed)
            {
                excluded.Add(item.Ingredient.Name);
                continue;
            }

            var need = Scale(item.Quantity, servings, recipe.Servings);
            var allocation = allocations.GetValueOrDefault(item.IngredientId);
            var shortage = allocation?.Missing ?? 0m;
            var have = allocation is null ? 0m : need - shortage;
            var row = new RecipeIngredientDto(item.IngredientId, item.Ingredient.Name, need,
                UnitConversion.Display(item.Ingredient.BaseUnit), item.IsOptional, have, shortage)
            {
                Substitutions = allocation?.Uses.Where(use => use.Ingredient.Id != item.IngredientId)
                    .Select(use => new RecipeSubstitutionDto(use.Ingredient.Id, use.Ingredient.Name, use.Quantity,
                        UnitConversion.Display(use.Ingredient.BaseUnit))).ToList()
            };
            ingredients.Add(row);
            if (item.IsOptional) continue;

            requiredCount++;
            prohibitedRequired |= !allowed;
            totalRatio += Math.Min(have / need, 1m);
            if (shortage > 0) missing.Add(row);
            if (allocation is not null)
                expiring.AddRange(allocation.Uses.Where(use => use.IsExpiring).Select(use => use.Ingredient.Name));
        }

        var ratio = requiredCount == 0 ? 1m : totalRatio / requiredCount;
        var expiry = requiredCount == 0 ? 0m : (decimal)allocations.Values.Count(allocation =>
            !allocation.Demand.IsOptional && allocation.Uses.Any(use => use.IsExpiring)) / requiredCount;
        expiring = expiring.Distinct().ToList();
        var category = categories.Count == 0 ? 0.5m : categories.Contains(recipe.CategoryId) ? 1m : 0m;
        var time = preferences?.PreferredCookingTimeMinutes is int preferred && preferred > 0
            ? Math.Min((decimal)preferred / recipe.CookingTimeMinutes, 1m) : 0.5m;
        var score = _matchWeight * ratio + _expiryWeight * expiry + _categoryWeight * category + _timeWeight * time;
        var canCook = missing.Count == 0 && !prohibitedRequired;

        var reason = prohibitedRequired ? "Обязательные ингредиенты не соответствуют вашим пищевым ограничениям."
            : canCook ? "Можно приготовить сейчас."
            : $"Достаточно {requiredCount - missing.Count} из {requiredCount} обязательных ингредиентов. Не хватает: {string.Join(", ", missing.Select(Shortage))}.";
        if (expiring.Count > 0) reason += $" Пора использовать: {string.Join(", ", expiring)}.";
        if (excluded.Count > 0) reason += $" Необязательные ингредиенты исключены по настройкам: {string.Join(", ", excluded)}.";

        var groups = new List<string>();
        if (canCook) groups.Add("ready");
        else if (missing.Count is 1 or 2) groups.Add("almost");
        else if (ratio > 0) groups.Add("partial");
        if (expiring.Count > 0) groups.Add("expiring");
        if (recipe.CookingTimeMinutes <= 20) groups.Add("quick");

        return Describe(recipe) with
        {
            Servings = servings, MatchPercentage = Math.Round(100m * ratio, 2), Score = score, CanCook = canCook,
            Reason = reason, Ingredients = ingredients, MissingIngredients = missing, Groups = groups,
            AvailableIngredients = ingredients.Where(x => allocations.ContainsKey(x.IngredientId) && x.MissingQuantity == 0).ToArray(),
            ExpiringIngredients = expiring, ExcludedOptionalIngredients = excluded
        };
    }

    internal static decimal Scale(decimal amount, int servings, int baseServings) => amount * servings / baseServings;

    internal static Func<Ingredient, bool> AllowedFor(UserPreferences? preferences)
    {
        var diet = Restrictions(preferences);
        return ingredient => IsAllowed(ingredient, diet);
    }

    private static void ValidateServings(int? servings)
    {
        if (servings is < 1 or > 100) throw new ArgumentException("Количество порций должно быть от 1 до 100.");
    }

    private static string Shortage(RecipeIngredientDto row)
    {
        var unit = row.Unit switch { "pcs" => "шт.", "ml" => "мл", _ => "г" };
        return $"{row.Name} — {row.MissingQuantity.ToString("0.###", CultureInfo.GetCultureInfo("ru-RU"))} {unit}";
    }

    private static Diet Restrictions(UserPreferences? preferences, string? diet = null) =>
        new(preferences?.Vegetarian == true || diet == "vegetarian", preferences?.Vegan == true || diet == "vegan",
            preferences?.ExcludedIngredients.Select(x => x.IngredientId).ToHashSet() ?? [],
            preferences?.Allergens.Select(x => UnitConversion.Normalize(x.Name)).ToHashSet(StringComparer.Ordinal) ?? []);

    private static bool IsAllowed(Ingredient ingredient, Diet diet) =>
        (!diet.Vegetarian || ingredient.IsVegetarian) && (!diet.Vegan || ingredient.IsVegan)
        && !diet.Excluded.Contains(ingredient.Id)
        && !ingredient.Allergens.Any(x => diet.Allergens.Contains(UnitConversion.Normalize(x.Name)));

    private static HashSet<Guid> Categories(UserPreferences? preferences)
    {
        if (string.IsNullOrWhiteSpace(preferences?.PreferredCategoryIds)) return [];
        return JsonSerializer.Deserialize<Guid[]>(preferences.PreferredCategoryIds)?.ToHashSet() ?? [];
    }

    internal static IReadOnlyList<string> ReadTags(string? tags)
    {
        if (string.IsNullOrWhiteSpace(tags)) return [];
        if (tags.StartsWith('[')) return JsonSerializer.Deserialize<string[]>(tags) ?? [];
        return tags.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }

    internal static RecipeDto Describe(Recipe recipe) =>
        new(recipe.Id, recipe.Title, recipe.Description, recipe.ImageUrl, recipe.Category.Name, recipe.Cuisine,
            recipe.CookingTimeMinutes, recipe.Difficulty.ToString(), recipe.Servings)
        {
            CategorySlug = recipe.Category.Slug,
            ShortDescription = recipe.ShortDescription,
            Tags = ReadTags(recipe.Tags),
            IsPublished = recipe.IsPublished,
            CaloriesPerServing = recipe.CaloriesPerServing,
            ProteinPerServing = recipe.ProteinPerServing,
            FatPerServing = recipe.FatPerServing,
            CarbsPerServing = recipe.CarbsPerServing
        };
}
