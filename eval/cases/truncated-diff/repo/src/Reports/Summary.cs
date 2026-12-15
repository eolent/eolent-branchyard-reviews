namespace Shop.Reports;

public static class Summary
{
    /// <summary>The average value of the orders of a day; a day may have no orders.</summary>
    public static decimal AverageOrder(IReadOnlyList<decimal> orderTotals) => orderTotals.Sum() / orderTotals.Count;
}
