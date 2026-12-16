using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace FridgeChef.Api;

internal static partial class IngredientTextSearch
{
    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{M}\p{N}]*", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    public static async Task<IReadOnlyList<IngredientDto>> SearchAsync(
        FridgeChefDbContext db, string? query, CancellationToken ct)
    {
        var term = UnitConversion.Normalize(query ?? "");
        if (term.Length == 0)
        {
            return await db.Ingredients.AsNoTracking().Where(item => item.IsActive)
                .OrderBy(item => item.Name).ThenBy(item => item.Id).Take(20)
                .Select(item => new IngredientDto(item.Id, item.Name, item.Category.Name,
                    UnitConversion.Display(item.BaseUnit), item.ImageUrl)).ToListAsync(ct);
        }

        var fullTextQuery = BuildMatchQuery(term);
        if (fullTextQuery.Length == 0) return [];

        var rows = await db.Database.SqlQuery<SearchHit>($"""
            SELECT item.Id, item.Name, category.Name AS Category, item.BaseUnit, item.ImageUrl
            FROM IngredientSearch
            JOIN Ingredients AS item ON item.Id = IngredientSearch.IngredientId
            JOIN IngredientCategories AS category ON category.Id = item.CategoryId
            WHERE IngredientSearch MATCH {fullTextQuery} AND item.IsActive = 1
            ORDER BY CASE WHEN item.NormalizedName = {term} THEN 0 ELSE 1 END,
                     bm25(IngredientSearch, 0.0, 8.0, 4.0, 1.0), item.Name, item.Id
            LIMIT 100
            """).ToListAsync(ct);
        return rows.Select(row => new IngredientDto(row.Id, row.Name, row.Category,
            UnitConversion.Display(row.BaseUnit), row.ImageUrl)).ToArray();
    }

    public static async Task<List<Ingredient>> FindIngredientsAsync(
        FridgeChefDbContext db, string term, CancellationToken ct)
    {
        var fullTextQuery = BuildMatchQuery(term);
        if (fullTextQuery.Length == 0) return [];

        return await db.Ingredients.FromSql($"""
            SELECT item.*
            FROM IngredientSearch
            JOIN Ingredients AS item ON item.Id = IngredientSearch.IngredientId
            WHERE IngredientSearch MATCH {fullTextQuery} AND item.IsActive = 1
            """).AsNoTracking().ToListAsync(ct);
    }

    public static IEnumerable<string> Tokenize(string text) => Words().Matches(text).Select(match => match.Value);

    private static string BuildMatchQuery(string term)
    {
        if (term.Length > 256)
            throw new ArgumentException("Введите поисковый запрос длиной до 256 символов.");

        return string.Join(" AND ", Tokenize(term).Distinct(StringComparer.Ordinal).Select(word => $"\"{word}\"*"));
    }

    private sealed class SearchHit
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public string Category { get; set; } = "";
        public BaseUnit BaseUnit { get; set; }
        public string? ImageUrl { get; set; }
    }
}
