using System.Text;

namespace FridgeChef.Api;

public static class UnitConversion
{
    public const decimal MaximumQuantity = 999_999_999.999m;

    public static string Normalize(string value) => string.Join(' ', value.Normalize(NormalizationForm.FormKC)
        .ToLowerInvariant().Replace('ё', 'е').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static BaseUnit Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "g" or "г" or "gram" or "grams" or "kg" or "кг" => BaseUnit.G,
        "ml" or "мл" or "l" or "л" => BaseUnit.Ml,
        "pcs" or "pc" or "шт" or "шт." => BaseUnit.Pcs,
        _ => throw new ArgumentException("Недопустимая единица измерения.")
    };

    public static decimal ToBase(decimal quantity, string unit) => unit.Trim().ToLowerInvariant() switch
    {
        "kg" or "кг" or "l" or "л" => quantity * 1000m,
        _ => quantity
    };

    public static decimal ValidatedAmount(decimal quantity, string unit, BaseUnit expected)
    {
        if (Parse(unit) != expected) throw new ArgumentException("Несовместимая единица измерения.");
        if (quantity <= 0m || quantity > MaximumQuantity)
            throw new ArgumentException("Количество должно быть положительным и в допустимом диапазоне.");

        var amount = ToBase(quantity, unit);
        if (amount > MaximumQuantity || decimal.Round(amount, 3) != amount)
            throw new ArgumentException("Укажите количество с точностью до трёх знаков в базовой единице.");

        return amount;
    }

    public static string Display(BaseUnit unit) => unit switch { BaseUnit.G => "g", BaseUnit.Ml => "ml", _ => "pcs" };
}
