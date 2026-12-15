namespace Shop.Orders;

public sealed record Order(int Id, string CustomerId, decimal Total, bool IsPaid);

public interface IOrderStore
{
    Task<Order?> FindAsync(int id, CancellationToken ct);
    Task<IReadOnlyList<Order>> ForCustomerAsync(string customerId, CancellationToken ct);
    Task DeleteAsync(int id, CancellationToken ct);
}
