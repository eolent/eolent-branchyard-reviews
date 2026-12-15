namespace Shop.Billing;

public static class InvoicePrinter
{
    public static string Footer(Invoice invoice) => $"Subtotal {invoice.Subtotal:0.00}, total {invoice.GrandTotal:0.00}";
}
