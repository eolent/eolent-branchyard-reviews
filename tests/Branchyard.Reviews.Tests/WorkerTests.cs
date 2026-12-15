using System;
using System.Collections.Generic;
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
using Branchyard.Reviews.Worker;
using Branchyard.Sources.Contracts;
using Eolent.Kernel.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Branchyard.Reviews.Tests;

/// <summary>A reviewer that works until it is cancelled, as a long review does.</summary>
public sealed class EndlessReviewer : IReviewer
{
    public async Task<ReviewerReply> ReviewAsync(ClaimedRun run, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        throw new InvalidOperationException("Never reached.");
    }
}

/// <summary>A reviewer that fails with a code.</summary>
public sealed class FailingReviewer(string reasonCode) : IReviewer
{
    public Task<ReviewerReply> ReviewAsync(ClaimedRun run, CancellationToken cancellationToken) => throw new ReviewerFailedException(reasonCode, "The test reviewer failed.");
}

/// <summary>
/// Step 5 end to end on PostgreSQL: an event starts a run, the worker claims it, the fake reviewer answers, the API checks the answer and ends the run with its findings, outcome and event, and a
/// sink hears of it (X1, X6, X7, E2); a run told to stop is stopped (R5); a stalled run is failed and asked again once (X2); the internal endpoint takes only the worker process (X4).
/// </summary>
[Collection("postgresql")]
[Trait("Category", "Database")]
public sealed class WorkerTests(PostgreSqlFixture fixture)
{
    private static readonly int[] NotAnObject = [1, 2];

    private const string Key = "a-test-key-of-the-worker-process-0123456789";

    private static readonly ProjectInfo Project = new(Guid.CreateVersion7(), Guid.CreateVersion7(), "gitHub", "github.com", "o/r", "app", "https://example.test/o/r.git", "main", "active");

    private sealed class Setup : IAsyncDisposable
    {
        public required ReviewsApiHost Host { get; init; }

        public required string ConnectionString { get; init; }

        public required RecordingSink Sink { get; init; }

        public required NpgsqlDataSource Database { get; init; }

        public ReviewWorker Worker(IReviewer? reviewer = null, string instance = "worker-1", string key = Key)
        {
            var http = Host.Anonymous();
            return new ReviewWorker(new RunClaims(Database, TimeProvider.System), reviewer ?? new FakeReviewer(), new ApiClient(http, key),
                new WorkerOptions { InstanceId = instance, HeartbeatInterval = TimeSpan.FromMilliseconds(100) }, NullLogger<ReviewWorker>.Instance);
        }

        public PullRequestInfo PullRequest(string head = "aaa111")
        {
            var pullRequest = new PullRequestInfo(Guid.CreateVersion7(), Project.Id, Project.Name, Project.CloneUrl, "gitHub", 7, "A change", "feature", head, "open", false, "main", false);
            Host.PullRequests.Set(pullRequest);
            return pullRequest;
        }

        public Task CreatedAsync(PullRequestInfo p) => Host.DeliverAsync(PullRequestEvents.Created, new PullRequestEventData(p.Id, p.ProjectId, p.Number, p.HeadCommit, p.IsDraft), p.Id.ToString());

        public async ValueTask DisposeAsync()
        {
            await Database.DisposeAsync();
            await Host.DisposeAsync();
        }
    }

    private async Task<Setup> SetupAsync(string name, Action<IServiceCollection>? services = null)
    {
        var connectionString = fixture.ConnectionString(name);
        var sink = new RecordingSink();
        var host = new ReviewsApiHost(connectionString, s =>
        {
            s.AddSingleton<IReviewResultSink>(sink);
            services?.Invoke(s);
        }, new Dictionary<string, string?> { ["Reviews:Worker:Key"] = Key });
        host.Projects.Projects.Add(Project);
        await host.InTenantAsync(async sp => await sp.GetRequiredService<ReviewTargetService>().CreateAsync(new CreateReviewTarget { ProjectId = Project.Id }, CancellationToken.None));
        return new Setup { Host = host, ConnectionString = connectionString, Sink = sink, Database = NpgsqlDataSource.Create(connectionString) };
    }

