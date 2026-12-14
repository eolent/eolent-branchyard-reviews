using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Application;
using Branchyard.Reviews.Contracts;
using Branchyard.Reviews.Domain;
using Branchyard.Sources.Contracts;
using Eolent.Kernel.Data;
using Eolent.Kernel.Events;
using Eolent.Kernel.Outbox;
using Eolent.Kernel.Tenants;
using Eolent.Kernel.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Branchyard.Reviews.Tests;

/// <summary>A result sink that remembers what it was given.</summary>
public sealed class RecordingSink : IReviewResultSink
{
    public ConcurrentQueue<ReviewResult> Results { get; } = new();

    public string Name => "recording";

    public Task OnRunFinishedAsync(ReviewResult result, CancellationToken cancellationToken)
    {
        Results.Enqueue(result);
        return Task.CompletedTask;
    }
}

/// <summary>Delivers events to the module's handlers as the platform does: each delivery in a scope of its own, in the event's tenant.</summary>
public static class Deliveries
{
    public static async Task DeliverAsync(this ReviewsApiHost host, string type, object data, string subject)
    {
        using (AmbientTenantContext.Use(ConformanceFixture.TenantA))
        {
            using var scope = host.Services.CreateScope();
            var envelope = scope.ServiceProvider.GetRequiredService<EventEnvelopeFactory>().Create(type, JsonSerializer.SerializeToElement(data, JsonSerializerOptions.Web), subject);
            foreach (var subscriber in scope.ServiceProvider.GetServices<IEventSubscriber>().Where(s => s.EventTypes.Contains(type)))
            {
                await subscriber.HandleAsync(envelope, CancellationToken.None);
            }
        }
    }

    public static async Task<T> InTenantAsync<T>(this ReviewsApiHost host, Func<IServiceProvider, Task<T>> work)
    {
        using (AmbientTenantContext.Use(ConformanceFixture.TenantA))
        {
            using var scope = host.Services.CreateScope();
            return await work(scope.ServiceProvider);
        }
    }

    public static Task<List<ReviewRun>> RunsAsync(this ReviewsApiHost host, Guid pullRequestId)
        => host.InTenantAsync(sp => sp.GetRequiredService<EolentDbContext>().Set<ReviewRun>().AsNoTracking().Where(r => r.PullRequestId == pullRequestId).OrderBy(r => r.CreatedAt).ToListAsync());

    public static Task<List<OutboxRow>> EventsAsync(this ReviewsApiHost host, string type)
        => host.InTenantAsync(sp => sp.GetRequiredService<EolentDbContext>().Set<OutboxRow>().AsNoTracking().Where(r => r.Type == type).ToListAsync());
}

/// <summary>The handlers of the <c>sources</c> events (R1, R5, R6, R3 rule 5), the module's own events (section 7) and the result sinks (E2).</summary>
public sealed class EventTests : IAsyncDisposable
{
    private readonly RecordingSink _sink = new();
    private readonly ReviewsApiHost _host;
    private readonly ProjectInfo _project = new(Guid.CreateVersion7(), Guid.CreateVersion7(), "gitHub", "github.com", "o/r", "app", "https://example.test/o/r.git", "main", "active");

