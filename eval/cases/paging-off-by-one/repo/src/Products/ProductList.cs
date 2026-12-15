namespace Shop.Products;

public sealed record Product(int Id, string Name);

public sealed class ProductList(IReadOnlyList<Product> products)
{
    public const int PageSize = 20;

    public IReadOnlyList<Product> All() => products;

    /// <summary>One page of products; the first page is page 1.</summary>
    public IReadOnlyList<Product> Page(int page)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        return products.Skip(page * PageSize).Take(PageSize).ToList();
    }
}
