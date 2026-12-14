using Microsoft.EntityFrameworkCore;

namespace FridgeChef.Api;

internal sealed record IngredientStock(decimal Total, decimal Expiring);
internal sealed record IngredientDemand(Ingredient Ingredient, decimal Quantity, bool IsOptional = false);
internal sealed record IngredientUse(Ingredient Ingredient, decimal Quantity, bool IsExpiring);

internal sealed class IngredientAllocation(IngredientDemand demand)
{
    public IngredientDemand Demand { get; } = demand;
    public List<IngredientUse> Uses { get; } = [];
    public decimal Missing { get; set; } = demand.Quantity;
}

internal static class IngredientAllocator
{
    private sealed record Rule(string Substitute, int OriginalParts = 1, int SubstituteParts = 1);

    private static readonly Dictionary<string, Rule[]> Rules = new(StringComparer.Ordinal)
    {
        ["olive-oil"] = [new("vegetable-oil")],
        ["vegetable-oil"] = [new("olive-oil")],
        ["basil"] = [new("italian-herbs", 3, 1)],
        ["italian-herbs"] = [new("basil", 1, 3)],
        ["tomato"] = [new("cherry-tomato")],
        ["cherry-tomato"] = [new("tomato")],
        ["white-fish"] = [new("cod"), new("pollock"), new("hake")]
    };

    private static readonly string[] SubstituteSlugs = Rules.Values
        .SelectMany(rules => rules.Select(rule => rule.Substitute)).Distinct().ToArray();

    public static async Task<List<Ingredient>> LoadSubstitutesAsync(
        FridgeChefDbContext db, IReadOnlyDictionary<Guid, IngredientStock> stock, CancellationToken ct)
    {
        if (stock.Count == 0) return [];
        var ids = stock.Keys.ToArray();
        return await db.Ingredients.AsNoTracking()
            .Where(item => item.IsActive && ids.Contains(item.Id) && SubstituteSlugs.Contains(item.Slug))
            .ToListAsync(ct);
    }

    public static Dictionary<Guid, IngredientStock> CombineStock(
        IEnumerable<(Guid Id, decimal Quantity, DateOnly? Expires)> items, DateOnly today)
    {
        var cutoff = today.AddDays(3);
        return items.Where(item => item.Expires is null || item.Expires >= today)
            .GroupBy(item => item.Id)
            .ToDictionary(group => group.Key, group => new IngredientStock(group.Sum(item => item.Quantity),
                group.Where(item => item.Expires is not null && item.Expires <= cutoff).Sum(item => item.Quantity)));
    }

    public static IReadOnlyList<IngredientAllocation> Plan(
        IEnumerable<IngredientDemand> demands, IReadOnlyDictionary<Guid, IngredientStock> stock,
        IEnumerable<Ingredient> substitutes, Func<Ingredient, bool> isAllowed)
    {
        var candidates = substitutes.Where(item => item.IsActive && isAllowed(item)).ToLookup(item => item.Slug);
        var remaining = new Dictionary<Guid, IngredientStock>(stock);
        var plan = demands.Select(demand => new IngredientAllocation(demand)).ToArray();
        var eligible = plan.Where(row => isAllowed(row.Demand.Ingredient)).ToLookup(row => row.Demand.IsOptional);

        foreach (var optional in new[] { false, true })
        {
            foreach (var row in eligible[optional])
                Take(row, row.Demand.Ingredient, needed: row.Missing, remaining);

            foreach (var row in eligible[optional])
            {
                var original = row.Demand.Ingredient;
                if (row.Missing <= 0m || !Rules.TryGetValue(original.Slug, out var rules)) continue;
                var alternatives = rules.SelectMany(rule => candidates[rule.Substitute]
                        .Where(item => item.BaseUnit == original.BaseUnit && item.Id != original.Id)
                        .Select(item => (Rule: rule, Item: item)))
                    .OrderByDescending(entry => remaining.GetValueOrDefault(entry.Item.Id)?.Expiring > 0m)
                    .ThenBy(entry => entry.Item.Slug, StringComparer.Ordinal)
                    .ThenBy(entry => entry.Item.Id);
                foreach (var (rule, item) in alternatives)
                {
                    if (row.Missing <= 0m) break;
                    var needed = Math.Ceiling(row.Missing * rule.SubstituteParts / rule.OriginalParts * 1000m) / 1000m;
                    Take(row, item, needed, remaining, rule);
                }
            }
        }

        return plan;
    }

    private static void Take(IngredientAllocation row, Ingredient ingredient, decimal needed,
        Dictionary<Guid, IngredientStock> stock, Rule? rule = null)
    {
        if (needed <= 0m || !stock.TryGetValue(ingredient.Id, out var available) || available.Total <= 0m) return;
        var used = Math.Min(needed, available.Total);
        row.Uses.Add(new(ingredient, used, available.Expiring > 0m));
        stock[ingredient.Id] = new(available.Total - used, Math.Max(0m, available.Expiring - used));
        var covered = rule is null ? used : used * rule.OriginalParts / rule.SubstituteParts;
        row.Missing = used == needed ? 0m : Math.Max(0m, row.Missing - covered);
    }
}
