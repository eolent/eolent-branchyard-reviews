using System.Security.Claims;

namespace Shop.Orders;

public static class OrderEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/orders/{id:int}", async (int id, ClaimsPrincipal user, IOrderStore store, CancellationToken ct) =>
        {
            var order = await store.FindAsync(id, ct);
            if (order is null || order.CustomerId != user.FindFirstValue("sub"))
            {
                return Results.NotFound();
            }

            return Results.Ok(order);
        }).RequireAuthorization();

        app.MapDelete("/orders/{id:int}", async (int id, IOrderStore store, CancellationToken ct) =>
        {
            var order = await store.FindAsync(id, ct);
            if (order is null || order.IsPaid)
            {
                return Results.NotFound();
            }

            await store.DeleteAsync(id, ct);
            return Results.NoContent();
        }).RequireAuthorization();
    }
}
