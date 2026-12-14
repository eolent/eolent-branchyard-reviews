using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Contracts;
using Branchyard.Reviews.Domain;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Outbox;

namespace Branchyard.Reviews.Application;

/// <summary>
/// What happens, in the same transaction, when a run reaches a terminal state: the outcome of its head by the rules of OC2, <c>reviews.run.completed</c>, and <c>reviews.outcome.changed</c> when the
/// outcome changed (PRD section 7, ERD section 5). Every path that ends a run goes through here, so no run ends without its event.
/// </summary>
public sealed class RunResults
{
    private readonly IReviewOutcomeStore _outcomes;
    private readonly IOutbox _outbox;
    private readonly IIdGenerator _ids;
    private readonly TimeProvider _time;

    /// <summary>Creates the service.</summary>
    public RunResults(IReviewOutcomeStore outcomes, IOutbox outbox, IIdGenerator ids, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
        ArgumentNullException.ThrowIfNull(outcomes);
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(ids);
        _outcomes = outcomes;
        _outbox = outbox;
        _ids = ids;
    }

    /// <summary>Records each run of <paramref name="runs"/> that is terminal; a run that is only being stopped is recorded later, when it ends.</summary>
    public async Task RecordEndedAsync(IEnumerable<ReviewRun> runs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runs);
        foreach (var run in runs.Where(static r => r.IsTerminal))
        {
            await RecordAsync(run, default, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Records one run that reached a terminal state, with the counts of its findings.</summary>
    public async Task RecordAsync(ReviewRun run, SeverityCounts counts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (!run.IsTerminal)
        {
            throw new InvalidOperationException($"Run {run.Id} is {run.Status}, not terminal.");
        }

        var shown = ReviewMapping.Counts(counts);
        _outbox.Publish(ReviewEventTypes.RunCompleted,
            new ReviewRunCompletedData(run.Id, run.PullRequestId, run.ProjectId, run.HeadCommit, ReviewMapping.Code(run.Status), run.ReasonCode, shown), run.Id.ToString());

        if (ReviewOutcome.Of(run.Status, counts) is not { } next)
        {
            return;
        }

        var outcome = await _outcomes.GetAsync(run.PullRequestId, run.HeadCommit, cancellationToken).ConfigureAwait(false);
        if (outcome is null)
        {
            outcome = ReviewOutcome.First(_ids.NewId(), run.PullRequestId, run.HeadCommit, run.Id, next, counts);
            outcome.CreatedAt = _time.GetUtcNow();
            _outcomes.Add(outcome);
        }
        else if (!outcome.Apply(run.Id, next, counts))
        {
            return;
        }

        outcome.UpdatedAt = _time.GetUtcNow();

        _outbox.Publish(ReviewEventTypes.OutcomeChanged,
            new ReviewOutcomeChangedData(outcome.PullRequestId, outcome.HeadCommit, ReviewMapping.Code(outcome.Outcome), ReviewMapping.Counts(outcome.Counts)), outcome.PullRequestId.ToString());
    }
}
