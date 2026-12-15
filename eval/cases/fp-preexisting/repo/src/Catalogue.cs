namespace Shop.Catalogue;

public interface ICatalogueDb
{
    Task<IReadOnlyList<string>> NamesAsync();
}

public sealed class Catalogue(ICatalogueDb db)
{
    public IReadOnlyList<string> Names() => db.NamesAsync().Result;

    public async Task<int> CountAsync() => (await db.NamesAsync()).Count;
}
