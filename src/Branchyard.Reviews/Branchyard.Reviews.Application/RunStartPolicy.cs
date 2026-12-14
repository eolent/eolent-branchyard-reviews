using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Contracts;
using Branchyard.Reviews.Domain;

namespace Branchyard.Reviews.Application;

/// <summary>What happens to a request for a run (ERD section 4, step 4).</summary>
public enum StartAction
{
    /// <summary>Insert the run, queued (every rule allowed it).</summary>
    Start,

    /// <summary>Insert the run as skipped with the refusing rule's code (an automatic run, R3).</summary>
    Skip,

    /// <summary>Insert nothing and answer the code to the person (a manual run, R3).</summary>
    Refuse,

    /// <summary>Insert nothing and answer nothing: the same-head rule (never stored, R3 rule 3), a head that is no longer current (R3 rule 2), or a refused repeat of the reaper (X2).</summary>
    Drop,
}

/// <summary>The decision of the chain of start rules.</summary>
/// <param name="Action">What to do.</param>
/// <param name="Code">The refusing rule's code; null for <see cref="StartAction.Start"/>.</param>
public sealed record StartDecision(StartAction Action, string? Code)
{
    /// <summary>
    /// The older heads' runs are superseded before this run is inserted (R5): only when a run of the current head of an open pull request is inserted. A run skipped because the pull request
    /// is closed supersedes nothing (R6 cancels its runs); a head that is not current is never inserted (<see cref="StartAction.Drop"/>), so it cannot supersede the current head's runs.
    /// </summary>
    public bool SupersedesOlderHeads => Action is StartAction.Start || (Action is StartAction.Skip && Code != ReasonCodes.PullRequestClosed);
}

/// <summary>
/// The module's own start rules (R3) and the chain that appends those of other add-ons (E1). The rules are pure functions of a <see cref="ReviewStartContext"/>, read before the chain runs (ERD section 4).
/// </summary>
public static class RunStartPolicy
{
    private static readonly ReviewStartVerdict Allow = ReviewStartVerdict.Allow;

    /// <summary>The module's own rules, in the order of R3.</summary>
    public static IReadOnlyList<Func<ReviewStartContext, ReviewStartVerdict>> OwnRules { get; } =
    [
        TargetEnabled,
        PullRequestOpenAtThisHead,
        SameHead,
        Forks,
        Drafts,
        OneAtATime,
    ];

    /// <summary>Rule 1: the target is enabled and its project active (T3).</summary>
    public static ReviewStartVerdict TargetEnabled(ReviewStartContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Target.IsEnabled && context.Target.IsProjectActive ? Allow : ReviewStartVerdict.Refuse(ReasonCodes.TargetDisabled);
    }

    /// <summary>Rule 2: the pull request is open, and the head asked for is still its head (a repeat of the reaper names an older one, X2).</summary>
    public static ReviewStartVerdict PullRequestOpenAtThisHead(ReviewStartContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.PullRequest.IsOpen)
        {
            return ReviewStartVerdict.Refuse(ReasonCodes.PullRequestClosed);
        }

        return string.Equals(context.PullRequest.HeadCommit, context.HeadCommit, StringComparison.OrdinalIgnoreCase) ? Allow : ReviewStartVerdict.Refuse(ReasonCodes.HeadNotCurrent);
    }

    /// <summary>Rule 3: an automatic run is refused when the head already has a run that is not skipped, failed or superseded; a manual one is "another round".</summary>
    public static ReviewStartVerdict SameHead(ReviewStartContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Trigger != ReviewTrigger.Automatic)
        {
            return Allow;
        }

        return OfHead(context).Any(static r => r.Status is not (ReviewRunStatus.Skipped or ReviewRunStatus.Failed or ReviewRunStatus.Superseded)) ? ReviewStartVerdict.Refuse(ReasonCodes.SameHead) : Allow;
    }

    /// <summary>Rule 4: an automatic run of a pull request from a fork needs the target's consent (T2).</summary>
    public static ReviewStartVerdict Forks(ReviewStartContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Trigger == ReviewTrigger.Automatic && context.PullRequest.IsFromFork && !context.Target.ReviewForksAutomatically ? ReviewStartVerdict.Refuse(ReasonCodes.FromFork) : Allow;
    }

    /// <summary>Rule 5: no automatic run of a draft; a draft flag <c>sources</c> does not know counts as not a draft.</summary>
    public static ReviewStartVerdict Drafts(ReviewStartContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Trigger == ReviewTrigger.Automatic && context.PullRequest.IsDraft == true ? ReviewStartVerdict.Refuse(ReasonCodes.Draft) : Allow;
    }

    /// <summary>Rule 6: a manual run is refused while a run of the same head is in progress and not being stopped. Runs of older heads never block: they are superseded first (R5).</summary>
    public static ReviewStartVerdict OneAtATime(ReviewStartContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Trigger != ReviewTrigger.Manual)
        {
            return Allow;
        }

        return OfHead(context).Any(static r => IsActive(r)) ? ReviewStartVerdict.Refuse(ReasonCodes.RunInProgress) : Allow;
    }

    /// <summary>
    /// Runs the module's rules, then the rules of other add-ons in their fixed order; the first refusal decides. An automatic refusal is stored as a skipped run, except the same-head rule's
    /// (never stored) and a refused repeat of the reaper (<paramref name="isRepeat"/>, nothing inserted); a manual refusal is answered to the person.
    /// </summary>
    public static async Task<StartDecision> DecideAsync(ReviewStartContext context, IEnumerable<IReviewStartRule> otherRules, bool isRepeat, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(otherRules);
        foreach (var rule in OwnRules)
        {
            var verdict = rule(context);
            if (!verdict.Allowed)
            {
                return Refused(context, verdict.Code!, isRepeat);
            }
        }

        foreach (var rule in otherRules)
        {
            var verdict = await rule.DecideAsync(context, cancellationToken).ConfigureAwait(false);
            if (!verdict.Allowed)
            {
                return Refused(context, $"{rule.ModuleName}.{verdict.Code}", isRepeat);
            }
        }

        return new StartDecision(StartAction.Start, null);
    }

    private static StartDecision Refused(ReviewStartContext context, string code, bool isRepeat)
    {
        // A head that is no longer current is answered to nobody and stored nowhere: a run of it would be a run of a commit the pull request no longer has.
        if (code is ReasonCodes.SameHead or ReasonCodes.HeadNotCurrent || isRepeat)
        {
            return new StartDecision(StartAction.Drop, code);
        }

        return new StartDecision(context.Trigger == ReviewTrigger.Automatic ? StartAction.Skip : StartAction.Refuse, code);
    }

    private static IEnumerable<ReviewRunSummary> OfHead(ReviewStartContext context)
        => context.Runs.Where(r => string.Equals(r.HeadCommit, context.HeadCommit, StringComparison.OrdinalIgnoreCase));

    private static bool IsActive(ReviewRunSummary run) => (run.Status is ReviewRunStatus.WaitingForChecks or ReviewRunStatus.Queued or ReviewRunStatus.Running) && !run.StopRequested;
}

