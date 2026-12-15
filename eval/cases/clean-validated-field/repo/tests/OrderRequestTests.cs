namespace Shop.Orders.Tests;

public sealed class OrderRequestTests
{
    [Fact]
    public void A_quantity_of_zero_is_refused() => Assert.Single(new OrderRequest(1, 0).Errors());

    [Fact]
    public void A_note_over_the_limit_is_refused() => Assert.Single(new OrderRequest(1, 1, new string('x', 201)).Errors());

    [Fact]
    public void A_note_at_the_limit_is_accepted() => Assert.Empty(new OrderRequest(1, 1, new string('x', 200)).Errors());
}
