namespace Shop.Customers;

public static class CustomerEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/customers", (string? name, CustomerQueries q, CancellationToken ct) =>
            name is null ? q.AllNamesAsync(ct) : q.SearchAsync(name, ct)).RequireAuthorization();
    }
}
