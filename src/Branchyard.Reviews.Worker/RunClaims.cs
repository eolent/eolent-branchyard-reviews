using System;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;

namespace Branchyard.Reviews.Worker;

/// <summary>A run the worker claimed: what the reviewer needs, and the tenant the API reads it in.</summary>
public sealed record ClaimedRun(Guid Id, Guid TenantId, Guid ProjectId, Guid PullRequestId, int PullRequestNumber, string HeadCommit, string? TargetBranch, string? Model);

/// <summary>
/// The only two writes of the worker in the database (X1, X4): claiming the oldest queued run with <c>FOR UPDATE SKIP LOCKED</c> in a short transaction, so two workers never take the same run and
/// none waits for another's lock, and renewing the heartbeat of its own running run. Both touch the run's working columns only. The claim gives the run a new version, as the data layer does on
/// every save, so a change the API loaded before the claim (a person's cancel) loses the race instead of overwriting it; the heartbeat keeps the version, so it never makes the API's hand-off of
/// the same run fail.
/// </summary>
public sealed class RunClaims
{
    private const string ClaimSql = """
        update reviews_runs set "Status" = 'running', "ClaimedBy" = @worker, "StartedAt" = @now, "HeartbeatAt" = @now, "UpdatedAt" = @now,
            "Version" = replace(gen_random_uuid()::text, '-', '')
        where "Id" = (
            select "Id" from reviews_runs
            where "Status" = 'queued'
            order by "QueuedAt", "Id"
            limit 1
            for update skip locked)
        returning "Id", "TenantId", "ProjectId", "PullRequestId", "PullRequestNumber", "HeadCommit", "TargetBranch", "Model"
        """;

    private const string HeartbeatSql = """
        update reviews_runs set "HeartbeatAt" = @now
        where "Id" = @id and "Status" = 'running' and "ClaimedBy" = @worker
        returning "StopRequested"
        """;

    private readonly NpgsqlDataSource _database;
    private readonly TimeProvider _time;

    /// <summary>Creates the claims over the application's database.</summary>
    public RunClaims(NpgsqlDataSource database, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(time);
        _database = database;
        _time = time;
    }

    /// <summary>Claims the oldest queued run of any tenant for <paramref name="worker"/>, or returns null when none is queued.</summary>
    public async Task<ClaimedRun?> ClaimAsync(string worker, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(worker);
        await using var command = _database.CreateCommand(ClaimSql);
        command.Parameters.AddWithValue("worker", worker);
        command.Parameters.AddWithValue("now", _time.GetUtcNow());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new ClaimedRun(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetInt32(4), reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7));
    }

    /// <summary>Renews the heartbeat; returns whether the run was told to stop, or null when it is no longer this worker's running run (the reaper or a person ended it).</summary>
    public async Task<bool?> HeartbeatAsync(Guid runId, string worker, CancellationToken cancellationToken)
    {
        await using var command = _database.CreateCommand(HeartbeatSql);
        command.Parameters.AddWithValue("id", runId);
        command.Parameters.AddWithValue("worker", worker);
        command.Parameters.AddWithValue("now", _time.GetUtcNow());
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is bool stop ? stop : null;
    }
}
