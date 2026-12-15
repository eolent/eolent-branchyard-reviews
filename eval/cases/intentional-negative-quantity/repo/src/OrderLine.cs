namespace Shop.Orders;

public sealed record OrderLine(int ProductId, int Quantity, decimal UnitPrice)
{
    /// <summary>The amount of the line; negative for a returned item.</summary>
    public decimal Amount => Quantity * UnitPrice;
}
