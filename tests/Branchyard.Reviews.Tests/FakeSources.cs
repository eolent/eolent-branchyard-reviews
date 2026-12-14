using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Contracts;

namespace Branchyard.Reviews.Tests;

/// <summary>
/// Branchyard's <c>sources</c> module as the reviews module sees it: the lookups of its published Contracts, answered from a list. The module never sees anything else of <c>sources</c>,
/// so this is all a test needs.
/// </summary>
public sealed class FakeProjectLookup : IProjectLookup
{
    public List<ProjectInfo> Projects { get; } = [];

    public Task<ProjectInfo?> GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Projects.SingleOrDefault(p => p.Id == id));

    public Task<IReadOnlyList<ProjectInfo>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ProjectInfo>>([.. Projects.Where(p => ids.Contains(p.Id))]);

    public Task<IReadOnlyList<ProjectInfo>> SearchAsync(string text, int limit, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ProjectInfo>>([.. Projects.Where(p => p.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).Take(limit)]);

    public Task<ProjectResolution> ResolveByKeyAsync(string hostKey, string repoKey, string? sourceName, CancellationToken cancellationToken)
    {
        var matches = Projects.Where(p => string.Equals(p.HostKey, hostKey, StringComparison.OrdinalIgnoreCase) && string.Equals(p.RepoKey, repoKey, StringComparison.OrdinalIgnoreCase)).ToList();
        return Task.FromResult(matches.Count switch
        {
            0 => new ProjectResolution(ProjectResolutionOutcome.NotFound, null),
            1 => new ProjectResolution(ProjectResolutionOutcome.Found, matches[0]),
            _ => new ProjectResolution(ProjectResolutionOutcome.Ambiguous, null),
        });
    }
}

/// <summary>The pull requests of <c>sources</c>, from a list.</summary>
public sealed class FakePullRequestLookup : IPullRequestLookup
{
    public List<PullRequestInfo> PullRequests { get; } = [];

    public Task<PullRequestInfo?> GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(PullRequests.SingleOrDefault(p => p.Id == id));

    public Task<IReadOnlyList<PullRequestInfo>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<PullRequestInfo>>([.. PullRequests.Where(p => ids.Contains(p.Id))]);

    public Task<IReadOnlyList<PullRequestInfo>> SearchAsync(Guid? projectId, string? state, string? text, int limit, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<PullRequestInfo>>([.. PullRequests.Where(p => (projectId is null || p.ProjectId == projectId) && (state is null || p.State == state)).Take(limit)]);

    /// <summary>Replaces a pull request with a changed copy (a new head, closed, a draft).</summary>
    public void Set(PullRequestInfo pullRequest)
    {
        PullRequests.RemoveAll(p => p.Id == pullRequest.Id);
        PullRequests.Add(pullRequest);
    }
}

/// <summary>The fake answers like the contract says, so the module's later tests can lean on it.</summary>
public sealed class FakeSourcesTests
{
    [Fact]
    public async Task The_published_contract_is_restored_from_nuget_and_the_fake_resolves_by_key()
    {
        var lookup = new FakeProjectLookup();
        var project = new ProjectInfo(Guid.CreateVersion7(), Guid.CreateVersion7(), "bitbucketServer", "shop", "web", "Web shop", "https://code.example.test/scm/shop/web.git", "main", "active");
        lookup.Projects.Add(project);
        Assert.Equal(project, (await lookup.ResolveByKeyAsync("SHOP", "Web", null, CancellationToken.None)).Project);
        Assert.Equal(ProjectResolutionOutcome.NotFound, (await lookup.ResolveByKeyAsync("shop", "api", null, CancellationToken.None)).Outcome);
    }
}
