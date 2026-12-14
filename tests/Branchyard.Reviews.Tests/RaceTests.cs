using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Application;
using Branchyard.Reviews.Contracts;
using Branchyard.Reviews.Domain;
using Branchyard.Sources.Contracts;
using Eolent.Kernel.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Branchyard.Reviews.Tests;

/// <summary>A start rule that holds the first two decisions until both have read (ERD section 4, step 1), so that both pass the rules and race on the insert.</summary>
public sealed class Gate : IReviewStartRule
{
    private readonly TaskCompletionSource _both = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _arrived;

    public string ModuleName => "test";

    public async ValueTask<ReviewStartVerdict> DecideAsync(ReviewStartContext context, CancellationToken cancellationToken)
    {
        var arrived = Interlocked.Increment(ref _arrived);
        if (arrived == 2)
        {
            _both.SetResult();
        }

        if (arrived <= 2)
        {
            await _both.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        }

        return ReviewStartVerdict.Allow;
    }
}

/// <summary>R4 on PostgreSQL: two decisions for one pull request at the same moment cannot both start a run, and the loser decides again from what the winner wrote.</summary>
[Collection("postgresql")]
[Trait("Category", "Database")]
public sealed class RaceTests(PostgreSqlFixture fixture)
{
    private static readonly ProjectInfo Project = new(Guid.CreateVersion7(), Guid.CreateVersion7(), "gitHub", "github.com", "o/r", "app", "https://example.test/o/r.git", "main", "active");

    private async Task<ReviewsApiHost> HostAsync(string name)
    {
        var host = new ReviewsApiHost(fixture.ConnectionString(name), static s => s.AddSingleton<IReviewStartRule, Gate>());
        host.Projects.Projects.Add(Project);
        await host.InTenantAsync(async sp => await sp.GetRequiredService<ReviewTargetService>().CreateAsync(new CreateReviewTarget { ProjectId = Project.Id }, CancellationToken.None));
        return host;
    }

    private static PullRequestInfo PullRequest(ReviewsApiHost host)
    {
        var pullRequest = new PullRequestInfo(Guid.CreateVersion7(), Project.Id, Project.Name, Project.CloneUrl, "gitHub", 7, "A change", "feature", "aaa111", "open", false, "main", false);
        host.PullRequests.Set(pullRequest);
        return pullRequest;
    }

    [Fact]
    public async Task R4_two_automatic_requests_at_once_start_one_run_and_the_loser_drops_its_request()
    {
        await using var host = await HostAsync(nameof(R4_two_automatic_requests_at_once_start_one_run_and_the_loser_drops_its_request));
        var pullRequest = PullRequest(host);
        var request = new RunRequest(pullRequest.Id, pullRequest.HeadCommit, RunTrigger.Automatic, RunTriggerSource.Event, null);

        async Task<bool> DecideAndSaveAsync() => await host.InTenantAsync(async sp =>
        {
            var start = await sp.GetRequiredService<RunStarter>().StartAsync(request, CancellationToken.None);
            Assert.NotNull(start.Run);
            try
            {
                await sp.GetRequiredService<IUnitOfWork>().CommitAsync(CancellationToken.None);
                return true;
            }
            catch (UniqueViolationException e) when (e.ConstraintName == RunIndexes.InProgress)
            {
                return false;
            }
        });

        var saved = await Task.WhenAll(Task.Run(DecideAndSaveAsync), Task.Run(DecideAndSaveAsync));
        Assert.Equal(1, saved.Count(static s => s));

        // The loser decides again from step 1 and sees the winner's run: the same head is not reviewed twice, and the refusal is not stored.
        var again = await host.InTenantAsync(sp => sp.GetRequiredService<RunStarter>().StartAsync(request, CancellationToken.None));
        Assert.Equal(StartAction.Drop, again.Decision!.Action);
        Assert.Null(again.Run);
        var run = Assert.Single(await host.RunsAsync(pullRequest.Id));
        Assert.Equal(RunStatus.Queued, run.Status);
    }

    [Fact]
    public async Task R4_two_manual_requests_at_once_start_one_run_and_the_other_is_refused_as_in_progress()
    {
        await using var host = await HostAsync(nameof(R4_two_manual_requests_at_once_start_one_run_and_the_other_is_refused_as_in_progress));
        var pullRequest = PullRequest(host);
        var client = host.Client(ReviewsApiHost.Admin);

        async Task<HttpResponseMessage> AskAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/review-runs", UriKind.Relative)) { Content = JsonContent.Create(new { pullRequestId = pullRequest.Id }) };
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            return await client.SendAsync(request);
        }

        var responses = await Task.WhenAll(Task.Run(AskAsync), Task.Run(AskAsync));
        Assert.Single(responses, static r => r.StatusCode == HttpStatusCode.Created);
        var refused = Assert.Single(responses, static r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("Reviews.Runs.RunInProgress", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Single(await host.RunsAsync(pullRequest.Id));
    }
}
