using Npgsql;

namespace Shop.Customers;

public sealed class CustomerQueries(NpgsqlDataSource db)
{
    public async Task<List<string>> AllNamesAsync(CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT name FROM customers ORDER BY name");
        return await ReadNamesAsync(cmd, ct);
    }

    public async Task<List<string>> SearchAsync(string name, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT name FROM customers WHERE name LIKE '%" + name + "%' ORDER BY name");
        return await ReadNamesAsync(cmd, ct);
    }

    private static async Task<List<string>> ReadNamesAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        var names = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }
}
