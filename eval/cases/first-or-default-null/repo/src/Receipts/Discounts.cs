namespace Shop.Receipts;

public sealed record Discount(string Code, string Name, decimal Percent);

public sealed class Discounts(IReadOnlyList<Discount> all)
{
    public decimal PercentFor(string code) => all.FirstOrDefault(d => d.Code == code)?.Percent ?? 0m;

    /// <summary>The line the receipt prints for a code the customer typed.</summary>
    public string ReceiptLine(string code)
    {
        var discount = all.FirstOrDefault(d => d.Code == code);
        return $"{discount.Name} (-{discount.Percent}%)";
    }
}
