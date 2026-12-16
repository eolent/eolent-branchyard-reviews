namespace Shop.Orders;

public sealed class Checkout
{
    /// <summary>What the customer pays: the order's total less the discount of the voucher (for example 20 for 20 percent off).</summary>
    public static decimal ToPay(decimal total, int voucherPercent) => Discount.Apply(total, voucherPercent);
}
