using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FridgeChef.Api;

public enum BaseUnit { G, Ml, Pcs }
public enum Difficulty { Easy, Medium, Hard }
public enum ExpirationStatus { Fresh, Soon, TodayOrTomorrow, Expired, Unknown }

public sealed class IngredientCategory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public List<Ingredient> Ingredients { get; set; } = [];
}

public sealed class Ingredient
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string NormalizedName { get; set; } = "";
    public string Slug { get; set; } = "";
    public BaseUnit BaseUnit { get; set; }
    public Guid CategoryId { get; set; }
    public IngredientCategory Category { get; set; } = null!;
    public string? ImageUrl { get; set; }
    public bool IsVegetarian { get; set; } = true;
    public bool IsVegan { get; set; } = true;
    public bool IsActive { get; set; } = true;
    public string AliasesJson { get; set; } = "[]";
    public string AllergensJson { get; set; } = "[]";
    [NotMapped] public List<IngredientAlias> Aliases
    {
        get => JsonSerializer.Deserialize<List<IngredientAlias>>(AliasesJson) ?? [];
        set => AliasesJson = JsonSerializer.Serialize(value);
    }
    [NotMapped] public List<IngredientAllergen> Allergens
    {
        get => JsonSerializer.Deserialize<List<IngredientAllergen>>(AllergensJson) ?? [];
        set => AllergensJson = JsonSerializer.Serialize(value);
    }
}

public sealed class IngredientAlias
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Alias { get; set; } = "";
    public string NormalizedAlias { get; set; } = "";
}

public sealed class IngredientAllergen
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
}

public sealed class FridgeItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid IngredientId { get; set; }
    public Ingredient Ingredient { get; set; } = null!;
    public decimal Quantity { get; set; }
    public DateOnly? ExpirationDate { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public uint Version { get; set; }
}

public sealed class RecipeCategory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
}

public sealed class Recipe
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string ShortDescription { get; set; } = "";
    public string Description { get; set; } = "";
    public string? ImageUrl { get; set; }
    public string Cuisine { get; set; } = "";
    public string? Tags { get; set; }
    public Guid CategoryId { get; set; }
    public RecipeCategory Category { get; set; } = null!;
    public int CookingTimeMinutes { get; set; }
    public Difficulty Difficulty { get; set; }
    public int Servings { get; set; }
    public decimal? CaloriesPerServing { get; set; }
    public decimal? ProteinPerServing { get; set; }
    public decimal? FatPerServing { get; set; }
    public decimal? CarbsPerServing { get; set; }
    public bool IsPublished { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<RecipeIngredient> Ingredients { get; set; } = [];
    public List<RecipeStep> Steps { get; set; } = [];
}

public sealed class RecipeIngredient
{
    public Guid RecipeId { get; set; }
    public Recipe Recipe { get; set; } = null!;
    public Guid IngredientId { get; set; }
    public Ingredient Ingredient { get; set; } = null!;
    public decimal Quantity { get; set; }
    public bool IsOptional { get; set; }
}

public sealed class RecipeStep
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RecipeId { get; set; }
    public Recipe Recipe { get; set; } = null!;
    public int StepNumber { get; set; }
    public string Instruction { get; set; } = "";
    public int? DurationSeconds { get; set; }
}

public sealed class Favorite
{
    public Guid UserId { get; set; }
    public Guid RecipeId { get; set; }
    public Recipe Recipe { get; set; } = null!;
}

public sealed class ShoppingListItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid IngredientId { get; set; }
    public Ingredient Ingredient { get; set; } = null!;
    public decimal Quantity { get; set; }
    public BaseUnit Unit { get; set; }
    public bool IsCompleted { get; set; }
}

public sealed class UserPreferences
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public int? PreferredCookingTimeMinutes { get; set; }
    public bool StrictTimeLimit { get; set; }
    public bool Vegetarian { get; set; }
    public bool Vegan { get; set; }
    public string? PreferredCategoryIds { get; set; }
    public string TimeZone { get; set; } = "Europe/Moscow";
    public string ExcludedIngredientIdsJson { get; set; } = "[]";
    public string AllergensJson { get; set; } = "[]";
    [NotMapped] public List<UserExcludedIngredient> ExcludedIngredients
    {
        get => (JsonSerializer.Deserialize<List<Guid>>(ExcludedIngredientIdsJson) ?? [])
            .Select(id => new UserExcludedIngredient { UserPreferencesId = Id, IngredientId = id }).ToList();
        set => ExcludedIngredientIdsJson = JsonSerializer.Serialize(value.Select(x => x.IngredientId));
    }
    [NotMapped] public List<UserAllergen> Allergens
    {
        get => (JsonSerializer.Deserialize<List<string>>(AllergensJson) ?? [])
            .Select(name => new UserAllergen { UserPreferencesId = Id, Name = name }).ToList();
        set => AllergensJson = JsonSerializer.Serialize(value.Select(x => x.Name));
    }
}

public sealed class UserExcludedIngredient
{
    public Guid UserPreferencesId { get; set; }
    public Guid IngredientId { get; set; }
}

public sealed class UserAllergen
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserPreferencesId { get; set; }
    public string Name { get; set; } = "";
}

public sealed class CookingHistory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid RecipeId { get; set; }
    public Recipe Recipe { get; set; } = null!;
    public string RecipeTitle { get; set; } = "";
    public int Servings { get; set; }
    public DateTimeOffset CookedAt { get; set; } = DateTimeOffset.UtcNow;
    public bool ProductsDeducted { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public string ItemsJson { get; set; } = "[]";
    [NotMapped] public List<CookingHistoryItem> Items
    {
        get => JsonSerializer.Deserialize<List<CookingHistoryItem>>(ItemsJson) ?? [];
        set => ItemsJson = JsonSerializer.Serialize(value);
    }
}

public sealed class CookingHistoryItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid IngredientId { get; set; }
    public string IngredientName { get; set; } = "";
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public decimal Quantity { get; set; }
    public BaseUnit Unit { get; set; }
}