    [Fact]
    public async Task X7_an_event_starts_a_run_the_worker_completes_it_and_a_sink_hears_of_it()
    {
        await using var setup = await SetupAsync(nameof(X7_an_event_starts_a_run_the_worker_completes_it_and_a_sink_hears_of_it));
        var pullRequest = setup.PullRequest();
        await setup.CreatedAsync(pullRequest);

        Assert.Equal(TurnOutcome.Completed, await setup.Worker().RunOnceAsync(CancellationToken.None));
        Assert.Equal(TurnOutcome.Idle, await setup.Worker().RunOnceAsync(CancellationToken.None));

        var run = Assert.Single(await setup.Host.RunsAsync(pullRequest.Id));
        Assert.Equal(RunStatus.Completed, run.Status);
        Assert.Equal("worker-1", run.ClaimedBy);
        Assert.Equal(FakeReviewer.Model, run.Model);
        Assert.StartsWith("The fake reviewer looked at", run.Summary, StringComparison.Ordinal);

        var review = await setup.Host.InTenantAsync(sp => sp.GetRequiredService<IReviewLookup>().GetForPullRequestAsync(pullRequest.Id, CancellationToken.None));
        Assert.Equal(ReviewOutcomeKind.Findings, review.Outcome!.Outcome);
        Assert.Equal(new ReviewSeverityCounts(0, 1, 0, 0), review.Outcome.Counts);
        var finding = Assert.Single(await setup.Host.InTenantAsync(sp => sp.GetRequiredService<IReviewLookup>().GetFindingsAsync(run.Id, CancellationToken.None)));
        Assert.Equal(("README.md", ReviewSeverity.Warning, 1), (finding.File, finding.Severity, finding.Ordinal));

        // F5, section 7: the event carries counts, never a finding's text.
        var completed = Assert.Single(await setup.Host.EventsAsync(ReviewEventTypes.RunCompleted), e => e.Json.Contains(run.Id.ToString(), StringComparison.Ordinal));
        Assert.Contains("\"completed\"", completed.Json, StringComparison.Ordinal);
        Assert.DoesNotContain(finding.Title, completed.Json, StringComparison.Ordinal);
        Assert.DoesNotContain(finding.Comment, completed.Json, StringComparison.Ordinal);

        // E2: the module's own handler of the event, in the API process, gives the sink the stored run with its findings.
        await setup.Host.DeliverAsync(ReviewEventTypes.RunCompleted, JsonSerializer.Deserialize<JsonElement>(completed.Json).GetProperty("data"), run.Id.ToString());
        var result = setup.Sink.Results.First(r => r.Run.Id == run.Id);
        Assert.Equal(ReviewRunStatus.Completed, result.Run.Status);
        Assert.Single(result.Findings);
    }

