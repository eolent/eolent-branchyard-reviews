namespace Shop.Billing;

public sealed record InvoiceLine(decimal Amount);

public sealed class Invoice(IReadOnlyList<InvoiceLine> lines, decimal shipping)
{
    public decimal Subtotal => lines.Sum(l => l.Amount);

    public decimal GrandTotal => Subtotal + shipping;
}
