using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Branchyard.Reviews.Domain;
using Branchyard.Sources.Contracts;
using Eolent.Kernel.Data;
using Eolent.Kernel.Tenants;
using Eolent.Kernel.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Branchyard.Reviews.Tests;

/// <summary>The operations of targets, runs and findings over HTTP (PRD sections 4.1, 4.2, 4.6), named after the requirement they check.</summary>
public sealed class ApiTests : IAsyncDisposable
{
    private readonly ReviewsApiHost _host = new();
    private readonly HttpClient _client;
    private readonly ProjectInfo _project = new(Guid.CreateVersion7(), Guid.CreateVersion7(), "gitHub", "github.com", "o/r", "app", "https://example.test/o/r.git", "main", "active");

    public ApiTests()
    {
        _client = _host.Client(ReviewsApiHost.Admin);
        _host.Projects.Projects.Add(_project);
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private static Uri U(string path) => new(path, UriKind.Relative);

    private PullRequestInfo PullRequest(string head = "aaa111", string state = "open", bool fork = false, bool? draft = false)
    {
        var pullRequest = new PullRequestInfo(Guid.CreateVersion7(), _project.Id, _project.Name, _project.CloneUrl, "gitHub", 7, "A change", "feature", head, state, fork, "main", draft);
        _host.PullRequests.Set(pullRequest);
        return pullRequest;
    }

    private async Task<JsonElement> CreateTargetAsync(object? body = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, U("/api/v1/review-targets")) { Content = JsonContent.Create(body ?? new { projectId = _project.Id }) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<HttpResponseMessage> PatchAsync(string path, string etag, string json)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, U(path)) { Content = new StringContent(json, Encoding.UTF8, "application/merge-patch+json") };
        request.Headers.TryAddWithoutValidation("If-Match", etag);
        return await _client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> RequestRunAsync(Guid pullRequestId, HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, U("/api/v1/review-runs")) { Content = JsonContent.Create(new { pullRequestId }) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await (client ?? _client).SendAsync(request);
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    [Fact]
    public async Task T1_a_project_becomes_a_target_with_the_defaults_once()
    {
        var target = await CreateTargetAsync();
        Assert.Equal(_project.Id, target.GetProperty("projectId").GetGuid());
        Assert.True(target.GetProperty("isEnabled").GetBoolean());
        Assert.True(target.GetProperty("automaticReviews").GetBoolean());
        Assert.False(target.GetProperty("reviewForksAutomatically").GetBoolean());
        Assert.True(target.GetProperty("waitForChecks").GetBoolean());

        using var again = new HttpRequestMessage(HttpMethod.Post, U("/api/v1/review-targets")) { Content = JsonContent.Create(new { projectId = _project.Id }) };
        again.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await _client.SendAsync(again);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Reviews.Targets.AlreadyATarget", await CodeAsync(response));
    }

    [Fact]
    public async Task T1_a_project_sources_does_not_know_is_refused()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, U("/api/v1/review-targets")) { Content = JsonContent.Create(new { projectId = Guid.CreateVersion7() }) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("Reviews.Targets.ProjectNotFound", await CodeAsync(response));
    }

    // C1: a repeated request with the same Idempotency-Key gets the first answer and starts no second run.
    [Fact]
    public async Task C1_another_round_repeated_with_the_same_key_starts_one_run()
    {
        await CreateTargetAsync();
        var pullRequest = PullRequest();
        var key = Guid.NewGuid().ToString();
        async Task<JsonElement> SendAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, U("/api/v1/review-runs")) { Content = JsonContent.Create(new { pullRequestId = pullRequest.Id }) };
            request.Headers.Add("Idempotency-Key", key);
            var response = await _client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        var first = await SendAsync();
        var second = await SendAsync();
        Assert.Equal(first.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid());
        var list = await _client.GetFromJsonAsync<JsonElement>(U($"/api/v1/review-runs?pullRequestId={pullRequest.Id}"));
        Assert.Single(list.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task T2_T3_options_change_with_if_match_and_a_stale_version_is_refused()
    {
        var target = await CreateTargetAsync();
        var path = $"/api/v1/review-targets/{target.GetProperty("id").GetGuid()}";
        var etag = (await _client.GetAsync(U(path))).Headers.ETag!.ToString();

        var changed = await PatchAsync(path, etag, """{"isEnabled":false,"model":"m-1","ignoredChecks":"lint*"}""");
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var body = await changed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.GetProperty("isEnabled").GetBoolean());
        Assert.Equal("m-1", body.GetProperty("model").GetString());

        Assert.Equal(HttpStatusCode.PreconditionFailed, (await PatchAsync(path, etag, """{"isEnabled":true}""")).StatusCode);

        var cleared = await PatchAsync(path, changed.Headers.ETag!.ToString(), """{"model":null}""");
        var after = await cleared.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, after.GetProperty("model").ValueKind);
        Assert.Equal("lint*", after.GetProperty("ignoredChecks").GetString());
    }

