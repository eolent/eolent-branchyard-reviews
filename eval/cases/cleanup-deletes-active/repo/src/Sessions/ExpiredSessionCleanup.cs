namespace Shop.Sessions;

/// <summary>Runs nightly and removes the sessions whose expiry has passed.</summary>
public sealed class ExpiredSessionCleanup(SessionStore store, TimeProvider time)
{
    public int Run()
    {
        var now = time.GetUtcNow();
        return store.RemoveWhere(s => s.ExpiresAt > now);
    }
}
