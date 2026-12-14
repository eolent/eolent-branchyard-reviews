using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Contracts;
using Branchyard.Reviews.Domain;
using Branchyard.Sources.Contracts;
using Eolent.Kernel.Identifiers;

namespace Branchyard.Reviews.Application;

/// <summary>A request for a run of one head (R1, R2, E3, the reaper's repeat of X2).</summary>
/// <param name="PullRequestId">The pull request of <c>sources</c>.</param>
/// <param name="HeadCommit">The head asked for; null asks for the pull request's current head.</param>
/// <param name="Trigger">Automatic or manual.</param>
/// <param name="TriggerSource">Who asked.</param>
/// <param name="RequestedBy">The person, for a request from the UI.</param>
/// <param name="RepeatOf">For the reaper's repeat (X2): the failed run that is asked again; the request takes its head, trigger, trigger source and person.</param>
public sealed record RunRequest(Guid PullRequestId, string? HeadCommit, RunTrigger Trigger, RunTriggerSource TriggerSource, Guid? RequestedBy, ReviewRun? RepeatOf = null)
{
    /// <summary>The repeat of a failed run (X2), with everything the failed run was asked with.</summary>
    public static RunRequest Repeat(ReviewRun failed)
    {
        ArgumentNullException.ThrowIfNull(failed);
        return new RunRequest(failed.PullRequestId, failed.HeadCommit, failed.Trigger, failed.TriggerSource, failed.RequestedBy, failed);
    }
}

/// <summary>What a request led to: the decision, and the run it inserted (queued or skipped), if any.</summary>
/// <param name="Decision">The decision of the start rules; null when <c>sources</c> does not know the pull request.</param>
/// <param name="Run">The inserted run, or null.</param>
public sealed record RunStart(StartDecision? Decision, ReviewRun? Run);

/// <summary>
/// Steps 1 to 5 of ERD section 4 for one request, in the caller's unit of work: read, decide with the chain of start rules, supersede older heads, insert the run, record what ended. The caller
/// commits; when the commit fails on the index of runs in progress (R4), the caller decides again from step 1 in a fresh unit of work, where it sees the winner's run.
/// </summary>
public sealed class RunStarter
{
    private readonly IReviewRunStore _runs;
    private readonly IReviewTargetStore _targets;
    private readonly IPullRequestLookup _pullRequests;
    private readonly IProjectLookup _projects;
    private readonly IEnumerable<IReviewStartRule> _otherRules;
    private readonly RunResults _results;
    private readonly IIdGenerator _ids;
    private readonly TimeProvider _time;

    /// <summary>Creates the service.</summary>
    public RunStarter(IReviewRunStore runs, IReviewTargetStore targets, IPullRequestLookup pullRequests, IProjectLookup projects, IEnumerable<IReviewStartRule> otherRules, RunResults results,
        IIdGenerator ids, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(pullRequests);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(otherRules);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(time);
        _runs = runs;
        _targets = targets;
        _pullRequests = pullRequests;
        _projects = projects;
        _otherRules = otherRules;
        _results = results;
        _ids = ids;
        _time = time;
    }

    /// <summary>Decides one request and stages its changes; nothing is saved until the caller commits.</summary>
    public async Task<RunStart> StartAsync(RunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var pullRequest = await _pullRequests.GetAsync(request.PullRequestId, cancellationToken).ConfigureAwait(false);
        if (pullRequest is null)
        {
            return new RunStart(null, null);
        }

        // A repeat names the failed run's head; rule 2 (PullRequestOpenAtThisHead) refuses it when the pull request has moved on, and a refused repeat is dropped (X2).
        var head = request.HeadCommit ?? pullRequest.HeadCommit;
        var project = await _projects.GetAsync(pullRequest.ProjectId, cancellationToken).ConfigureAwait(false);
        var target = await _targets.GetByProjectAsync(pullRequest.ProjectId, cancellationToken).ConfigureAwait(false);
        var runs = await _runs.ForDecisionAsync(pullRequest.Id, head, cancellationToken).ConfigureAwait(false);

        var context = new ReviewStartContext(
            new ReviewPullRequest(pullRequest.Id, pullRequest.ProjectId, pullRequest.Number, pullRequest.HeadCommit, ReviewRunService.IsOpen(pullRequest), pullRequest.IsFromFork,
                pullRequest.IsDraft),
            head,
            ReviewMapping.Trigger(request.Trigger),
            ReviewMapping.Source(request.TriggerSource),
            ReviewRunService.TargetState(target, project),
            [.. runs.Select(RunEventPolicy.Summary)]);
        var isRepeat = request.RepeatOf is not null;
        if (isRepeat && runs.Any(static r => r.IsActive))
        {
            // X2: a run of the pull request is in progress (a person asked meanwhile): no repeat.
            return new RunStart(new StartDecision(StartAction.Drop, ReasonCodes.RunInProgress), null);
        }

        var decision = await RunStartPolicy.DecideAsync(context, _otherRules, isRepeat, cancellationToken).ConfigureAwait(false);
        if (decision.Action is StartAction.Refuse or StartAction.Drop)
        {
            return new RunStart(decision, null);
        }

        var now = _time.GetUtcNow();
        if (decision.SupersedesOlderHeads)
        {
            await _results.RecordEndedAsync(RunEventPolicy.SupersedeOlderHeads(runs, head, now), cancellationToken).ConfigureAwait(false);
        }

        var run = ReviewRun.New(_ids.NewId(), pullRequest.ProjectId, pullRequest.Id, pullRequest.Number, head, pullRequest.TargetBranch, pullRequest.IsFromFork, request.Trigger,
            request.TriggerSource, request.RequestedBy, target?.Model, decision.Action == StartAction.Skip ? decision.Code : null, now);
        if (request.RepeatOf is { } failed)
        {
            run.Attempt = failed.Attempt + 1;
            run.RepeatOfRunId = failed.Id;
        }

        _runs.Add(run);
        if (run.IsTerminal)
        {
            await _results.RecordAsync(run, default, cancellationToken).ConfigureAwait(false);
        }

        return new RunStart(decision, run);
    }
}
