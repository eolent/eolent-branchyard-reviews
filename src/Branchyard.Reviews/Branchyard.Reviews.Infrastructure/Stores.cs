using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Application;
using Branchyard.Reviews.Domain;
using Eolent.Kernel.Data;
using Microsoft.EntityFrameworkCore;

namespace Branchyard.Reviews.Infrastructure;

/// <summary>The targets in the application's context (its tenant filter applies).</summary>
public sealed class EfReviewTargetStore(EolentDbContext context) : IReviewTargetStore
{
    /// <inheritdoc />
    public Task<ReviewTarget?> GetAsync(Guid id, CancellationToken cancellationToken) => context.Set<ReviewTarget>().SingleOrDefaultAsync(e => e.Id == id, cancellationToken);

    /// <inheritdoc />
    public Task<ReviewTarget?> GetByProjectAsync(Guid projectId, CancellationToken cancellationToken)
        => context.Set<ReviewTarget>().SingleOrDefaultAsync(e => e.ProjectId == projectId, cancellationToken);

    /// <inheritdoc />
    public async Task<Page<ReviewTarget>> ListAsync(int limit, PagePosition? after, CancellationToken cancellationToken)
    {
        IQueryable<ReviewTarget> items = context.Set<ReviewTarget>().AsNoTracking();
        if (after is not null)
        {
            var (at, id) = (after.CreatedAt, after.Id);
            items = items.Where(e => e.CreatedAt < at || (e.CreatedAt == at && e.Id.CompareTo(id) < 0));
        }

        var rows = await items.OrderByDescending(static e => e.CreatedAt).ThenByDescending(static e => e.Id).Take(limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new Page<ReviewTarget>([.. rows.Take(limit)], rows.Count > limit);
    }

    /// <inheritdoc />
    public void Add(ReviewTarget target) => context.Set<ReviewTarget>().Add(target);
}

/// <summary>The runs in the application's context.</summary>
public sealed class EfReviewRunStore(EolentDbContext context) : IReviewRunStore
{
    private static readonly RunStatus[] InProgress = [RunStatus.WaitingForChecks, RunStatus.Queued, RunStatus.Running];

