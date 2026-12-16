using Microsoft.EntityFrameworkCore;

namespace FridgeChef.Api;

internal static class RecipeTextSearch
{
    public static async Task<Dictionary<Guid, double>> SearchAsync(
        FridgeChefDbContext db, string term, CancellationToken ct)
    {
        var words = CatalogSearchTerms.Parse(term);
        if (words.Length == 0) return [];

        var forms = await CatalogSearchTerms.LoadFormsAsync(db, words, SearchVocabulary.Catalog, ct);
        var titleMatches = await FindRelatedTitlesAsync(db, words, forms, ct);
        var fullTextQuery = string.Join(" AND ", words.Select(word =>
        {
            var direct = CatalogSearchTerms.MatchWord(word, forms);
            return titleMatches.TryGetValue(word, out var titles)
                ? $"({direct} OR Title : {titles})"
                : direct;
        }));

        var hits = await db.Database.SqlQuery<SearchHit>($"""
            SELECT RecipeId AS Id, bm25(RecipeSearch, 0.0, 10.0, 1.0, 3.0, 5.0) AS Rank
            FROM RecipeSearch
            WHERE RecipeSearch MATCH {fullTextQuery}
            """).ToListAsync(ct);
        return hits.ToDictionary(hit => hit.Id, hit => hit.Rank);
    }

    private static async Task<Dictionary<string, string>> FindRelatedTitlesAsync(FridgeChefDbContext db,
        string[] words, CatalogSearchTerms.WordForms forms, CancellationToken ct)
    {
        var expandableWords = words.Where(word => word.Length >= 3).ToArray();
        if (expandableWords.Length == 0) return [];

        var ingredientQuery = CatalogSearchTerms.Or(expandableWords.Select(word =>
            CatalogSearchTerms.MatchWord(word, forms)));
        var ingredients = await db.Ingredients.FromSql($"""
            SELECT item.* FROM IngredientSearch
            JOIN Ingredients AS item ON item.Id = IngredientSearch.IngredientId
            WHERE IngredientSearch MATCH {ingredientQuery} AND item.IsActive = 1
            """).Include(item => item.Category).AsNoTracking().ToListAsync(ct);
        if (ingredients.Count == 0) return [];

        var indexedIngredients = ingredients.Select(ingredient =>
        {
            var names = ingredient.Aliases.Select(alias => alias.NormalizedAlias).Prepend(ingredient.NormalizedName).ToArray();
            var category = UnitConversion.Normalize($"{ingredient.Category.Name} {ingredient.Category.Slug}");
            var tokens = names.Append(category).SelectMany(CatalogSearchTerms.Tokenize)
                .Distinct(StringComparer.Ordinal).ToArray();
            return (Names: names, Tokens: tokens);
        }).ToArray();
        var titleNames = indexedIngredients.SelectMany(item => item.Names).Distinct(StringComparer.Ordinal)
            .ToDictionary(name => name, name => CatalogSearchTerms.Tokenize(name).ToArray(), StringComparer.Ordinal);
        var titleForms = await CatalogSearchTerms.LoadFormsAsync(
            db, titleNames.Values.SelectMany(tokens => tokens), SearchVocabulary.RecipeTitles, ct);

        var matches = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var word in expandableWords)
        {
            var variants = forms.For(word).ToHashSet(StringComparer.Ordinal);
            var alternatives = indexedIngredients
                .Where(item => item.Tokens.Any(token => token.StartsWith(word, StringComparison.Ordinal)
                    || variants.Contains(token)))
                .SelectMany(item => item.Names).Distinct(StringComparer.Ordinal)
                .Select(name => titleNames[name]).Where(tokens => tokens.Length > 0)
                .Select(tokens => $"({string.Join(" AND ", tokens.Select(token =>
                    CatalogSearchTerms.MatchWord(token, titleForms, prefix: false)))})").ToArray();
            if (alternatives.Length > 0) matches.Add(word, CatalogSearchTerms.Or(alternatives));
        }

        return matches;
    }

    private sealed class SearchHit
    {
        public Guid Id { get; set; }
        public double Rank { get; set; }
    }
}
