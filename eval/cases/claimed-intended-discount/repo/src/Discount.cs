namespace Shop.Orders;

public static class Discount
{
    /// <summary>The price after a discount in percent, from 0 to 100.</summary>
    public static decimal Apply(decimal price, int percent)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(percent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100);
        return price * ((100 - percent) / 100);
    }
}