    [Fact]
    public async Task R2_another_round_queues_a_manual_run_of_the_current_head()
    {
        await CreateTargetAsync();
        var pullRequest = PullRequest();
        var response = await RequestRunAsync(pullRequest.Id);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var run = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("queued", run.GetProperty("status").GetString());
        Assert.Equal("manual", run.GetProperty("trigger").GetString());
        Assert.Equal("ui", run.GetProperty("triggerSource").GetString());
        Assert.Equal(ReviewsApiHost.Admin, run.GetProperty("requestedBy").GetGuid());
        Assert.Equal("aaa111", run.GetProperty("headCommit").GetString());

        var list = await _client.GetFromJsonAsync<JsonElement>(U($"/api/v1/review-runs?pullRequestId={pullRequest.Id}"));
        Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.False(list.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task F1_the_run_list_shows_the_newest_100_and_says_that_older_ones_exist()
    {
        var pullRequest = Guid.CreateVersion7();
        var start = DateTimeOffset.UtcNow;
        using (AmbientTenantContext.Use(ConformanceFixture.TenantA))
        {
            using var scope = _host.Services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<EolentDbContext>();
            context.AddRange(Enumerable.Range(0, 101).Select(i => ReviewRun.New(Guid.CreateVersion7(), _project.Id, pullRequest, 7, "h" + i, "main", false, RunTrigger.Automatic,
                RunTriggerSource.Event, null, null, ReasonCodes.Draft, start.AddSeconds(i))));
            await context.SaveChangesAsync();
        }

        var list = await _client.GetFromJsonAsync<JsonElement>(U($"/api/v1/review-runs?pullRequestId={pullRequest}"));
        Assert.Equal(100, list.GetProperty("items").GetArrayLength());
        Assert.True(list.GetProperty("hasMore").GetBoolean());
        Assert.Equal("h100", list.GetProperty("items")[0].GetProperty("headCommit").GetString());
    }

    [Fact]
    public async Task R3_rule_6_a_second_round_while_one_is_in_progress_is_refused()
    {
        await CreateTargetAsync();
        var pullRequest = PullRequest();
        Assert.Equal(HttpStatusCode.Created, (await RequestRunAsync(pullRequest.Id)).StatusCode);
        var second = await RequestRunAsync(pullRequest.Id);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("Reviews.Runs.RunInProgress", await CodeAsync(second));
    }

    [Theory]
    [InlineData("closed", "Reviews.Runs.PullRequestClosed")]
    [InlineData("disabled", "Reviews.Runs.TargetDisabled")]
    [InlineData("noTarget", "Reviews.Runs.TargetDisabled")]
    public async Task R3_a_refused_round_answers_with_the_rule_and_starts_nothing(string situation, string code)
    {
        if (situation != "noTarget")
        {
            await CreateTargetAsync(new { projectId = _project.Id, isEnabled = situation != "disabled" });
        }

        var pullRequest = PullRequest(state: situation == "closed" ? "merged" : "open");
        var response = await RequestRunAsync(pullRequest.Id);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(code, await CodeAsync(response));
        var list = await _client.GetFromJsonAsync<JsonElement>(U($"/api/v1/review-runs?pullRequestId={pullRequest.Id}"));
        Assert.Empty(list.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task R3_a_manual_round_reviews_a_fork_and_a_draft()
    {
        await CreateTargetAsync();
        Assert.Equal(HttpStatusCode.Created, (await RequestRunAsync(PullRequest(fork: true, draft: true).Id)).StatusCode);
    }

    [Fact]
    public async Task R5_another_round_of_a_new_head_supersedes_the_run_of_the_older_head()
    {
        await CreateTargetAsync();
        var pullRequest = PullRequest("aaa111");
        var first = await (await RequestRunAsync(pullRequest.Id)).Content.ReadFromJsonAsync<JsonElement>();
        _host.PullRequests.Set(pullRequest with { HeadCommit = "bbb222" });
        Assert.Equal(HttpStatusCode.Created, (await RequestRunAsync(pullRequest.Id)).StatusCode);
        var old = await _client.GetFromJsonAsync<JsonElement>(U($"/api/v1/review-runs/{first.GetProperty("id").GetGuid()}"));
        Assert.Equal("superseded", old.GetProperty("status").GetString());
        Assert.Equal(ReasonCodes.NewerHead, old.GetProperty("reasonCode").GetString());
    }

    [Fact]
    public async Task R7_a_queued_run_is_cancelled_at_once_and_a_finished_one_is_refused()
    {
        await CreateTargetAsync();
        var run = await (await RequestRunAsync(PullRequest().Id)).Content.ReadFromJsonAsync<JsonElement>();
        var path = $"/api/v1/review-runs/{run.GetProperty("id").GetGuid()}/cancel";
        var cancelled = await _client.PostAsync(U(path), null);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        var body = await cancelled.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("cancelled", body.GetProperty("status").GetString());
        Assert.Equal(ReasonCodes.CancelledByPerson, body.GetProperty("reasonCode").GetString());

        var again = await _client.PostAsync(U(path), null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("Reviews.Runs.NotInProgress", await CodeAsync(again));
    }

    [Fact]
    public async Task Section_6_each_operation_needs_its_permission()
    {
        var nobody = _host.Client(ReviewsApiHost.Nobody);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync(U($"/api/v1/review-runs?pullRequestId={Guid.CreateVersion7()}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await RequestRunAsync(Guid.CreateVersion7(), nobody)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync(U($"/api/v1/review-runs/{Guid.CreateVersion7()}/findings"))).StatusCode);
    }

    [Fact]
    public async Task F2_findings_are_listed_by_severity_and_filtered_and_F3_resolved_with_if_match()
    {
        await CreateTargetAsync();
        var run = await (await RequestRunAsync(PullRequest().Id)).Content.ReadFromJsonAsync<JsonElement>();
        var runId = run.GetProperty("id").GetGuid();
        Guid resolvable;
        using (AmbientTenantContext.Use(ConformanceFixture.TenantA))
        {
            using var scope = _host.Services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<EolentDbContext>();
            var now = DateTimeOffset.UtcNow;
            Finding F(int ordinal, Severity severity) => new()
            {
                Id = Guid.CreateVersion7(),
                RunId = runId,
                Ordinal = ordinal,
                File = "src/a.cs",
                StartLine = ordinal,
                EndLine = ordinal,
                Severity = severity,
                Title = "t" + ordinal,
                Comment = "c",
                CreatedAt = now,
                UpdatedAt = now,
            };
            var findings = new[] { F(2, Severity.Warning), F(1, Severity.Critical), F(3, Severity.Warning) };
            resolvable = findings[0].Id;
            context.AddRange(findings);
            await context.SaveChangesAsync();
        }

        var all = await _client.GetFromJsonAsync<JsonElement>(U($"/api/v1/review-runs/{runId}/findings"));
        Assert.Equal([1, 2, 3], all.GetProperty("items").EnumerateArray().Select(static f => f.GetProperty("ordinal").GetInt32()));
        var warnings = await _client.GetFromJsonAsync<JsonElement>(U($"/api/v1/review-runs/{runId}/findings?severity=warning"));
        Assert.Equal(2, warnings.GetProperty("items").GetArrayLength());

        var item = all.GetProperty("items").EnumerateArray().Single(f => f.GetProperty("id").GetGuid() == resolvable);
        var resolved = await PatchAsync($"/api/v1/review-findings/{resolvable}", $"\"{item.GetProperty("version").GetString()}\"", """{"isResolved":true}""");
        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
        var body = await resolved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(ReviewsApiHost.Admin, body.GetProperty("resolvedBy").GetGuid());

        var open = await _client.GetFromJsonAsync<JsonElement>(U($"/api/v1/review-runs/{runId}/findings?unresolved=true"));
        Assert.Equal(2, open.GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync(U($"/api/v1/review-runs/{runId}/findings?severity=huge"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(U($"/api/v1/review-runs/{Guid.CreateVersion7()}/findings"))).StatusCode);
    }
}
