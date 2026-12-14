using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Domain;

namespace Branchyard.Reviews.Application;

/// <summary>Where a page of a list starts: after the item at this instant with this id (keyset paging, newest first).</summary>
/// <param name="CreatedAt">The instant of the last item of the previous page.</param>
/// <param name="Id">Its id, which breaks ties.</param>
public sealed record PagePosition(DateTimeOffset CreatedAt, Guid Id);

/// <summary>A page of a list.</summary>
/// <typeparam name="T">The item.</typeparam>
/// <param name="Items">The items, newest first.</param>
/// <param name="HasMore">Whether a next page exists.</param>
public sealed record Page<T>(IReadOnlyList<T> Items, bool HasMore);

/// <summary>The targets (ERD <c>ReviewTarget</c>).</summary>
public interface IReviewTargetStore
{
    /// <summary>One target by id, or null.</summary>
    Task<ReviewTarget?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The target of a project, or null (T1: at most one).</summary>
    Task<ReviewTarget?> GetByProjectAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>A page of the targets, newest first.</summary>
    Task<Page<ReviewTarget>> ListAsync(int limit, PagePosition? after, CancellationToken cancellationToken);

    /// <summary>Adds a new target; it is saved by the unit of work.</summary>
    void Add(ReviewTarget target);
}

/// <summary>The runs (ERD <c>ReviewRun</c>).</summary>
public interface IReviewRunStore
{
    /// <summary>One run by id, or null.</summary>
    Task<ReviewRun?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>What the start rules read (ERD section 4, step 1): the runs of the pull request that are in progress or belong to <paramref name="headCommit"/>, tracked for change.</summary>
    Task<IReadOnlyList<ReviewRun>> ForDecisionAsync(Guid pullRequestId, string headCommit, CancellationToken cancellationToken);

    /// <summary>The runs of a pull request, newest first (F1).</summary>
    Task<IReadOnlyList<ReviewRun>> ListForPullRequestAsync(Guid pullRequestId, int limit, CancellationToken cancellationToken);

    /// <summary>Adds a new run; it is saved by the unit of work.</summary>
    void Add(ReviewRun run);

    /// <summary>The runs of one head of a pull request, newest first.</summary>
    Task<IReadOnlyList<ReviewRun>> ListForHeadAsync(Guid pullRequestId, string headCommit, CancellationToken cancellationToken);

    /// <summary>The pull requests among <paramref name="pullRequestIds"/> that have a run in progress that is not being stopped.</summary>
    Task<IReadOnlySet<Guid>> WithActiveRunAsync(IReadOnlyCollection<Guid> pullRequestIds, CancellationToken cancellationToken);

    /// <summary>Running runs whose heartbeat is older than <paramref name="before"/> (X2), tracked for change.</summary>
    Task<IReadOnlyList<ReviewRun>> StalledAsync(DateTimeOffset before, int limit, CancellationToken cancellationToken);

    /// <summary>Failed first attempts whose reason may pass and whose repeat is not decided yet (X2).</summary>
    Task<IReadOnlyList<ReviewRun>> ToRepeatAsync(int limit, CancellationToken cancellationToken);

    /// <summary>Waiting runs whose wait is over (W1, W3), tracked for change.</summary>
    Task<IReadOnlyList<ReviewRun>> DueWaitingAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);

    /// <summary>The runs of a pull request that are in progress (waiting, queued or running), tracked for change.</summary>
    Task<IReadOnlyList<ReviewRun>> InProgressAsync(Guid pullRequestId, CancellationToken cancellationToken);
}

/// <summary>The findings (ERD <c>Finding</c>).</summary>
public interface IFindingStore
{
    /// <summary>One finding by id, or null.</summary>
    Task<Finding?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Adds a finding; it is saved by the unit of work.</summary>
    void Add(Finding finding);

    /// <summary>The counts per severity of the findings of each run; a run without findings is absent.</summary>
    Task<IReadOnlyDictionary<Guid, SeverityCounts>> CountsAsync(IReadOnlyCollection<Guid> runIds, CancellationToken cancellationToken);

    /// <summary>The findings of a run in the order of F2 (severity, file, line: their ordinal), filtered (F2).</summary>
    Task<IReadOnlyList<Finding>> ListForRunAsync(Guid runId, bool unresolvedOnly, Severity? severity, CancellationToken cancellationToken);
}

/// <summary>The outcomes (ERD <c>ReviewOutcome</c>).</summary>
public interface IReviewOutcomeStore
{
    /// <summary>The outcome of one head, or null; tracked for change.</summary>
    Task<ReviewOutcome?> GetAsync(Guid pullRequestId, string headCommit, CancellationToken cancellationToken);

    /// <summary>The newest outcome of each of the pull requests (OC3).</summary>
    Task<IReadOnlyList<ReviewOutcome>> NewestAsync(IReadOnlyCollection<Guid> pullRequestIds, CancellationToken cancellationToken);

    /// <summary>Adds the first outcome of a head; it is saved by the unit of work.</summary>
    void Add(ReviewOutcome outcome);
}
