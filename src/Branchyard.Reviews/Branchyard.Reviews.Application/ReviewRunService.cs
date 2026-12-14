using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Contracts;
using Branchyard.Reviews.Domain;
using Branchyard.Sources.Contracts;
using Eolent.Kernel.Authorization;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Persistence;

namespace Branchyard.Reviews.Application;

/// <summary>The use cases of runs that a person starts: another round (R2), cancel (R7), and reading the runs of a pull request (F1).</summary>
public sealed class ReviewRunService
{
    /// <summary>The most runs a list returns.</summary>
    public const int MaxRuns = 100;

    private readonly IReviewRunStore _runs;
    private readonly RunStarter _starter;
    private readonly RunResults _results;
    private readonly ICallerAccessor _caller;
    private readonly IUnitOfWork _unit;
    private readonly TimeProvider _time;

    /// <summary>Creates the service.</summary>
    public ReviewRunService(IReviewRunStore runs, RunStarter starter, RunResults results, ICallerAccessor caller, IUnitOfWork unit, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(starter);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(time);
        _runs = runs;
        _starter = starter;
        _results = results;
        _caller = caller;
        _unit = unit;
        _time = time;
    }

    /// <summary>
    /// Another round (R2): a manual run of the current head of an open pull request of an enabled target, decided by the chain of start rules (R3) in one transaction with the superseding of
    /// older heads (R5, ERD section 4). A refusal is answered with a stable code and changes nothing; a run started by another request at the same moment is refused as a run in progress (R4).
    /// </summary>
    public async Task<ReviewRun> RequestAsync(Guid pullRequestId, CancellationToken cancellationToken)
    {
        var person = (_caller.Current ?? throw EolentException.Unauthenticated()).Id;
        var start = await _starter.StartAsync(new RunRequest(pullRequestId, null, RunTrigger.Manual, RunTriggerSource.Ui, person), cancellationToken).ConfigureAwait(false);
        if (start.Decision is null)
        {
            throw EolentException.NotFound();
        }

        if (start.Run is null)
        {
            throw ReviewErrors.Refused(start.Decision.Code!);
        }

        try
        {
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (UniqueViolationException e) when (e.ConstraintName == RunIndexes.InProgress)
        {
            throw ReviewErrors.Refused(ReasonCodes.RunInProgress);
        }

        return start.Run;
    }

    /// <summary>Cancels a run that is waiting, queued or running (R7): at once, or through its worker while it runs.</summary>
    public async Task<ReviewRun> CancelAsync(ReviewRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (!run.IsActive)
        {
            throw EolentException.Of(ReviewErrors.NotInProgress, 409);
        }

        run.Cancel(ReasonCodes.CancelledByPerson, _time.GetUtcNow());
        if (run.IsTerminal)
        {
            await _results.RecordAsync(run, default, cancellationToken).ConfigureAwait(false);
        }

        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return run;
    }

    /// <summary>One run; 404 when there is none.</summary>
    public async Task<ReviewRun> GetRequiredAsync(Guid id, CancellationToken cancellationToken)
        => await _runs.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();

    /// <summary>The newest <see cref="MaxRuns"/> runs of a pull request, newest first (F1); <see cref="Page{T}.HasMore"/> says that older ones exist.</summary>
    public async Task<Page<ReviewRun>> ListForPullRequestAsync(Guid pullRequestId, CancellationToken cancellationToken)
    {
        var rows = await _runs.ListForPullRequestAsync(pullRequestId, MaxRuns + 1, cancellationToken).ConfigureAwait(false);
        return new Page<ReviewRun>([.. rows.Take(MaxRuns)], rows.Count > MaxRuns);
    }

    /// <summary>The target as the start rules see it; a project that is no target, or that <c>sources</c> no longer knows, counts as a disabled target (rule 1).</summary>
    public static ReviewTargetState TargetState(ReviewTarget? target, ProjectInfo? project)
        => target is null
            ? new ReviewTargetState(false, false, false, false)
            : new ReviewTargetState(target.IsEnabled, project is { State: "active" }, target.AutomaticReviews, target.ReviewForksAutomatically);

    /// <summary>Whether <c>sources</c> reports the pull request open.</summary>
    public static bool IsOpen(PullRequestInfo pullRequest)
    {
        ArgumentNullException.ThrowIfNull(pullRequest);
        return string.Equals(pullRequest.State, "open", StringComparison.Ordinal);
    }
}

/// <summary>The names of the database indexes the services read from a refused save.</summary>
public static class RunIndexes
{
    /// <summary>At most one run in progress per pull request that is not being stopped (R4).</summary>
    public const string InProgress = "ux_reviews_runs_in_progress";

    /// <summary>A project is a target at most once (T1).</summary>
    public const string TargetOfProject = "ux_reviews_targets_project";
}

/// <summary>The use cases of findings: list with the filters of F2, resolve (F3).</summary>
public sealed class FindingService
{
    private readonly IFindingStore _findings;
    private readonly IReviewRunStore _runs;
    private readonly ICallerAccessor _caller;
    private readonly IUnitOfWork _unit;
    private readonly TimeProvider _time;

    /// <summary>Creates the service.</summary>
    public FindingService(IFindingStore findings, IReviewRunStore runs, ICallerAccessor caller, IUnitOfWork unit, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(time);
        _findings = findings;
        _runs = runs;
        _caller = caller;
        _unit = unit;
        _time = time;
    }

    /// <summary>The findings of a run, by severity, file and line, filtered (F2); 404 for a run that does not exist.</summary>
    public async Task<IReadOnlyList<Finding>> ListAsync(Guid runId, bool unresolvedOnly, Severity? severity, CancellationToken cancellationToken)
    {
        _ = await _runs.GetAsync(runId, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();
        return await _findings.ListForRunAsync(runId, unresolvedOnly, severity, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>One finding; 404 when there is none.</summary>
    public async Task<Finding> GetRequiredAsync(Guid id, CancellationToken cancellationToken)
        => await _findings.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();

    /// <summary>Marks a loaded finding resolved or not resolved again (F3); the caller has checked <c>If-Match</c>.</summary>
    public async Task ResolveAsync(Finding finding, bool resolved, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(finding);
        var person = (_caller.Current ?? throw EolentException.Unauthenticated()).Id;
        var now = _time.GetUtcNow();
        finding.SetResolved(resolved, person, now);
        finding.UpdatedAt = now;
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
