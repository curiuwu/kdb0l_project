using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace FridgeChef.Api;

internal enum SearchVocabulary { Ingredients, Catalog, RecipeTitles }

internal static partial class CatalogSearchTerms
{
    private static readonly HashSet<string> Connectors =
        ["в", "во", "и", "из", "к", "на", "по", "с", "со"];

    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{M}\p{N}]*", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    public static IEnumerable<string> Tokenize(string text) => Words().Matches(text).Select(match => match.Value);

    public static string[] Parse(string term)
    {
        if (term.Length > 256)
            throw new ArgumentException("Введите поисковый запрос длиной до 256 символов.");

        var words = Tokenize(term).Distinct(StringComparer.Ordinal).ToArray();
        var meaningful = words.Where(word => !Connectors.Contains(word)).ToArray();
        return meaningful.Length == 0 ? words : meaningful;
    }

    public static async Task<WordForms> LoadFormsAsync(FridgeChefDbContext db,
        IEnumerable<string> words, SearchVocabulary vocabulary, CancellationToken ct)
    {
        var roots = words.Where(RussianSearchStemmer.CanStem)
            .SelectMany(word => new[] { RussianSearchStemmer.Stem(word), RussianSearchStemmer.NounStem(word) })
            .Distinct(StringComparer.Ordinal).ToArray();
        if (roots.Length == 0) return new WordForms([]);

        var rootsJson = JsonSerializer.Serialize(roots);
        var query = vocabulary switch
        {
            SearchVocabulary.Ingredients => db.Database.SqlQuery<string>($"""
                SELECT DISTINCT words.term AS Value FROM json_each({rootsJson}) AS roots
                CROSS JOIN IngredientSearchVocabulary AS words
                WHERE words.term >= roots.value AND words.term < roots.value || char(1114111)
                """),
            SearchVocabulary.RecipeTitles => db.Database.SqlQuery<string>($"""
                SELECT DISTINCT words.term AS Value FROM json_each({rootsJson}) AS roots
                CROSS JOIN RecipeSearchVocabulary AS words
                WHERE words.col = 'Title'
                AND words.term >= roots.value AND words.term < roots.value || char(1114111)
                """),
            _ => db.Database.SqlQuery<string>($"""
                SELECT words.term AS Value FROM json_each({rootsJson}) AS roots
                CROSS JOIN RecipeSearchVocabulary AS words
                WHERE words.term >= roots.value AND words.term < roots.value || char(1114111)
                UNION
                SELECT words.term FROM json_each({rootsJson}) AS roots
                CROSS JOIN IngredientSearchVocabulary AS words
                WHERE words.term >= roots.value AND words.term < roots.value || char(1114111)
                """)
        };
        var terms = await query.ToListAsync(ct);
        return new WordForms(terms);
    }

    public static string MatchWord(string word, WordForms forms, bool prefix = true)
    {
        var original = prefix ? $"\"{word}\"*" : $"\"{word}\"";
        var variants = forms.For(word)
            .Where(form => prefix ? !form.StartsWith(word, StringComparison.Ordinal) : form != word)
            .Select(form => $"\"{form}\"");
        return Or(variants.Prepend(original));
    }

    public static string Or(IEnumerable<string> alternatives) => $"({string.Join(" OR ", alternatives)})";

    internal sealed class WordForms(IEnumerable<string> terms)
    {
        private readonly ILookup<string, string> _stems = terms.ToLookup(RussianSearchStemmer.Stem, StringComparer.Ordinal);

        // A verb suffix can also be the last letter of a food name, as in "банан".
        private readonly ILookup<string, string> _nouns = terms.ToLookup(RussianSearchStemmer.NounStem, StringComparer.Ordinal);

        public IEnumerable<string> For(string word) => _stems[RussianSearchStemmer.Stem(word)]
            .Union(_nouns[RussianSearchStemmer.NounStem(word)], StringComparer.Ordinal);
    }
}
