using System.ComponentModel.DataAnnotations;
namespace FridgeChef.Api;
public record RegisterRequest([Required, StringLength(100)] string DisplayName, [Required, EmailAddress] string Email, [Required, MinLength(8)] string Password, [Required] string ConfirmPassword);
public record LoginRequest([Required, EmailAddress] string Email, [Required] string Password);
public record UpdateProfileRequest([Required, StringLength(100)] string DisplayName);
public record ChangePasswordRequest([Required] string CurrentPassword, [Required, MinLength(8)] string NewPassword, [Required] string ConfirmPassword);
public record IngredientDto(Guid Id, string Name, string Category, string BaseUnit, string? ImageUrl = null);
public record FridgeItemRequest(Guid IngredientId, decimal Quantity, [Required] string Unit, DateOnly? ExpirationDate);
public record FridgeItemDto(Guid Id, Guid IngredientId, string Name, string Category, decimal Quantity, string Unit, DateOnly? ExpirationDate, DateTimeOffset CreatedAt, string Status);
public record RecipeIngredientDto(
    Guid IngredientId, string Name, decimal Quantity, string Unit, bool IsOptional,
    decimal AvailableQuantity = 0, decimal MissingQuantity = 0)
{
    public decimal RequiredQuantity => Quantity;
    public IReadOnlyList<RecipeSubstitutionDto>? Substitutions { get; init; }
}
public record RecipeSubstitutionDto(Guid IngredientId, string Name, decimal Quantity, string Unit);
public record RecipeStepDto(int Number, string Instruction, int? DurationSeconds);
public record RecipeDto(Guid Id, string Title, string Description, string? ImageUrl, string Category, string Cuisine,
    int CookingTimeMinutes, string Difficulty, int Servings, decimal? MatchPercentage = null, bool? CanCook = null,
    IReadOnlyList<RecipeIngredientDto>? MissingIngredients = null, string? Reason = null, decimal? Score = null)
{
    public Guid RecipeId => Id;
    public string CategorySlug { get; init; } = "";
    public string? ShortDescription { get; init; }
    public IReadOnlyList<string>? Tags { get; init; }
    public bool IsPublished { get; init; }
    public decimal? CaloriesPerServing { get; init; }
    public decimal? ProteinPerServing { get; init; }
    public decimal? FatPerServing { get; init; }
    public decimal? CarbsPerServing { get; init; }
    public IReadOnlyList<RecipeIngredientDto>? AvailableIngredients { get; init; }
    public IReadOnlyList<RecipeIngredientDto>? Ingredients { get; init; }
    public IReadOnlyList<RecipeStepDto>? Steps { get; init; }
    public IReadOnlyList<string>? ExpiringIngredients { get; init; }
    public IReadOnlyList<string>? ExcludedOptionalIngredients { get; init; }
    public IReadOnlyList<string>? Groups { get; init; }
}
public record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);
public record PreviewFridgeItem(Guid IngredientId, decimal Quantity, string Unit, DateOnly? ExpirationDate);
public record RecommendationPreviewRequest(IReadOnlyList<PreviewFridgeItem> Items, int? Servings, string? TimeZone = null);
public record RecipeMatchRequest(int? Servings, IReadOnlyList<PreviewFridgeItem>? Items = null, string? TimeZone = null,
    IReadOnlyList<Guid>? OptionalIngredientIds = null);
public record CookRequest([Range(1, 100)] int Servings, [Required, StringLength(120)] string IdempotencyKey,
    bool Deduct = true, IReadOnlyList<Guid>? OptionalIngredientIds = null);
public record ShoppingItemRequest(Guid IngredientId, decimal Quantity, [Required] string Unit);
public record PreferencesRequest(int? PreferredCookingTimeMinutes, bool Vegetarian, bool Vegan, string? TimeZone);
public record AdminIngredientRequest([Required] string Name, [Required] string CategorySlug, [Required] string BaseUnit);
