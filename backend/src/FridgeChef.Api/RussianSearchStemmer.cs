namespace FridgeChef.Api;

internal static class RussianSearchStemmer
{
    // Russian Snowball rules: https://snowballstem.org/algorithms/russian/stemmer.html
    private const string Vowels = "аеиоуыэюя";
    private static readonly string[] Gerunds = ["ившись", "ывшись", "ивши", "ывши", "ив", "ыв"];
    private static readonly string[] GerundsAfterVowel = ["вшись", "вши", "в"];
    private static readonly string[] Reflexives = ["ся", "сь"];
    private static readonly string[] Adjectives =
        ["ими", "ыми", "его", "ого", "ему", "ому", "ее", "ие", "ые", "ое", "ей", "ий", "ый", "ой",
         "ем", "им", "ым", "ом", "их", "ых", "ую", "юю", "ая", "яя", "ою", "ею"];
    private static readonly string[] Participles = ["ующ", "ивш", "ывш"];
    private static readonly string[] ParticiplesAfterVowel = ["вш", "ющ", "ем", "нн", "щ"];
    private static readonly string[] Verbs =
        ["ейте", "уйте", "ила", "ыла", "ена", "ите", "или", "ыли", "ило", "ыло", "ено", "ует", "уют",
         "ены", "ить", "ыть", "ишь", "ей", "уй", "ил", "ыл", "им", "ым", "ен", "ят", "ит", "ыт", "ую", "ю"];
    private static readonly string[] VerbsAfterVowel =
        ["ете", "йте", "ешь", "нно", "ла", "на", "ли", "ем", "ло", "но", "ет", "ют", "ны", "ть", "й", "л", "н"];
    private static readonly string[] Nouns =
        ["иями", "ями", "ами", "ией", "иям", "ием", "иях", "ев", "ов", "ие", "ье", "еи", "ии",
         "ей", "ой", "ий", "ям", "ем", "ам", "ом", "ах", "ях", "ию", "ью", "ия", "ья", "а", "е", "и",
         "й", "о", "у", "ы", "ь", "ю", "я"];

    public static bool CanStem(string word) => word.Length >= 3 && word.All(letter => letter is >= 'а' and <= 'я');

    public static string NounStem(string word)
    {
        if (!CanStem(word)) return word;

        var firstVowel = word.AsSpan().IndexOfAny(Vowels);
        if (firstVowel >= 0) Strip(ref word, firstVowel + 1, Nouns);
        return word;
    }

    public static string Stem(string word)
    {
        if (!CanStem(word)) return word;

        var firstVowel = word.AsSpan().IndexOfAny(Vowels);
        if (firstVowel < 0 || firstVowel == word.Length - 1) return word;

        var rv = firstVowel + 1;
        var r2 = NextRegion(word, NextRegion(word, 0));
        if (!Strip(ref word, rv, Gerunds) && !Strip(ref word, rv, GerundsAfterVowel, "ая"))
        {
            Strip(ref word, rv, Reflexives);
            if (Strip(ref word, rv, Adjectives))
            {
                if (!Strip(ref word, rv, Participles))
                    Strip(ref word, rv, ParticiplesAfterVowel, "ая");
            }
            else if (!Strip(ref word, rv, Verbs) && !Strip(ref word, rv, VerbsAfterVowel, "ая"))
            {
                Strip(ref word, rv, Nouns);
            }
        }

        Strip(ref word, rv, ["и"]);
        Strip(ref word, r2, ["ость", "ост"]);
        if (word.Length - rv >= 2 && word.EndsWith("нн", StringComparison.Ordinal))
            return word[..^1];
        if (Strip(ref word, rv, ["ейше", "ейш"]) && word.Length - rv >= 2
            && word.EndsWith("нн", StringComparison.Ordinal))
            return word[..^1];
        Strip(ref word, rv, ["ь"]);
        return word;
    }

    private static int NextRegion(string word, int start)
    {
        for (var index = start + 1; index < word.Length; index++)
        {
            if (Vowels.Contains(word[index - 1]) && !Vowels.Contains(word[index]))
                return index + 1;
        }
        return word.Length;
    }

    private static bool Strip(ref string word, int region, string[] endings, string? precedingLetters = null)
    {
        foreach (var ending in endings)
        {
            var start = word.Length - ending.Length;
            if (start < region || !word.EndsWith(ending, StringComparison.Ordinal)) continue;
            if (precedingLetters is not null && (start == region || !precedingLetters.Contains(word[start - 1])))
                continue;
            word = word[..start];
            return true;
        }
        return false;
    }
}
