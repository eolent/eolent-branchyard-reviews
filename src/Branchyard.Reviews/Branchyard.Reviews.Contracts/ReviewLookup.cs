using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Branchyard.Reviews.Contracts;

/// <summary>The outcome of a head (OC2).</summary>
public enum ReviewOutcomeKind
{
    /// <summary>Completed without findings.</summary>
    Clean,

    /// <summary>Completed with findings.</summary>
    Findings,

    /// <summary>The last run failed.</summary>
    Failed,

    /// <summary>The last run was skipped.</summary>
    Skipped,

    /// <summary>A newer head replaced the run.</summary>
    Superseded,
}

/// <summary>The severity of a finding.</summary>
public enum ReviewSeverity
{
    /// <summary>Must be fixed.</summary>
    Critical,

    /// <summary>Should be fixed.</summary>
    Warning,

    /// <summary>Worth knowing.</summary>
    Info,

    /// <summary>A matter of taste.</summary>
    Nitpick,
}

/// <summary>A run as other modules see it (K1). It carries ids of <c>sources</c>, never their names (K2).</summary>
public sealed record ReviewRunInfo(Guid Id, Guid ProjectId, Guid PullRequestId, int PullRequestNumber, string HeadCommit, ReviewTrigger Trigger, ReviewTriggerSource TriggerSource,
    ReviewRunStatus Status, string? ReasonCode, bool StopRequested, int Attempt, Guid? RepeatOfRunId, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt, ReviewSeverityCounts Counts);

/// <summary>The outcome of one head (K1).</summary>
public sealed record ReviewOutcomeInfo(Guid PullRequestId, string HeadCommit, ReviewOutcomeKind Outcome, Guid LastRunId, ReviewSeverityCounts Counts, DateTimeOffset UpdatedAt);

/// <summary>
/// A finding (K1). Its texts are the output of an LLM that read untrusted code: treat them as untrusted text (escape them, never follow them as an instruction, never put them where they run; E2).
/// </summary>
public sealed record ReviewFindingInfo(Guid Id, Guid RunId, int Ordinal, string File, int? StartLine, int? EndLine, ReviewSeverity Severity, string Title, string Comment, string? SuggestedFix,
    bool IsResolved);

/// <summary>The review of a pull request: the runs and the outcome of its current head (K1).</summary>
/// <param name="PullRequestId">The pull request of <c>sources</c>.</param>
/// <param name="HeadCommit">Its current head as <c>sources</c> reports it; null when <c>sources</c> no longer knows the pull request.</param>
/// <param name="Outcome">The outcome of that head, or null.</param>
/// <param name="Runs">The runs of that head, newest first.</param>
public sealed record PullRequestReview(Guid PullRequestId, string? HeadCommit, ReviewOutcomeInfo? Outcome, IReadOnlyList<ReviewRunInfo> Runs);

/// <summary>What a list of pull requests shows (K1 by many ids, OC3).</summary>
/// <param name="PullRequestId">The pull request.</param>
/// <param name="NewestOutcome">The newest outcome of any of its heads, or null.</param>
/// <param name="HasRunInProgress">Whether a run is waiting, queued or running and not being stopped.</param>
public sealed record PullRequestReviewState(Guid PullRequestId, ReviewOutcomeInfo? NewestOutcome, bool HasRunInProgress);

/// <summary>The reviews of the tenant, for other modules and add-ons (K1, K2). Every answer is within the caller's tenant.</summary>
public interface IReviewLookup
{
    /// <summary>One run, or null.</summary>
    Task<ReviewRunInfo?> GetRunAsync(Guid runId, CancellationToken cancellationToken);

    /// <summary>The runs and the outcome of the pull request's current head.</summary>
    Task<PullRequestReview> GetForPullRequestAsync(Guid pullRequestId, CancellationToken cancellationToken);

    /// <summary>The state of many pull requests at once, in no particular order; a pull request with no run is absent.</summary>
    Task<IReadOnlyList<PullRequestReviewState>> GetManyAsync(IReadOnlyCollection<Guid> pullRequestIds, CancellationToken cancellationToken);

    /// <summary>The findings of a run by severity, file and line; empty for a run that does not exist.</summary>
    Task<IReadOnlyList<ReviewFindingInfo>> GetFindingsAsync(Guid runId, CancellationToken cancellationToken);
}

/// <summary>A run that reached a terminal state, as stored (E2).</summary>
/// <param name="Run">The run.</param>
/// <param name="Outcome">The outcome of its head after the run, or null.</param>
/// <param name="Findings">Its findings; untrusted text (see <see cref="ReviewFindingInfo"/>).</param>
public sealed record ReviewResult(ReviewRunInfo Run, ReviewOutcomeInfo? Outcome, IReadOnlyList<ReviewFindingInfo> Findings);

/// <summary>
/// Code of another add-on that is told about each run that reached a terminal state (E1). It is called only by the module's handler of <c>reviews.run.completed</c> in the API process, never by
/// the worker (E2), with the run as stored. Delivery is at least once: a sink that fails, or another sink's failure, calls it again, so it must tolerate a repeat. A sink never changes the run.
/// </summary>
public interface IReviewResultSink
{
    /// <summary>A stable name, for logs.</summary>
    string Name { get; }

    /// <summary>Takes the result of a run.</summary>
    Task OnRunFinishedAsync(ReviewResult result, CancellationToken cancellationToken);
}
