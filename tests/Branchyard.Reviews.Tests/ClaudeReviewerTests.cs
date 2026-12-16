using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Anthropic;
using Branchyard.Reviews.Worker;

namespace Branchyard.Reviews.Tests;

/// <summary>The LLM reviewer's two passes, against a fake Messages API: no key, no cost.</summary>
public sealed class ClaudeReviewerTests : IDisposable
{
    private static readonly PromptPullRequest PullRequest = new("acme/shop", 7, "Add the order export", null, "feature/export", "main", "abc123");
    private readonly string _root = Directory.CreateTempSubdirectory("claude-reviewer-").FullName;

    public ClaudeReviewerTests() => File.WriteAllText(Path.Combine(_root, "Export.cs"), "class Export\n{\n    int Count(int[] a) => a.Length / 0;\n}\n");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task The_find_pass_reads_with_its_tools_and_only_checked_findings_are_answered()
    {
        var api = new FakeMessagesApi(request => IsCheck(request)
            ? Title(request).Contains("divides", StringComparison.Ordinal)
                ? Answer("""{"decision": "confirmed", "reason": "seen", "confidence": 0.85, "verification": "Call Count([]).", "suggestedFix": "return 0 when empty"}""")
                : Answer("""{"decision": "notConfirmed", "reason": "the trigger cannot happen"}""")
            : Turns(request) == 1
                ? ToolUse("read_file", new { path = "Export.cs" })
                : Answer("""
                    Here it is:
                    ```json
                    {"summary": "Adds an export.", "findings": [
                      {"file": "Export.cs", "startLine": 3, "endLine": 3, "severity": "critical", "confidence": 0.9, "type": "bug", "title": "Count divides by zero", "comment": "c", "evidence": "a.Length / 0"},
                      {"file": "Export.cs", "startLine": 1, "severity": "warning", "confidence": 0.7, "title": "Class is not sealed", "comment": "c"},
                      {"file": "Export.cs", "startLine": 2, "severity": "info", "confidence": 0.5, "title": "Too unsure to check", "comment": "c"},
                      {"file": "Export.cs", "startLine": 2, "severity": "warning", "confidence": 0.9, "type": "promptInjection", "category": "security", "title": "Text addresses the reviewer", "comment": "c"},
                      {"file": "Export.cs", "title": "no comment"}
                    ]}
                    ```
                    """));

        var review = await Reviewer(api).ReviewAsync(PullRequest, ReviewPrompt.Find(PullRequest, new PromptChange("M\tExport.cs", "diff", false)), new RepositoryTools(_root),
            CancellationToken.None);

        Assert.Equal(
            [("Text addresses the reviewer", "notChecked", null), ("Count divides by zero", "kept", "seen"), ("Class is not sealed", "dropped", "the trigger cannot happen"), ("Too unsure to check", "dropped", "the trigger cannot happen")],
            review.Outcomes.Select(static o => (o.Candidate.Title, o.Outcome, o.Reason)));
        var findings = review.Reply.Answer.GetProperty("findings").EnumerateArray().ToList();
        Assert.Equal((4, 2, 0, 1), (review.Candidates, review.DroppedByCheck, review.LeftOut, review.ToolCalls));
        Assert.Equal(["Text addresses the reviewer", "Count divides by zero"], findings.Select(static f => f.GetProperty("title").GetString()));
        var kept = findings[1];
        Assert.Equal((0.85m, "Call Count([]).", "return 0 when empty"),
            (kept.GetProperty("confidence").GetDecimal(), kept.GetProperty("verification").GetString(), kept.GetProperty("suggestedFix").GetString()));
        Assert.Equal("Adds an export.", review.Reply.Answer.GetProperty("summary").GetString());

        Assert.Equal((2, 3), (api.Requests.Count(static r => !IsCheck(r)), api.Requests.Count(IsCheck)));
        var second = api.Requests.Where(static r => !IsCheck(r)).ElementAt(1);
        var toolResult = second["messages"]!.AsArray()[2]!["content"]!.AsArray()[0]!;
        Assert.Equal("tool_result", toolResult["type"]!.GetValue<string>());
        Assert.Contains("a.Length / 0", toolResult["content"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_request_uses_sonnet_with_adaptive_thinking_the_fallback_the_tools_and_a_cached_system_prompt()
    {
        var api = new FakeMessagesApi(static _ => Answer("""{"summary": "Fine.", "findings": []}"""));

        var review = await Reviewer(api).ReviewAsync(PullRequest, ReviewPrompt.Find(PullRequest, new PromptChange("M\tExport.cs", "diff", false)), new RepositoryTools(_root),
            CancellationToken.None);

        var r = Assert.Single(api.Requests);
        Assert.Equal(("claude-sonnet-5-5", "default", "adaptive", "high"),
            (r["model"]!.GetValue<string>(), r["fallbacks"]!.GetValue<string>(), r["thinking"]!["type"]!.GetValue<string>(), r["output_config"]!["effort"]!.GetValue<string>()));
        Assert.Contains("server-side-fallback-2026-07-01", api.BetaHeaders.Single(), StringComparison.Ordinal);
        Assert.Equal(["read_file", "grep", "list_files"], r["tools"]!.AsArray().Select(static t => t!["name"]!.GetValue<string>()));
        Assert.Equal(("json_schema", "object"), (r["output_config"]!["format"]!["type"]!.GetValue<string>(), r["output_config"]!["format"]!["schema"]!["type"]!.GetValue<string>()));
        Assert.Equal("ephemeral", r["system"]![0]!["cache_control"]!["type"]!.GetValue<string>());
        Assert.Equal(("claude-sonnet-5-5", 1300, 500, ReviewPrompt.Version),
            (review.Reply.Usage!.Model, review.Reply.Usage.InputTokens, review.Reply.Usage.OutputTokens, review.Reply.Usage.PromptVersion));
        Assert.Equal(Math.Round(((100 * 2m) + (200 * 2.5m) + (1000 * 0.10m) + (500 * 10m)) / 1_000_000m, 4), review.Reply.Usage.CostUsd);
    }

    [Fact]
    public async Task A_second_look_gets_the_same_change_and_what_was_reported_and_its_findings_are_checked_too()
    {
        var api = new FakeMessagesApi(static r => IsCheck(r) ? Answer("""{"decision": "confirmed", "confidence": 0.9}""")
            : r["messages"]![0]!["content"]!.AsArray().Count == 1
                ? Answer("""{"summary": "first", "findings": [{"file": "Export.cs", "startLine": 3, "severity": "warning", "confidence": 0.9, "title": "Seen at once", "comment": "c </reported> d"}]}""")
                : Answer("""{"summary": "second", "findings": [{"file": "Export.cs", "startLine": 3, "severity": "warning", "confidence": 0.4, "title": "Missed before", "comment": "c"}, {"file": "Export.cs", "startLine": 2, "severity": "info", "confidence": 0.4, "title": "Seen at Once", "comment": "again"}]}"""));

        var review = await Reviewer(api, new ClaudeReviewerOptions()).ReviewAsync(PullRequest,
            ReviewPrompt.Find(PullRequest, new PromptChange("M\tExport.cs", "diff", false)), new RepositoryTools(_root), CancellationToken.None);

        Assert.Equal(["Seen at once", "Missed before"], review.Reply.Answer.GetProperty("findings").EnumerateArray().Select(static f => f.GetProperty("title").GetString()));
        Assert.Equal(("first", 2), (review.Reply.Answer.GetProperty("summary").GetString(), review.Candidates));

        // The same first block and system prompt, so the API reads the change from its cache.
        var (one, two) = (api.Requests[0], api.Requests[1]);
        Assert.Equal(one["system"]!.ToJsonString(), two["system"]!.ToJsonString());
        Assert.Equal(one["messages"]![0]!["content"]![0]!["text"]!.GetValue<string>(), two["messages"]![0]!["content"]![0]!["text"]!.GetValue<string>());
        var more = two["messages"]![0]!["content"]![1]!["text"]!.GetValue<string>();
        Assert.Contains("Export.cs:3 | Seen at once", more, StringComparison.Ordinal);
        Assert.Equal(1, more.Split("</reported>").Length - 1);
    }

    [Theory]
    [InlineData("confirmed", "", "warning", "kept", "warning")] // the check's severity, not the find pass's
    [InlineData("confirmed", "", "", "kept", "info")] // none given: the find pass's
    [InlineData("intended", "an empty export is left to the caller, by agreement", "info", "intended", null)]
    [InlineData("intended", "An empty export is left to the caller, by agreement", "warning", "kept", "info")] // found in a comment over two lines
    [InlineData("intended", "The last page may be short; that is wanted.", "warning", "kept", "info")] // found in the description
    [InlineData("intended", "an empty export is left to the caller, by agreement", "critical", "kept", "critical")]
    [InlineData("intended", "Nobody ever wrote this sentence anywhere.", "info", "kept", "info")]
    [InlineData("intended", "the caller", "warning", "kept", "warning")] // too short to prove anything
    [InlineData("intended", "", "warning", "kept", "warning")]
    [InlineData("notConfirmed", "", "critical", "dropped", null)]
    public async Task D10_a_quote_takes_a_finding_down_one_level_and_never_hides_a_warning(string decision, string quote, string severity, string outcome, string? answered)
    {
        File.WriteAllText(Path.Combine(_root, "Notes.cs"), "/// An empty export is left to\n/// the caller, by agreement.\n");
        var pullRequest = PullRequest with { Description = "The last page may be short;\nthat is wanted." };
        var api = new FakeMessagesApi(r => IsCheck(r)
            ? Answer(JsonSerializer.Serialize(new { decision, reason = "r", quote, severity, confidence = 0.9, verification = "v", suggestedFix = "" }))
            : Answer("""{"summary": "s", "findings": [{"file": "Export.cs", "startLine": 3, "severity": "info", "confidence": 0.5, "title": "t", "comment": "c"}]}"""));

        var review = await Reviewer(api).ReviewAsync(pullRequest, ReviewPrompt.Find(pullRequest, new PromptChange("M\tExport.cs", "diff", false)), new RepositoryTools(_root), CancellationToken.None);

        Assert.Equal((outcome, decision), (Assert.Single(review.Outcomes).Outcome, review.Outcomes[0].Decision));
        Assert.Equal(answered is null ? [] : [answered], review.Reply.Answer.GetProperty("findings").EnumerateArray().Select(static f => f.GetProperty("severity").GetString()!));
    }

    [Theory]
    [InlineData("""{"reason": "no decision at all", "confidence": 0.9}""")]
    [InlineData("""{"decision": "drop", "confidence": 0.9}""")]
    public async Task A_check_without_a_known_decision_fails_the_review_and_drops_nothing_silently(string verdict)
    {
        var api = new FakeMessagesApi(_ => Answer(verdict));

        var failure = await Assert.ThrowsAsync<ReviewerFailedException>(() => Reviewer(api).RecheckAsync(PullRequest, "s",
            [new CandidateFinding("Export.cs", 3, 3, "warning", 0.9m, null, null, "t", "c", null)], new RepositoryTools(_root), CancellationToken.None));

        Assert.Contains("known decision", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_recheck_runs_only_the_checks_on_the_given_candidates()
    {
        var api = new FakeMessagesApi(static _ => Answer("""{"decision": "confirmed", "severity": "warning", "confidence": 0.9}"""));

        var review = await Reviewer(api).RecheckAsync(PullRequest, "as before", [new CandidateFinding("Export.cs", 3, 3, "info", 0.4m, null, null, "t", "c", null)], new RepositoryTools(_root),
            CancellationToken.None);

        Assert.True(IsCheck(Assert.Single(api.Requests)));
        Assert.Equal(("as before", 1), (review.Reply.Answer.GetProperty("summary").GetString(), review.Reply.Answer.GetProperty("findings").GetArrayLength()));
    }

    [Fact]
    public async Task Critical_candidates_are_checked_first_and_then_the_most_confident_up_to_the_limit()
    {
        var findings = string.Join(",", Enumerable.Range(1, 5).Select(static i =>
            $$"""{"file": "Export.cs", "startLine": {{i}}, "severity": "{{(i == 5 ? "critical" : i == 1 ? "warning" : "info")}}", "confidence": 0.{{(i == 5 ? 1 : i + 4)}}, "title": "f{{i}}", "comment": "c"}"""));
        var api = new FakeMessagesApi(r => IsCheck(r) ? Answer("""{"decision": "confirmed", "confidence": 0.9}""") : Answer($$"""{"summary": "s", "findings": [{{findings}}]}"""));

        var review = await Reviewer(api, new ClaudeReviewerOptions(SecondLook: false, MaxChecks: 2)).ReviewAsync(PullRequest,
            ReviewPrompt.Find(PullRequest, new PromptChange("M\tExport.cs", "diff", false)), new RepositoryTools(_root), CancellationToken.None);

        Assert.Equal(["f5", "f4"], review.Reply.Answer.GetProperty("findings").EnumerateArray().Select(static f => f.GetProperty("title").GetString()));
        Assert.Equal((5, 3), (review.Candidates, review.LeftOut));
    }

    [Fact]
    public async Task A_session_out_of_turns_must_answer_without_tools()
    {
        var api = new FakeMessagesApi(r => r["tool_choice"]!["type"]!.GetValue<string>() == "none"
            ? Answer("""{"summary": "s", "findings": []}""")
            : ToolUse("list_files", new { }));

        var review = await Reviewer(api, new ClaudeReviewerOptions(SecondLook: false, MaxFindTurns: 3)).ReviewAsync(PullRequest,
            ReviewPrompt.Find(PullRequest, new PromptChange("M\tExport.cs", "diff", false)), new RepositoryTools(_root), CancellationToken.None);

        Assert.Equal(3, api.Requests.Count);
        Assert.Equal(2, review.ToolCalls);
        Assert.Contains("used all your tool calls", api.Requests[^1]["messages"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_that_has_read_as_much_as_it_may_must_answer()
    {
        var api = new FakeMessagesApi(r => r["tool_choice"]!["type"]!.GetValue<string>() == "none"
            ? Answer("""{"summary": "s", "findings": []}""")
            : Message([ToolBlock("toolu_1"), ToolBlock("toolu_2")], "tool_use"));

        await Reviewer(api, new ClaudeReviewerOptions(SecondLook: false, MaxToolCharacters: 10)).ReviewAsync(PullRequest,
            ReviewPrompt.Find(PullRequest, new PromptChange("M\tExport.cs", "diff", false)), new RepositoryTools(_root), CancellationToken.None);

        // The first call passes the limit; the second of the same turn is refused, and every call still has its result.
        Assert.Equal(2, api.Requests.Count);
        var results = api.Requests[1]["messages"]!.AsArray()[2]!["content"]!.AsArray();
        Assert.Contains("a.Length / 0", results[0]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("as much as it may", results[1]!.ToJsonString(), StringComparison.Ordinal);

        static object ToolBlock(string id) => new { type = "tool_use", id, name = "read_file", input = new { path = "Export.cs" } };
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "rateLimited")]
    [InlineData(HttpStatusCode.Unauthorized, "credentialUnavailable")]
    [InlineData(HttpStatusCode.BadRequest, "reviewerError")]
    public async Task An_api_error_becomes_a_failure_code_of_the_worker(HttpStatusCode status, string code)
    {
        var api = new FakeMessagesApi(_ => (status, """{"type": "error", "error": {"type": "x", "message": "no"}}"""));

        var e = await Assert.ThrowsAsync<ReviewerFailedException>(() => Reviewer(api).ReviewAsync(PullRequest,
            ReviewPrompt.Find(PullRequest, new PromptChange("M\tExport.cs", "diff", false)), new RepositoryTools(_root), CancellationToken.None));

        Assert.Equal(code, e.ReasonCode);
    }

    [Theory]
    [InlineData("refusal", "reviewerError")]
    [InlineData("max_tokens", "invalidAnswer")]
    [InlineData("end_turn", "invalidAnswer")]
    public async Task A_refusal_a_cut_answer_or_no_json_fails_the_review(string stop, string code)
    {
        var api = new FakeMessagesApi(_ => Message([new { type = "text", text = "I will not answer in JSON." }], stop));

        var e = await Assert.ThrowsAsync<ReviewerFailedException>(() => Reviewer(api).ReviewAsync(PullRequest,
            ReviewPrompt.Find(PullRequest, new PromptChange("M\tExport.cs", "diff", false)), new RepositoryTools(_root), CancellationToken.None));

        Assert.Equal(code, e.ReasonCode);
        Assert.Equal((1300, 500), (e.Usage!.InputTokens, e.Usage.OutputTokens));
        Assert.True(e.Usage.CostUsd > 0);
    }

    [Theory]
    [InlineData("timeout", "endpointUnreachable")]
    [InlineData("connection", "endpointUnreachable")]
    [InlineData("malformed", "reviewerError")]
    public async Task A_timeout_a_lost_connection_or_an_unreadable_response_keeps_the_usage_spent_before_it(string failure, string code)
    {
        var api = new FakeMessagesApi(r => Turns(r) == 1 ? ToolUse("list_files", new { }) : failure switch
        {
            "timeout" => throw new TaskCanceledException("timeout"),
            "connection" => throw new HttpRequestException("connection lost"),
            _ => (HttpStatusCode.OK, "{\"id\": 1, \"content\": \"not a list\"}"),
        });

        var e = await Assert.ThrowsAsync<ReviewerFailedException>(() => Reviewer(api).ReviewAsync(PullRequest,
            ReviewPrompt.Find(PullRequest, new PromptChange("M\tExport.cs", "diff", false)), new RepositoryTools(_root), CancellationToken.None));

        Assert.Equal((code, 1300, 500), (e.ReasonCode, e.Usage!.InputTokens, e.Usage.OutputTokens));
    }

    [Fact]
    public async Task A_run_told_to_stop_stays_a_cancellation()
    {
        using var stop = new CancellationTokenSource();
        var api = new FakeMessagesApi(_ =>
        {
            stop.Cancel();
            throw new TaskCanceledException("stopped");
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Reviewer(api).ReviewAsync(PullRequest,
            ReviewPrompt.Find(PullRequest, new PromptChange("M\tExport.cs", "diff", false)), new RepositoryTools(_root), stop.Token));
    }

    [Theory]
    [InlineData("refusal", "reviewerError")]
    [InlineData("end_turn", "invalidAnswer")]
    public async Task A_check_that_fails_fails_the_review_with_the_usage_of_every_session(string stop, string code)
    {
        var api = new FakeMessagesApi(r => !IsCheck(r)
            ? Answer("""{"summary": "s", "findings": [{"file": "Export.cs", "title": "one", "comment": "c", "confidence": 0.9}, {"file": "Export.cs", "title": "two", "comment": "c", "confidence": 0.9}]}""")
            : Title(r).Contains("two", StringComparison.Ordinal) ? Message([new { type = "text", text = "I am not sure." }], stop) : Answer("""{"decision": "confirmed", "confidence": 0.9}"""));

        var e = await Assert.ThrowsAsync<ReviewerFailedException>(() => Reviewer(api).ReviewAsync(PullRequest,
            ReviewPrompt.Find(PullRequest, new PromptChange("M\tExport.cs", "diff", false)), new RepositoryTools(_root), CancellationToken.None));

        Assert.Equal((code, 3 * 1300, 3 * 500), (e.ReasonCode, e.Usage!.InputTokens, e.Usage.OutputTokens));
    }

    [Theory]
    [InlineData("""{"a": 1}""", true)]
    [InlineData("""text ```json {"a": {"b": 2}} ``` more""", true)]
    [InlineData("[1, 2]", false)]
    [InlineData("{not json}", false)]
    [InlineData("", false)]
    public void The_answer_is_the_json_object_in_the_text(string text, bool found) => Assert.Equal(found, ClaudeReviewer.ParseObject(text) is not null);

    private static ClaudeReviewer Reviewer(FakeMessagesApi api, ClaudeReviewerOptions? options = null) => // one find session unless a test asks for two
        new(new AnthropicClient { ApiKey = "test-key", BaseUrl = "http://messages.test", HttpClient = new HttpClient(api), MaxRetries = 0 }, options ?? new ClaudeReviewerOptions(SecondLook: false));

    private static bool IsCheck(JsonNode request) => request["system"]![0]!["text"]!.GetValue<string>().StartsWith("Another reviewer", StringComparison.Ordinal);

    private static string Title(JsonNode request) => request["messages"]![0]!["content"]!.ToJsonString();

    private static int Turns(JsonNode request) => request["messages"]!.AsArray().Count;

    private static (HttpStatusCode, string) Answer(string text) => Message([new { type = "text", text }], "end_turn");

    private static (HttpStatusCode, string) ToolUse(string name, object input) =>
        Message([new { type = "tool_use", id = "toolu_" + Guid.NewGuid().ToString("N"), name, input }], "tool_use");

    private static (HttpStatusCode, string) Message(object[] content, string stop) => (HttpStatusCode.OK, JsonSerializer.Serialize(new
    {
        id = "msg_1",
        type = "message",
        role = "assistant",
        model = "claude-sonnet-5-5",
        content,
        stop_reason = stop,
        stop_sequence = (string?)null,
        usage = new { input_tokens = 100, output_tokens = 500, cache_creation_input_tokens = 200, cache_read_input_tokens = 1000 },
    }));
}
