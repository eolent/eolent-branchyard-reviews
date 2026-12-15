namespace Shop.Sessions;

public sealed record Session(Guid Id, string UserId, DateTimeOffset ExpiresAt);

public sealed class SessionStore
{
    private readonly List<Session> _sessions = [];

    public void Add(Session session) => _sessions.Add(session);

    public IReadOnlyList<Session> All => _sessions;

    public int RemoveWhere(Func<Session, bool> match) => _sessions.RemoveAll(s => match(s));
}