    [Fact]
    public async Task X1_two_workers_never_claim_the_same_run()
    {
        await using var setup = await SetupAsync(nameof(X1_two_workers_never_claim_the_same_run));
        var first = setup.PullRequest();
        var second = setup.PullRequest();
        await setup.CreatedAsync(first);
        await setup.CreatedAsync(second);
        var claims = new RunClaims(setup.Database, TimeProvider.System);
        var claimed = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Task.Run(() => claims.ClaimAsync("worker-" + i, CancellationToken.None))));
        var taken = claimed.Where(static c => c is not null).Select(static c => c!.Id).ToList();
        Assert.Equal(2, taken.Count);
        Assert.Equal(2, taken.Distinct().Count());
        Assert.Equal(ConformanceFixture.TenantA, claimed.First(static c => c is not null)!.TenantId);
    }

    [Fact]
    public async Task X6_findings_that_fail_the_checks_are_dropped_and_counted_and_the_limit_cuts_the_rest()
    {
        await using var setup = await SetupAsync(nameof(X6_findings_that_fail_the_checks_are_dropped_and_counted_and_the_limit_cuts_the_rest), static s =>
            s.AddScoped<IReviewsConfiguration>(static _ => new FixedConfiguration(TimeSpan.FromMinutes(15), 2, 0.8m)));
        var pullRequest = setup.PullRequest();
        await setup.CreatedAsync(pullRequest);
        var reviewer = new FakeReviewer(static _ => new ReviewerReply(JsonSerializer.SerializeToElement(new
        {
            summary = "s",
            findings = new object[]
            {
                new { file = "a.cs", severity = "info", title = "i", comment = "c" },
                new { file = "b.cs", severity = "critical", title = "k", comment = "c" },
                new { file = "c.cs", severity = "warning", title = "w", comment = "c" },
                new { file = "d.cs", severity = "blocker", title = "x", comment = "c" },
                new { severity = "warning", title = "no file", comment = "c" },
            },
        }), null));
        Assert.Equal(TurnOutcome.Completed, await setup.Worker(reviewer).RunOnceAsync(CancellationToken.None));
        var run = Assert.Single(await setup.Host.RunsAsync(pullRequest.Id));
        Assert.Equal((RunStatus.Completed, 2, 1), (run.Status, run.FindingsDropped, run.FindingsOverLimit));
        var findings = await setup.Host.InTenantAsync(sp => sp.GetRequiredService<IReviewLookup>().GetFindingsAsync(run.Id, CancellationToken.None));
        Assert.Equal(["b.cs", "c.cs"], findings.Select(static f => f.File));
    }

    [Fact]
    public async Task X8_the_run_records_the_version_of_the_reviewers_prompt()
    {
        await using var setup = await SetupAsync(nameof(X8_the_run_records_the_version_of_the_reviewers_prompt));
        var pullRequest = setup.PullRequest();
        await setup.CreatedAsync(pullRequest);
        var reviewer = new FakeReviewer(static _ => new ReviewerReply(JsonSerializer.SerializeToElement(new { summary = "s", findings = Array.Empty<object>() }),
            new Usage("m-1", 10, 20, null, ReviewPrompt.Version)));

        Assert.Equal(TurnOutcome.Completed, await setup.Worker(reviewer).RunOnceAsync(CancellationToken.None));

        var run = Assert.Single(await setup.Host.RunsAsync(pullRequest.Id));
        Assert.Equal(("m-1", "reviews-prompt/3"), (run.Model, run.PromptVersion));
    }

    [Fact]
    public async Task X6_an_answer_that_cannot_be_read_fails_the_run_and_a_failure_of_the_reviewer_is_reported()
    {
        await using var setup = await SetupAsync(nameof(X6_an_answer_that_cannot_be_read_fails_the_run_and_a_failure_of_the_reviewer_is_reported));
        var unreadable = setup.PullRequest();
        await setup.CreatedAsync(unreadable);
        var reviewer = new FakeReviewer(static _ => new ReviewerReply(JsonSerializer.SerializeToElement(NotAnObject), null));
        Assert.Equal(TurnOutcome.Completed, await setup.Worker(reviewer).RunOnceAsync(CancellationToken.None));
        Assert.Equal((RunStatus.Failed, ReasonCodes.InvalidAnswer), Pair(Assert.Single(await setup.Host.RunsAsync(unreadable.Id))));

        var limited = setup.PullRequest();
        await setup.CreatedAsync(limited);
        Assert.Equal(TurnOutcome.Failed, await setup.Worker(new FailingReviewer(ReasonCodes.RateLimited)).RunOnceAsync(CancellationToken.None));
        Assert.Equal((RunStatus.Failed, ReasonCodes.RateLimited), Pair(Assert.Single(await setup.Host.RunsAsync(limited.Id))));
    }

    [Fact]
    public async Task R5_a_running_run_told_to_stop_by_a_newer_head_is_stopped_by_its_worker_and_superseded()
    {
        await using var setup = await SetupAsync(nameof(R5_a_running_run_told_to_stop_by_a_newer_head_is_stopped_by_its_worker_and_superseded));
        var pullRequest = setup.PullRequest("aaa111");
        await setup.CreatedAsync(pullRequest);
        var turn = Task.Run(() => setup.Worker(new EndlessReviewer()).RunOnceAsync(CancellationToken.None));
        await WaitUntilAsync(async () => (await setup.Host.RunsAsync(pullRequest.Id)).Single().Status == RunStatus.Running);

        var moved = pullRequest with { HeadCommit = "bbb222" };
        setup.Host.PullRequests.Set(moved);
        await setup.Host.DeliverAsync(PullRequestEvents.Updated, new PullRequestEventData(moved.Id, moved.ProjectId, moved.Number, "bbb222", false), moved.Id.ToString());

        Assert.Equal(TurnOutcome.Stopped, await turn.WaitAsync(TimeSpan.FromSeconds(30)));
        var runs = await setup.Host.RunsAsync(pullRequest.Id);
        Assert.Equal((RunStatus.Superseded, ReasonCodes.NewerHead), Pair(runs[0]));
        Assert.Equal(RunStatus.Queued, runs[1].Status);
    }

    [Fact]
    public async Task X2_a_stalled_run_is_failed_and_asked_again_once_and_its_worker_learns_it_lost_the_run()
    {
        await using var setup = await SetupAsync(nameof(X2_a_stalled_run_is_failed_and_asked_again_once_and_its_worker_learns_it_lost_the_run));
        var pullRequest = setup.PullRequest();
        await setup.CreatedAsync(pullRequest);
        var claims = new RunClaims(setup.Database, TimeProvider.System);
        var claimed = await claims.ClaimAsync("lost-worker", CancellationToken.None);
        await using (var age = setup.Database.CreateCommand("update reviews_runs set \"HeartbeatAt\" = now() - interval '1 hour' where \"Id\" = @id"))
        {
            age.Parameters.AddWithValue("id", claimed!.Id);
            await age.ExecuteNonQueryAsync();
        }

        var first = await setup.Host.InTenantAsync(sp => sp.GetRequiredService<Reaper>().RunAsync(CancellationToken.None));
        Assert.Equal((1, 1), first);
        var second = await setup.Host.InTenantAsync(sp => sp.GetRequiredService<Reaper>().RunAsync(CancellationToken.None));
        Assert.Equal((0, 0), second);

        var runs = await setup.Host.RunsAsync(pullRequest.Id);
        Assert.Equal(2, runs.Count);
        Assert.Equal((RunStatus.Failed, ReasonCodes.Stalled), Pair(runs[0]));
        Assert.True(runs[0].RepeatDecided);
        Assert.Equal((RunStatus.Queued, 2, runs[0].Id), (runs[1].Status, runs[1].Attempt, runs[1].RepeatOfRunId));
        Assert.Null(await claims.HeartbeatAsync(claimed.Id, "lost-worker", CancellationToken.None));
    }

    [Fact]
    public async Task X2_no_repeat_while_a_run_of_the_pull_request_is_in_progress_and_none_for_a_final_failure()
    {
        await using var setup = await SetupAsync(nameof(X2_no_repeat_while_a_run_of_the_pull_request_is_in_progress_and_none_for_a_final_failure));
        var pullRequest = setup.PullRequest();
        await setup.CreatedAsync(pullRequest);
        Assert.Equal(TurnOutcome.Failed, await setup.Worker(new FailingReviewer(ReasonCodes.EndpointUnreachable)).RunOnceAsync(CancellationToken.None));
        var asked = await setup.Host.Client(ReviewsApiHost.Admin).SendAsync(Ask(pullRequest.Id));
        Assert.Equal(HttpStatusCode.Created, asked.StatusCode);

        await setup.Host.InTenantAsync(sp => sp.GetRequiredService<Reaper>().RunAsync(CancellationToken.None));
        var runs = await setup.Host.RunsAsync(pullRequest.Id);
        Assert.Equal(2, runs.Count);
        Assert.True(runs[0].RepeatDecided);

        var final = setup.PullRequest();
        await setup.CreatedAsync(final);
        await setup.Worker(new FailingReviewer(ReasonCodes.CloneFailed)).RunOnceAsync(CancellationToken.None);
        await setup.Worker(new FailingReviewer(ReasonCodes.CloneFailed)).RunOnceAsync(CancellationToken.None);
        await setup.Host.InTenantAsync(sp => sp.GetRequiredService<Reaper>().RunAsync(CancellationToken.None));
        Assert.Single(await setup.Host.RunsAsync(final.Id));
    }

    [Fact]
    public async Task X2_no_repeat_of_a_head_that_is_no_longer_the_pull_requests_head()
    {
        await using var setup = await SetupAsync(nameof(X2_no_repeat_of_a_head_that_is_no_longer_the_pull_requests_head));
        var pullRequest = setup.PullRequest("aaa111");
        await setup.CreatedAsync(pullRequest);
        Assert.Equal(TurnOutcome.Failed, await setup.Worker(new FailingReviewer(ReasonCodes.RateLimited)).RunOnceAsync(CancellationToken.None));

        // The pull request moves on, and the run of its new head finishes before the reaper's pass.
        var moved = pullRequest with { HeadCommit = "bbb222" };
        setup.Host.PullRequests.Set(moved);
        await setup.Host.DeliverAsync(PullRequestEvents.Updated, new PullRequestEventData(moved.Id, moved.ProjectId, moved.Number, "bbb222", false), moved.Id.ToString());
        Assert.Equal(TurnOutcome.Completed, await setup.Worker().RunOnceAsync(CancellationToken.None));

        await setup.Host.InTenantAsync(sp => sp.GetRequiredService<Reaper>().RunAsync(CancellationToken.None));
        var runs = await setup.Host.RunsAsync(pullRequest.Id);
        Assert.Equal(2, runs.Count);
        Assert.Equal((RunStatus.Failed, ReasonCodes.RateLimited), Pair(runs[0]));
        Assert.True(runs[0].RepeatDecided);
        Assert.Equal(("bbb222", RunStatus.Completed), (runs[1].HeadCommit, runs[1].Status));
    }

    [Fact]
    public async Task X7_a_failure_code_the_api_does_not_take_is_reported_as_reviewerError()
    {
        await using var setup = await SetupAsync(nameof(X7_a_failure_code_the_api_does_not_take_is_reported_as_reviewerError));
        var pullRequest = setup.PullRequest();
        await setup.CreatedAsync(pullRequest);
        Assert.Equal(TurnOutcome.Failed, await setup.Worker(new FailingReviewer(ReasonCodes.Stalled)).RunOnceAsync(CancellationToken.None));
        Assert.Equal((RunStatus.Failed, ReasonCodes.ReviewerError), Pair(Assert.Single(await setup.Host.RunsAsync(pullRequest.Id))));
    }

    [Fact]
    public void X7_the_worker_knows_exactly_the_failure_codes_the_api_takes()
    {
        var codes = typeof(ReasonCodes).GetFields().Where(static f => f.IsLiteral).Select(static f => (string)f.GetRawConstantValue()!);
        Assert.All(codes, code => Assert.Equal(ReasonCodes.IsWorkerFailure(code), WorkerFailureCodes.Reportable(code) == code));
    }

    [Fact]
    public async Task X2_a_run_the_reaper_cannot_handle_does_not_stop_the_pass()
    {
        var poisoned = new PoisonedRuns();
        await using var setup = await SetupAsync(nameof(X2_a_run_the_reaper_cannot_handle_does_not_stop_the_pass), s =>
            s.AddScoped(sp => PoisonedRuns.Wrap(ActivatorUtilities.CreateInstance<Branchyard.Reviews.Infrastructure.EfReviewRunStore>(sp), poisoned)));
        var first = setup.PullRequest();
        var second = setup.PullRequest();
        await setup.CreatedAsync(first);
        await setup.CreatedAsync(second);
        var claims = new RunClaims(setup.Database, TimeProvider.System);
        var a = await claims.ClaimAsync("lost-worker", CancellationToken.None);
        var b = await claims.ClaimAsync("lost-worker", CancellationToken.None);
        await using (var age = setup.Database.CreateCommand("update reviews_runs set \"HeartbeatAt\" = now() - interval '1 hour' where \"Status\" = 'running'"))
        {
            await age.ExecuteNonQueryAsync();
        }

        poisoned.Id = a!.Id;
        var pass = await setup.Host.InTenantAsync(sp => sp.GetRequiredService<Reaper>().RunAsync(CancellationToken.None));
        Assert.Equal((1, 1), pass);
        var all = (await setup.Host.RunsAsync(first.Id)).Concat(await setup.Host.RunsAsync(second.Id)).ToList();
        Assert.Equal(RunStatus.Running, all.Single(r => r.Id == a.Id).Status);
        Assert.Equal((RunStatus.Failed, ReasonCodes.Stalled), Pair(all.Single(r => r.Id == b!.Id)));
        Assert.Single(all, r => r.RepeatOfRunId == b!.Id);
    }

    [Fact]
    public async Task X4_X7_the_endpoint_takes_only_the_worker_process_and_only_for_its_own_running_run()
    {
        await using var setup = await SetupAsync(nameof(X4_X7_the_endpoint_takes_only_the_worker_process_and_only_for_its_own_running_run));
        var pullRequest = setup.PullRequest();
        await setup.CreatedAsync(pullRequest);
        var claimed = await new RunClaims(setup.Database, TimeProvider.System).ClaimAsync("worker-1", CancellationToken.None);
        var http = setup.Host.Anonymous();
        var body = new { tenantId = ConformanceFixture.TenantA, worker = "worker-1", reasonCode = ReasonCodes.ReviewerError };

        async Task<HttpStatusCode> SendAsync(string? key, object content, string what = "failure")
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/internal/reviews/runs/{claimed!.Id}/{what}", UriKind.Relative)) { Content = JsonContent.Create(content) };
            if (key is not null)
            {
                request.Headers.Add(ApiClient.KeyHeader, key);
            }

            return (await http.SendAsync(request)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(null, body));
        Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(Key + "x", body));
        Assert.Equal(HttpStatusCode.Conflict, await SendAsync(Key, body with { worker = "worker-2" }));
        Assert.Equal(HttpStatusCode.Conflict, await SendAsync(Key, body with { tenantId = Guid.CreateVersion7() }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await SendAsync(Key, body with { reasonCode = ReasonCodes.Stalled }));
        Assert.Equal(RunStatus.Running, Assert.Single(await setup.Host.RunsAsync(pullRequest.Id)).Status);

        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(Key, body));
        Assert.Equal(HttpStatusCode.Conflict, await SendAsync(Key, body));
        Assert.Equal((RunStatus.Failed, ReasonCodes.ReviewerError), Pair(Assert.Single(await setup.Host.RunsAsync(pullRequest.Id))));
    }

    [Fact]
    public async Task X4_without_a_configured_key_the_endpoint_does_not_exist()
    {
        await using var host = new ReviewsApiHost();
        var response = await host.Anonymous().PostAsJsonAsync(new Uri($"/internal/reviews/runs/{Guid.CreateVersion7()}/stopped", UriKind.Relative), new { });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static (RunStatus, string?) Pair(ReviewRun run) => (run.Status, run.ReasonCode);

    private static HttpRequestMessage Ask(Guid pullRequestId)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/review-runs", UriKind.Relative)) { Content = JsonContent.Create(new { pullRequestId }) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return request;
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 300; i++)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("The condition did not hold within 15 seconds.");
    }

    private sealed class FixedConfiguration(TimeSpan timeout, int maxFindings, decimal minConfidence) : IReviewsConfiguration
    {
        public Task<TimeSpan> GetRunTimeoutAsync(CancellationToken cancellationToken) => Task.FromResult(timeout);

        public Task<int> GetMaxFindingsAsync(CancellationToken cancellationToken) => Task.FromResult(maxFindings);

        public Task<decimal> GetMinConfidenceAsync(CancellationToken cancellationToken) => Task.FromResult(minConfidence);
    }

    /// <summary>A store whose <c>GetAsync</c> of one run fails, as a conflict or a dropped connection would.</summary>
    public class PoisonedRuns : System.Reflection.DispatchProxy
    {
        private IReviewRunStore _inner = null!;
        private PoisonedRuns _state = null!;

        public Guid Id { get; set; }

        public static IReviewRunStore Wrap(IReviewRunStore inner, PoisonedRuns state)
        {
            var proxy = Create<IReviewRunStore, PoisonedRuns>();
            var self = (PoisonedRuns)(object)proxy;
            self._inner = inner;
            self._state = state;
            return proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name == nameof(IReviewRunStore.GetAsync) && args is [Guid id, ..] && id == _state.Id)
            {
                throw new InvalidOperationException("The test store fails on this run.");
            }

            try
            {
                return targetMethod.Invoke(_inner, args);
            }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException);
                throw;
            }
        }
    }
}