    /// <inheritdoc />
    public Task<ReviewRun?> GetAsync(Guid id, CancellationToken cancellationToken) => context.Set<ReviewRun>().SingleOrDefaultAsync(e => e.Id == id, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviewRun>> ForDecisionAsync(Guid pullRequestId, string headCommit, CancellationToken cancellationToken)
        => await context.Set<ReviewRun>()
            .Where(e => e.PullRequestId == pullRequestId && (e.HeadCommit == headCommit || InProgress.Contains(e.Status)))
            .OrderBy(static e => e.CreatedAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviewRun>> ListForPullRequestAsync(Guid pullRequestId, int limit, CancellationToken cancellationToken)
        => await context.Set<ReviewRun>().AsNoTracking()
            .Where(e => e.PullRequestId == pullRequestId)
            .OrderByDescending(static e => e.CreatedAt).ThenByDescending(static e => e.Id)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public void Add(ReviewRun run) => context.Set<ReviewRun>().Add(run);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviewRun>> ListForHeadAsync(Guid pullRequestId, string headCommit, CancellationToken cancellationToken)
        => await context.Set<ReviewRun>().AsNoTracking()
            .Where(e => e.PullRequestId == pullRequestId && e.HeadCommit == headCommit)
            .OrderByDescending(static e => e.CreatedAt).ThenByDescending(static e => e.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlySet<Guid>> WithActiveRunAsync(IReadOnlyCollection<Guid> pullRequestIds, CancellationToken cancellationToken)
    {
        var ids = pullRequestIds.ToList();
        var found = await context.Set<ReviewRun>().AsNoTracking()
            .Where(e => ids.Contains(e.PullRequestId) && InProgress.Contains(e.Status) && !e.StopRequested)
            .Select(static e => e.PullRequestId).Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return found.ToHashSet();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviewRun>> StalledAsync(DateTimeOffset before, int limit, CancellationToken cancellationToken)
        => await context.Set<ReviewRun>()
            .Where(e => e.Status == RunStatus.Running && e.HeartbeatAt < before)
            .OrderBy(static e => e.HeartbeatAt).Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviewRun>> ToRepeatAsync(int limit, CancellationToken cancellationToken)
        => await context.Set<ReviewRun>()
            .Where(static e => e.Status == RunStatus.Failed && e.Attempt == 1 && !e.RepeatDecided
                && (e.ReasonCode == ReasonCodes.Stalled || e.ReasonCode == ReasonCodes.EndpointUnreachable || e.ReasonCode == ReasonCodes.RateLimited))
            .OrderBy(static e => e.FinishedAt).Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviewRun>> DueWaitingAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken)
        => await context.Set<ReviewRun>()
            .Where(e => e.Status == RunStatus.WaitingForChecks && !e.StopRequested && e.WaitUntil <= now)
            .OrderBy(static e => e.WaitUntil).Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviewRun>> InProgressAsync(Guid pullRequestId, CancellationToken cancellationToken)
        => await context.Set<ReviewRun>()
            .Where(e => e.PullRequestId == pullRequestId && InProgress.Contains(e.Status))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
}

/// <summary>The findings in the application's context.</summary>
public sealed class EfFindingStore(EolentDbContext context) : IFindingStore
{
    /// <inheritdoc />
    public Task<Finding?> GetAsync(Guid id, CancellationToken cancellationToken) => context.Set<Finding>().SingleOrDefaultAsync(e => e.Id == id, cancellationToken);

    /// <inheritdoc />
    public void Add(Finding finding) => context.Set<Finding>().Add(finding);

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Guid, SeverityCounts>> CountsAsync(IReadOnlyCollection<Guid> runIds, CancellationToken cancellationToken)
    {
        var ids = runIds.ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, SeverityCounts>();
        }

        var rows = await context.Set<Finding>().AsNoTracking()
            .Where(e => ids.Contains(e.RunId))
            .GroupBy(static e => new { e.RunId, e.Severity })
            .Select(static g => new { g.Key.RunId, g.Key.Severity, Count = g.Count() })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.GroupBy(static r => r.RunId).ToDictionary(static g => g.Key, static g => new SeverityCounts(
            g.Where(static r => r.Severity == Severity.Critical).Sum(static r => r.Count),
            g.Where(static r => r.Severity == Severity.Warning).Sum(static r => r.Count),
            g.Where(static r => r.Severity == Severity.Info).Sum(static r => r.Count),
            g.Where(static r => r.Severity == Severity.Nitpick).Sum(static r => r.Count)));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Finding>> ListForRunAsync(Guid runId, bool unresolvedOnly, Severity? severity, CancellationToken cancellationToken)
    {
        var items = context.Set<Finding>().AsNoTracking().Where(e => e.RunId == runId);
        if (unresolvedOnly)
        {
            items = items.Where(static e => !e.IsResolved);
        }

        if (severity is { } wanted)
        {
            items = items.Where(e => e.Severity == wanted);
        }

        return await items.OrderBy(static e => e.Ordinal).ToListAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The outcomes in the application's context.</summary>
public sealed class EfReviewOutcomeStore(EolentDbContext context) : IReviewOutcomeStore
{
    /// <inheritdoc />
    public Task<ReviewOutcome?> GetAsync(Guid pullRequestId, string headCommit, CancellationToken cancellationToken)
        => context.Set<ReviewOutcome>().SingleOrDefaultAsync(e => e.PullRequestId == pullRequestId && e.HeadCommit == headCommit, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviewOutcome>> NewestAsync(IReadOnlyCollection<Guid> pullRequestIds, CancellationToken cancellationToken)
    {
        var ids = pullRequestIds.ToList();
        var rows = await context.Set<ReviewOutcome>().AsNoTracking()
            .Where(e => ids.Contains(e.PullRequestId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        // At most a few heads per pull request have an outcome, so the newest is picked here rather than with a window function.
        return [.. rows.GroupBy(static o => o.PullRequestId).Select(static g => g.OrderByDescending(static o => o.UpdatedAt).ThenByDescending(static o => o.Id).First())];
    }

    /// <inheritdoc />
    public void Add(ReviewOutcome outcome) => context.Set<ReviewOutcome>().Add(outcome);
}
