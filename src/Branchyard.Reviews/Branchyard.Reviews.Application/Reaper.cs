using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Domain;
using Eolent.Kernel.Jobs;
using Eolent.Kernel.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Branchyard.Reviews.Application;

/// <summary>
/// The reaper of X2 (ERD section 5), one pass: it ends the runs whose heartbeat is older than the run timeout (<c>stalled</c>, or as its stop reason says for a run told to stop), then asks once
/// for a repeat of each failed first attempt whose reason may pass, through the start rules (section 4). Each run is its own transaction, in a scope of its own, so one failure does not undo the
/// others. It is the only path for repeats, whoever failed the run.
/// </summary>
public sealed partial class Reaper
{
    /// <summary>The most runs one pass handles of each kind.</summary>
    public const int BatchSize = 100;

    private readonly IServiceScopeFactory _scopes;
    private readonly IReviewsConfiguration _configuration;
    private readonly TimeProvider _time;
    private readonly ILogger<Reaper> _logger;

    /// <summary>Creates the reaper.</summary>
    public Reaper(IServiceScopeFactory scopes, IReviewsConfiguration configuration, TimeProvider time, ILogger<Reaper> logger)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _scopes = scopes;
        _configuration = configuration;
        _time = time;
        _logger = logger;
    }

    /// <summary>One pass in the current tenant; returns how many runs it ended and how many repeats it decided. A run that fails is logged and left to the next pass; the others go on.</summary>
    public async Task<(int Ended, int Repeats)> RunAsync(CancellationToken cancellationToken)
    {
        var timeout = await _configuration.GetRunTimeoutAsync(cancellationToken).ConfigureAwait(false);
        var ended = 0;
        IReadOnlyList<Guid> stalled;
        using (var scope = _scopes.CreateScope())
        {
            stalled = [.. (await scope.ServiceProvider.GetRequiredService<IReviewRunStore>().StalledAsync(_time.GetUtcNow() - timeout, BatchSize, cancellationToken).ConfigureAwait(false))
                .Select(static r => r.Id)];
        }

        foreach (var id in stalled)
        {
            try
            {
                ended += await EndStalledAsync(id, timeout, cancellationToken).ConfigureAwait(false) ? 1 : 0;
            }
#pragma warning disable CA1031 // One run's failure (a conflict with the hand-off of the same run, a transient database error) must not stop the pass; the next pass tries it again.
            catch (Exception e) when (e is not OperationCanceledException)
#pragma warning restore CA1031
            {
                LogRunFailed(e, id);
            }
        }

        IReadOnlyList<Guid> failed;
        using (var scope = _scopes.CreateScope())
        {
            failed = [.. (await scope.ServiceProvider.GetRequiredService<IReviewRunStore>().ToRepeatAsync(BatchSize, cancellationToken).ConfigureAwait(false)).Select(static r => r.Id)];
        }

        var repeats = 0;
        foreach (var id in failed)
        {
            try
            {
                await RepeatAsync(id, cancellationToken).ConfigureAwait(false);
                repeats++;
            }
#pragma warning disable CA1031 // As above: the repeat stays undecided and the next pass decides it.
            catch (Exception e) when (e is not OperationCanceledException)
#pragma warning restore CA1031
            {
                LogRunFailed(e, id);
            }
        }

        return (ended, repeats);
    }

    private async Task<bool> EndStalledAsync(Guid runId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();
        var services = scope.ServiceProvider;
        var run = await services.GetRequiredService<IReviewRunStore>().GetAsync(runId, cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        if (run is not { Status: RunStatus.Running } || run.HeartbeatAt > now - timeout)
        {
            // The worker answered or renewed its heartbeat since the run was listed.
            return false;
        }

        run.Fail(ReasonCodes.Stalled, now);
        await services.GetRequiredService<RunResults>().RecordAsync(run, default, cancellationToken).ConfigureAwait(false);
        await services.GetRequiredService<IUnitOfWork>().CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task RepeatAsync(Guid failedId, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var services = scope.ServiceProvider;
            var failed = await services.GetRequiredService<IReviewRunStore>().GetAsync(failedId, cancellationToken).ConfigureAwait(false);
            if (failed is null || failed.RepeatDecided)
            {
                return;
            }

            var start = await services.GetRequiredService<RunStarter>().StartAsync(RunRequest.Repeat(failed), cancellationToken).ConfigureAwait(false);
            failed.RepeatDecided = true;
            failed.UpdatedAt = _time.GetUtcNow();
            await services.GetRequiredService<IUnitOfWork>().CommitAsync(cancellationToken).ConfigureAwait(false);
            LogRepeat(failedId, start.Run?.Id, start.Decision?.Code);
        }
        catch (UniqueViolationException)
        {
            // A run of the pull request started at the same moment, or another pass repeated it: the transaction was rolled back, so the decision is saved alone and the repeat is dropped.
            using var scope = _scopes.CreateScope();
            var services = scope.ServiceProvider;
            var failed = await services.GetRequiredService<IReviewRunStore>().GetAsync(failedId, cancellationToken).ConfigureAwait(false);
            if (failed is { RepeatDecided: false })
            {
                failed.RepeatDecided = true;
                failed.UpdatedAt = _time.GetUtcNow();
                await services.GetRequiredService<IUnitOfWork>().CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            LogRepeat(failedId, null, "collision");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The reaper could not handle run {RunId}; the next pass tries it again.")]
    private partial void LogRunFailed(Exception exception, Guid runId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Repeat of failed run {FailedRunId} decided: run {RepeatRunId}, refusal {Code}.")]
    private partial void LogRepeat(Guid failedRunId, Guid? repeatRunId, string? code);
}

/// <summary>The job <c>Reviews.ReapStalled</c> (X2), every five minutes in each tenant.</summary>
public sealed class ReapStalledJob : IJob
{
    /// <summary>The job's name in the manifest.</summary>
    public const string Name = "Reviews.ReapStalled";

    private readonly Reaper _reaper;

    /// <summary>Creates the job.</summary>
    public ReapStalledJob(Reaper reaper)
    {
        ArgumentNullException.ThrowIfNull(reaper);
        _reaper = reaper;
    }

    /// <inheritdoc />
    public async Task RunAsync(JobContext context, CancellationToken cancellationToken) => await _reaper.RunAsync(cancellationToken).ConfigureAwait(false);
}

/// <summary>
/// The job <c>Reviews.Dispatch</c> (W3), every minute in each tenant: waiting runs whose wait is over are queued. Without a build status from <c>sources</c> no run waits (W1, PRD section 9), so
/// this job finds nothing until that is offered; reading the checks themselves comes with it.
/// </summary>
public sealed class DispatchJob : IJob
{
    /// <summary>The job's name in the manifest.</summary>
    public const string Name = "Reviews.Dispatch";

    private readonly IReviewRunStore _runs;
    private readonly IUnitOfWork _unit;
    private readonly TimeProvider _time;

    /// <summary>Creates the job.</summary>
    public DispatchJob(IReviewRunStore runs, IUnitOfWork unit, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(time);
        _runs = runs;
        _unit = unit;
        _time = time;
    }

    /// <inheritdoc />
    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var due = await _runs.DueWaitingAsync(now, Reaper.BatchSize, cancellationToken).ConfigureAwait(false);
        foreach (var run in due)
        {
            run.Release(now);
        }

        if (due.Count > 0)
        {
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
