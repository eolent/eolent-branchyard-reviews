using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Branchyard.Reviews.Contracts;

/// <summary>Why a run is asked for (PRD section 3).</summary>
public enum ReviewTrigger
{
    /// <summary>A new pull request or a new head.</summary>
    Automatic,

    /// <summary>A person asked ("another round").</summary>
    Manual,
}

/// <summary>Who asked for a run (PRD section 3).</summary>
public enum ReviewTriggerSource
{
    /// <summary>A <c>sources</c> event.</summary>
    Event,

    /// <summary>A person in Branchyard.</summary>
    Ui,

    /// <summary>Another add-on.</summary>
    Extension,
}

/// <summary>The states of a run (PRD section 5).</summary>
public enum ReviewRunStatus
{
    /// <summary>Waiting for the checks of the head.</summary>
    WaitingForChecks,

    /// <summary>Waiting for a worker.</summary>
    Queued,

    /// <summary>A worker reviews it.</summary>
    Running,

    /// <summary>Reviewed.</summary>
    Completed,

    /// <summary>Not reviewed: a start rule or a check refused it.</summary>
    Skipped,

    /// <summary>The review failed.</summary>
    Failed,

    /// <summary>A newer head was asked for.</summary>
    Superseded,

    /// <summary>The pull request closed or a person cancelled it.</summary>
    Cancelled,
}

/// <summary>The pull request a run is asked for, as <c>sources</c> reports it now.</summary>
/// <param name="Id">The pull request's id in <c>sources</c>.</param>
/// <param name="ProjectId">Its project's id in <c>sources</c>.</param>
/// <param name="Number">Its number on the code host.</param>
/// <param name="HeadCommit">Its current head commit.</param>
/// <param name="IsOpen">Whether it is open.</param>
/// <param name="IsFromFork">Whether it comes from a fork.</param>
/// <param name="IsDraft">Whether it is a draft; null when <c>sources</c> does not know (counts as not a draft).</param>
public sealed record ReviewPullRequest(Guid Id, Guid ProjectId, int Number, string HeadCommit, bool IsOpen, bool IsFromFork, bool? IsDraft);

/// <summary>The review target of the pull request's project, as the start rules see it.</summary>
/// <param name="IsEnabled">The target is enabled (T3).</param>
/// <param name="IsProjectActive">Its project is active in <c>sources</c> (T3).</param>
/// <param name="AutomaticReviews">Automatic reviews are on (T2).</param>
/// <param name="ReviewForksAutomatically">Pull requests from forks are reviewed automatically (T2).</param>
public sealed record ReviewTargetState(bool IsEnabled, bool IsProjectActive, bool AutomaticReviews, bool ReviewForksAutomatically);

/// <summary>A run the pull request already has: one of its head, or one in progress.</summary>
/// <param name="Id">The run's id.</param>
/// <param name="HeadCommit">The head it reviews.</param>
/// <param name="Status">Its state.</param>
/// <param name="ReasonCode">Why it was skipped, failed, superseded or cancelled.</param>
/// <param name="StopRequested">It is running and was told to stop: it no longer counts as in progress.</param>
public sealed record ReviewRunSummary(Guid Id, string HeadCommit, ReviewRunStatus Status, string? ReasonCode, bool StopRequested);

/// <summary>Everything a start rule decides on (PRD E1). The rules are functions of it: what they need is read before the chain runs (ERD section 4, step 1).</summary>
/// <param name="PullRequest">The pull request now.</param>
/// <param name="HeadCommit">The head the run is asked for.</param>
/// <param name="Trigger">Automatic or manual.</param>
/// <param name="TriggerSource">Event, person or another add-on.</param>
/// <param name="Target">The target of its project.</param>
/// <param name="Runs">The runs of the pull request that are in progress or belong to <paramref name="HeadCommit"/>.</param>
public sealed record ReviewStartContext(ReviewPullRequest PullRequest, string HeadCommit, ReviewTrigger Trigger, ReviewTriggerSource TriggerSource, ReviewTargetState Target, IReadOnlyList<ReviewRunSummary> Runs);

/// <summary>The answer of a start rule.</summary>
/// <param name="Allowed">The run may start, as far as this rule is concerned.</param>
/// <param name="Code">With a refusal: a stable code. Another add-on's code is stored prefixed with its module name.</param>
public sealed record ReviewStartVerdict(bool Allowed, string? Code)
{
    /// <summary>This rule allows the run.</summary>
    public static ReviewStartVerdict Allow { get; } = new(true, null);

    /// <summary>This rule refuses the run with a stable code.</summary>
    public static ReviewStartVerdict Refuse(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new(false, code);
    }
}

/// <summary>
/// A start rule of another add-on (PRD E1), appended after the module's own rules (R3). It allows or refuses; the first refusal gives the reason. A rule never changes anything: it is asked inside
/// the transaction that starts the run, and may be asked again when that transaction loses a race (ERD section 4).
/// </summary>
public interface IReviewStartRule
{
    /// <summary>The name of the module that adds the rule; its refusal codes are stored as <c>&lt;module&gt;.&lt;code&gt;</c>.</summary>
    string ModuleName { get; }

    /// <summary>Allows or refuses a run.</summary>
    ValueTask<ReviewStartVerdict> DecideAsync(ReviewStartContext context, CancellationToken cancellationToken);
}