    public EventTests()
    {
        _host = new ReviewsApiHost(services: s => s.AddSingleton<IReviewResultSink>(_sink));
        _host.Projects.Projects.Add(_project);
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private async Task TargetAsync(bool forks = false, bool enabled = true) => await _host.InTenantAsync(async sp =>
        await sp.GetRequiredService<ReviewTargetService>().CreateAsync(new CreateReviewTarget { ProjectId = _project.Id, ReviewForksAutomatically = forks, IsEnabled = enabled }, CancellationToken.None));

    private PullRequestInfo PullRequest(string head = "aaa111", bool fork = false, bool? draft = false, string state = "open")
    {
        var pullRequest = new PullRequestInfo(Guid.CreateVersion7(), _project.Id, _project.Name, _project.CloneUrl, "gitHub", 7, "A change", "feature", head, state, fork, "main", draft);
        _host.PullRequests.Set(pullRequest);
        return pullRequest;
    }

    private Task CreatedAsync(PullRequestInfo p) => _host.DeliverAsync(PullRequestEvents.Created, new PullRequestEventData(p.Id, p.ProjectId, p.Number, p.HeadCommit, p.IsDraft), p.Id.ToString());

    private Task UpdatedAsync(PullRequestInfo p, string? head) => _host.DeliverAsync(PullRequestEvents.Updated, new PullRequestEventData(p.Id, p.ProjectId, p.Number, head, p.IsDraft), p.Id.ToString());

    [Fact]
    public async Task R1_a_new_pull_request_of_a_target_gets_one_automatic_run_and_a_repeated_event_adds_nothing()
    {
        await TargetAsync();
        var pullRequest = PullRequest();
        await CreatedAsync(pullRequest);
        await CreatedAsync(pullRequest);
        var run = Assert.Single(await _host.RunsAsync(pullRequest.Id));
        Assert.Equal(RunStatus.Queued, run.Status);
        Assert.Equal(RunTrigger.Automatic, run.Trigger);
        Assert.Equal(RunTriggerSource.Event, run.TriggerSource);
        Assert.Equal("main", run.TargetBranch);
    }

    [Fact]
    public async Task R1_no_target_or_a_disabled_one_writes_nothing()
    {
        var pullRequest = PullRequest();
        await CreatedAsync(pullRequest);
        Assert.Empty(await _host.RunsAsync(pullRequest.Id));
        await TargetAsync(enabled: false);
        await CreatedAsync(pullRequest);
        Assert.Empty(await _host.RunsAsync(pullRequest.Id));
    }

    [Fact]
    public async Task R1_an_update_that_did_not_move_the_head_leaves_no_trace()
    {
        await TargetAsync();
        var pullRequest = PullRequest();
        await CreatedAsync(pullRequest);
        await UpdatedAsync(pullRequest, null);
        await UpdatedAsync(pullRequest, pullRequest.HeadCommit);
        Assert.Single(await _host.RunsAsync(pullRequest.Id));
    }

    [Fact]
    public async Task R3_rule_4_a_fork_is_skipped_and_its_skip_is_an_outcome_and_an_event()
    {
        await TargetAsync();
        var pullRequest = PullRequest(fork: true);
        await CreatedAsync(pullRequest);
        var run = Assert.Single(await _host.RunsAsync(pullRequest.Id));
        Assert.Equal(RunStatus.Skipped, run.Status);
        Assert.Equal(ReasonCodes.FromFork, run.ReasonCode);
        var review = await _host.InTenantAsync(sp => sp.GetRequiredService<IReviewLookup>().GetForPullRequestAsync(pullRequest.Id, CancellationToken.None));
        Assert.Equal(ReviewOutcomeKind.Skipped, review.Outcome!.Outcome);
        var completed = await _host.EventsAsync(ReviewEventTypes.RunCompleted);
        Assert.Contains(completed, e => e.Json.Contains(run.Id.ToString(), StringComparison.Ordinal) && e.Json.Contains("\"skipped\"", StringComparison.Ordinal));
        Assert.Single(await _host.EventsAsync(ReviewEventTypes.OutcomeChanged));
    }

    [Fact]
    public async Task R5_a_new_head_supersedes_the_queued_run_of_the_older_head()
    {
        await TargetAsync();
        var pullRequest = PullRequest("aaa111");
        await CreatedAsync(pullRequest);
        var moved = pullRequest with { HeadCommit = "bbb222" };
        _host.PullRequests.Set(moved);
        await UpdatedAsync(moved, "bbb222");
        var runs = await _host.RunsAsync(pullRequest.Id);
        Assert.Equal(2, runs.Count);
        Assert.Equal((RunStatus.Superseded, ReasonCodes.NewerHead), (runs[0].Status, runs[0].ReasonCode));
        Assert.Equal((RunStatus.Queued, "bbb222"), (runs[1].Status, runs[1].HeadCommit));
    }

    [Fact]
    public async Task R5_an_event_for_a_head_that_is_no_longer_current_is_dropped()
    {
        await TargetAsync();
        var pullRequest = PullRequest("bbb222");
        await UpdatedAsync(pullRequest, "aaa111");
        Assert.Empty(await _host.RunsAsync(pullRequest.Id));
    }

    [Fact]
    public async Task R6_closing_cancels_the_runs_in_progress_and_a_repeat_changes_nothing()
    {
        await TargetAsync();
        var pullRequest = PullRequest();
        await CreatedAsync(pullRequest);
        _host.PullRequests.Set(pullRequest with { State = "merged" });
        var closed = new PullRequestEventData(pullRequest.Id, pullRequest.ProjectId, pullRequest.Number, null, false);
        await _host.DeliverAsync(PullRequestEvents.Closed, closed, pullRequest.Id.ToString());
        await _host.DeliverAsync(PullRequestEvents.Closed, closed, pullRequest.Id.ToString());
        var run = Assert.Single(await _host.RunsAsync(pullRequest.Id));
        Assert.Equal((RunStatus.Cancelled, ReasonCodes.PullRequestClosed), (run.Status, run.ReasonCode));
        Assert.Single((await _host.EventsAsync(ReviewEventTypes.RunCompleted)), e => e.Json.Contains(run.Id.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task R3_rule_5_a_draft_is_skipped_and_reviewed_when_it_becomes_ready()
    {
        await TargetAsync();
        var pullRequest = PullRequest(draft: true);
        await CreatedAsync(pullRequest);
        Assert.Equal(ReasonCodes.Draft, Assert.Single(await _host.RunsAsync(pullRequest.Id)).ReasonCode);

        var ready = pullRequest with { IsDraft = false };
        _host.PullRequests.Set(ready);
        await UpdatedAsync(ready, null);
        var runs = await _host.RunsAsync(pullRequest.Id);
        Assert.Equal(2, runs.Count);
        Assert.Equal(RunStatus.Queued, runs[1].Status);
        await UpdatedAsync(ready, null);
        Assert.Equal(2, (await _host.RunsAsync(pullRequest.Id)).Count);
    }

    // OC2: a later run of the same strength takes the outcome over (lastRunId, updatedAt) without a second outcome.changed event.
    [Fact]
    public async Task OC2_a_run_of_the_same_strength_takes_the_outcome_over_without_a_new_event()
    {
        await TargetAsync();
        var pullRequest = PullRequest(fork: true);
        await CreatedAsync(pullRequest);
        var first = Assert.Single(await _host.RunsAsync(pullRequest.Id));
        var before = await _host.InTenantAsync(sp => sp.GetRequiredService<IReviewLookup>().GetForPullRequestAsync(pullRequest.Id, CancellationToken.None));

        var later = ReviewRun.New(Guid.CreateVersion7(), _project.Id, pullRequest.Id, 7, pullRequest.HeadCommit, "main", true, RunTrigger.Automatic, RunTriggerSource.Extension, null, null,
            "test.limit", DateTimeOffset.UtcNow.AddSeconds(1));
        await _host.InTenantAsync(async sp =>
        {
            sp.GetRequiredService<IReviewRunStore>().Add(later);
            await sp.GetRequiredService<RunResults>().RecordAsync(later, default, CancellationToken.None);
            await sp.GetRequiredService<Eolent.Kernel.Persistence.IUnitOfWork>().CommitAsync(CancellationToken.None);
            return true;
        });

        var after = await _host.InTenantAsync(sp => sp.GetRequiredService<IReviewLookup>().GetForPullRequestAsync(pullRequest.Id, CancellationToken.None));
        Assert.Equal(first.Id, before.Outcome!.LastRunId);
        Assert.Equal(later.Id, after.Outcome!.LastRunId);
        Assert.True(after.Outcome.UpdatedAt > before.Outcome.UpdatedAt);
        Assert.Single(await _host.EventsAsync(ReviewEventTypes.OutcomeChanged));
    }

    [Fact]
    public async Task Section_7_target_events_say_what_changed()
    {
        await TargetAsync();
        var target = await _host.InTenantAsync(async sp => await sp.GetRequiredService<IReviewTargetStore>().GetByProjectAsync(_project.Id, CancellationToken.None));
        await _host.InTenantAsync(async sp =>
        {
            var service = sp.GetRequiredService<ReviewTargetService>();
            var loaded = await service.GetRequiredAsync(target!.Id, CancellationToken.None);
            await service.UpdateAsync(loaded, new UpdateReviewTarget { IsEnabled = false }, CancellationToken.None);
            return true;
        });
        Assert.Single(await _host.EventsAsync(ReviewEventTypes.TargetCreated));
        Assert.Single(await _host.EventsAsync(ReviewEventTypes.TargetDisabled));
        Assert.Empty(await _host.EventsAsync(ReviewEventTypes.TargetUpdated));
    }

    // E2: the handler reads the run as stored, by the id of the event, never the event's other content.
    [Fact]
    public async Task E2_a_sink_gets_the_stored_run_not_the_events_content()
    {
        await TargetAsync();
        var pullRequest = PullRequest(fork: true);
        await CreatedAsync(pullRequest);
        var run = Assert.Single(await _host.RunsAsync(pullRequest.Id));
        while (_sink.Results.TryDequeue(out _))
        {
        }

        var forged = new ReviewRunCompletedData(run.Id, Guid.CreateVersion7(), Guid.CreateVersion7(), "forged", "completed", null, new ReviewSeverityCounts(9, 9, 9, 9));
        await _host.DeliverAsync(ReviewEventTypes.RunCompleted, forged, run.Id.ToString());
        // The platform's own dispatcher may deliver the real event too (at least once): every delivery carries the run as stored.
        var results = _sink.Results.Where(r => r.Run.Id == run.Id).ToList();
        Assert.NotEmpty(results);
        Assert.All(results, result =>
        {
            Assert.Equal(ReviewRunStatus.Skipped, result.Run.Status);
            Assert.Equal(pullRequest.Id, result.Run.PullRequestId);
            Assert.Equal(pullRequest.HeadCommit, result.Run.HeadCommit);
            Assert.Equal(ReviewSeverityCounts.None, result.Run.Counts);
            Assert.Equal(ReviewOutcomeKind.Skipped, result.Outcome!.Outcome);
            Assert.NotEqual(default, result.Outcome.UpdatedAt);
        });
    }

    [Fact]
    public async Task E2_an_event_naming_no_run_of_the_tenant_calls_no_sink()
    {
        while (_sink.Results.TryDequeue(out _))
        {
        }

        var unknown = Guid.CreateVersion7();
        await _host.DeliverAsync(ReviewEventTypes.RunCompleted, new ReviewRunCompletedData(unknown, Guid.CreateVersion7(), Guid.CreateVersion7(), "h", "completed", null, ReviewSeverityCounts.None), unknown.ToString());
        Assert.DoesNotContain(_sink.Results, r => r.Run.Id == unknown);
    }

    [Fact]
    public async Task K1_many_pull_requests_show_their_newest_outcome_and_runs_in_progress()
    {
        await TargetAsync();
        var queued = PullRequest();
        var fork = PullRequest(fork: true);
        var none = PullRequest();
        await CreatedAsync(queued);
        await CreatedAsync(fork);
        var states = await _host.InTenantAsync(sp => sp.GetRequiredService<IReviewLookup>().GetManyAsync([queued.Id, fork.Id, none.Id], CancellationToken.None));
        Assert.Equal(2, states.Count);
        Assert.True(states.Single(s => s.PullRequestId == queued.Id).HasRunInProgress);
        Assert.Null(states.Single(s => s.PullRequestId == queued.Id).NewestOutcome);
        Assert.Equal(ReviewOutcomeKind.Skipped, states.Single(s => s.PullRequestId == fork.Id).NewestOutcome!.Outcome);
    }
}
