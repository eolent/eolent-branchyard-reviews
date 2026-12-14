using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Contracts;
using Branchyard.Sources.Contracts;

namespace Branchyard.Reviews.Application;

/// <summary>The module's answer to <see cref="IReviewLookup"/> (K1, K2): read only, within the tenant of the caller.</summary>
public sealed class ReviewLookup : IReviewLookup
{
    /// <summary>The most pull requests one call of <see cref="GetManyAsync"/> answers.</summary>
    public const int MaxPullRequests = 500;

    private readonly IReviewRunStore _runs;
    private readonly IFindingStore _findings;
    private readonly IReviewOutcomeStore _outcomes;
    private readonly IPullRequestLookup _pullRequests;

    /// <summary>Creates the lookup.</summary>
    public ReviewLookup(IReviewRunStore runs, IFindingStore findings, IReviewOutcomeStore outcomes, IPullRequestLookup pullRequests)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(outcomes);
        ArgumentNullException.ThrowIfNull(pullRequests);
        _runs = runs;
        _findings = findings;
        _outcomes = outcomes;
        _pullRequests = pullRequests;
    }

    /// <inheritdoc />
    public async Task<ReviewRunInfo?> GetRunAsync(Guid runId, CancellationToken cancellationToken)
    {
        var run = await _runs.GetAsync(runId, cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            return null;
        }

        var counts = await _findings.CountsAsync([run.Id], cancellationToken).ConfigureAwait(false);
        return ReviewMapping.Info(run, counts.GetValueOrDefault(run.Id));
    }

    /// <inheritdoc />
    public async Task<PullRequestReview> GetForPullRequestAsync(Guid pullRequestId, CancellationToken cancellationToken)
    {
        var head = (await _pullRequests.GetAsync(pullRequestId, cancellationToken).ConfigureAwait(false))?.HeadCommit;
        if (head is null)
        {
            return new PullRequestReview(pullRequestId, null, null, []);
        }

        var runs = await _runs.ListForHeadAsync(pullRequestId, head, cancellationToken).ConfigureAwait(false);
        var counts = await _findings.CountsAsync([.. runs.Select(static r => r.Id)], cancellationToken).ConfigureAwait(false);
        var outcome = await _outcomes.GetAsync(pullRequestId, head, cancellationToken).ConfigureAwait(false);
        return new PullRequestReview(pullRequestId, head, outcome is null ? null : ReviewMapping.Info(outcome), [.. runs.Select(r => ReviewMapping.Info(r, counts.GetValueOrDefault(r.Id)))]);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PullRequestReviewState>> GetManyAsync(IReadOnlyCollection<Guid> pullRequestIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pullRequestIds);
        if (pullRequestIds.Count > MaxPullRequests)
        {
            throw new ArgumentOutOfRangeException(nameof(pullRequestIds), $"At most {MaxPullRequests} pull requests at once.");
        }

        var ids = pullRequestIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var outcomes = (await _outcomes.NewestAsync(ids, cancellationToken).ConfigureAwait(false)).ToDictionary(static o => o.PullRequestId);
        var active = await _runs.WithActiveRunAsync(ids, cancellationToken).ConfigureAwait(false);
        return [.. ids.Where(id => outcomes.ContainsKey(id) || active.Contains(id))
            .Select(id => new PullRequestReviewState(id, outcomes.TryGetValue(id, out var o) ? ReviewMapping.Info(o) : null, active.Contains(id)))];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviewFindingInfo>> GetFindingsAsync(Guid runId, CancellationToken cancellationToken)
        => [.. (await _findings.ListForRunAsync(runId, unresolvedOnly: false, severity: null, cancellationToken).ConfigureAwait(false)).Select(ReviewMapping.Info)];
}