/// <summary>What the handlers of the <c>sources</c> events do with runs (R1, R5, R6): pure functions, applied in the transaction of ERD section 4.</summary>
public static class RunEventPolicy
{
    /// <summary>
    /// Whether an event about a new pull request or a new head asks for an automatic run (R1): only for an enabled target with automatic reviews on, and only when the head has no run yet. The one
    /// exception is a draft that became ready (R3 rule 5): its head's runs are all skipped with the reason <c>draft</c>.
    /// </summary>
    public static bool AsksForRun(ReviewTargetState? target, bool? isDraftNow, IReadOnlyCollection<ReviewRun> runsOfHead)
    {
        ArgumentNullException.ThrowIfNull(runsOfHead);
        if (target is null || !target.IsEnabled || !target.AutomaticReviews)
        {
            return false;
        }

        if (runsOfHead.Count == 0)
        {
            return true;
        }

        return isDraftNow == false && runsOfHead.All(static r => r.Status == RunStatus.Skipped && r.ReasonCode == ReasonCodes.Draft);
    }

    /// <summary>A run for <paramref name="newHead"/> is inserted: the active runs of other heads of the pull request are superseded, or told to stop while running (R5). Returns the runs changed.</summary>
    public static IReadOnlyList<ReviewRun> SupersedeOlderHeads(IEnumerable<ReviewRun> runsOfPullRequest, string newHead, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(runsOfPullRequest);
        var changed = runsOfPullRequest.Where(r => r.IsActive && !string.Equals(r.HeadCommit, newHead, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var run in changed)
        {
            run.Supersede(now);
        }

        return changed;
    }

    /// <summary>The pull request closed: its active runs are cancelled, or told to stop while running (R6). Returns the runs changed.</summary>
    public static IReadOnlyList<ReviewRun> CancelForClosedPullRequest(IEnumerable<ReviewRun> runsOfPullRequest, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(runsOfPullRequest);
        var changed = runsOfPullRequest.Where(static r => r.IsActive).ToList();
        foreach (var run in changed)
        {
            run.Cancel(ReasonCodes.PullRequestClosed, now);
        }

        return changed;
    }

    /// <summary>A run as the start rules see it.</summary>
    public static ReviewRunSummary Summary(ReviewRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return new ReviewRunSummary(run.Id, run.HeadCommit, Status(run.Status), run.ReasonCode, run.StopRequested);
    }

    /// <summary>The domain's state as the Contracts name it, by name, so a reordered enum cannot map to the wrong state.</summary>
    public static ReviewRunStatus Status(RunStatus status) => status switch
    {
        RunStatus.WaitingForChecks => ReviewRunStatus.WaitingForChecks,
        RunStatus.Queued => ReviewRunStatus.Queued,
        RunStatus.Running => ReviewRunStatus.Running,
        RunStatus.Completed => ReviewRunStatus.Completed,
        RunStatus.Skipped => ReviewRunStatus.Skipped,
        RunStatus.Failed => ReviewRunStatus.Failed,
        RunStatus.Superseded => ReviewRunStatus.Superseded,
        RunStatus.Cancelled => ReviewRunStatus.Cancelled,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };
}
