namespace Shop.Users;

public sealed class User
{
    public required string Id { get; init; }
    public DateTimeOffset? LastSignInAt { get; set; }
}

public interface IUserDb
{
    Task<User?> FindAsync(string id, CancellationToken ct);
    Task SaveChangesAsync(CancellationToken ct);
}

public sealed class UserService(IUserDb db, TimeProvider time)
{
    public async Task<User?> GetAsync(string id, CancellationToken ct) => await db.FindAsync(id, ct);

    public async Task RecordSignInAsync(string id, CancellationToken ct)
    {
        var user = await db.FindAsync(id, ct) ?? throw new InvalidOperationException($"No user {id}.");
        user.LastSignInAt = time.GetUtcNow();
        db.SaveChangesAsync(ct);
    }
}
