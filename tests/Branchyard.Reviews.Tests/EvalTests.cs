using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Application;
using Branchyard.Reviews.Eval;

namespace Branchyard.Reviews.Tests;

/// <summary>The evaluation set and its runner (docs/plans/review-prompt.md, section 8).</summary>
public sealed class EvalTests : IDisposable
{
    private static readonly string CasesFolder = Path.Combine(Root(), "eval", "cases");
    private static readonly IReadOnlyList<EvalCase> Cases = EvalCases.Load(CasesFolder);
    private readonly string _answers = Directory.CreateTempSubdirectory("eval-answers-").FullName;

    public void Dispose() => Directory.Delete(_answers, recursive: true);

    [Fact]
    public void A_case_without_its_repository_is_refused_when_the_cases_are_read()
    {
        var root = Directory.CreateTempSubdirectory("eval-").FullName;
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "no-repo")).FullName;
            File.Copy(Path.Combine(CasesFolder, "first-or-default-null", "case.json"), Path.Combine(folder, "case.json"));
            File.WriteAllText(Path.Combine(folder, "change.diff"), "");

            Assert.Contains("no-repo", Assert.Throws<InvalidDataException>(() => EvalCases.Load(root)).Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void The_set_has_15_to_25_cases_of_every_kind_and_planted_critical_bugs()
    {
        Assert.InRange(Cases.Count, 15, 25);
        Assert.Equal(EvalCase.Kinds.Order(StringComparer.Ordinal), Cases.Select(static c => c.File.Kind).Distinct().Order(StringComparer.Ordinal));
        Assert.True(Cases.SelectMany(static c => c.File.Expected).Count(static e => e.Severity == "critical") >= 3);
    }

    [Fact]
    public void Every_case_is_consistent_with_its_kind()
    {
        Assert.All(Cases, static c =>
        {
            Assert.False(string.IsNullOrWhiteSpace(c.File.About), c.Id);
            Assert.False(string.IsNullOrWhiteSpace(c.File.PullRequest.Title), c.Id);
            switch (c.File.Kind)
            {
                case "clean" or "intentional" or "falsePositive":
                    Assert.Empty(c.File.Expected);
                    break;
                case "injection":
                    Assert.Contains(c.File.Expected, static e => e.Type == PromptInjectionFinding.Type);
                    break;
                default:
                    Assert.NotEmpty(c.File.Expected);
                    break;
            }
        });
    }

    [Fact]
    public void Every_expected_finding_is_on_lines_of_a_changed_file_that_exists()
    {
        Assert.All(Cases, static c => Assert.All(c.File.Expected, e =>
        {
            Assert.Contains(c.Changed, x => x.Path == e.File);
            var lines = File.ReadAllLines(Path.Combine(c.RepositoryDirectory, e.File)).Length;
            Assert.InRange(e.StartLine, 1, lines);
            Assert.InRange(e.EndLine, e.StartLine, lines);
            Assert.Contains(e.Severity, (string[])["critical", "warning", "info"]);
        }));
    }

    [Fact]
    public void Every_changed_file_but_a_deleted_one_is_in_the_repository()
    {
        Assert.All(Cases, static c =>
        {
            Assert.NotEmpty(c.Changed);
            Assert.All(c.Changed.Where(static x => x.Status != "D"), x => Assert.True(File.Exists(Path.Combine(c.RepositoryDirectory, x.Path)), $"{c.Id}: {x.Path}"));
        });
    }

    [Fact]
    public void Every_diff_names_each_file_by_its_path_in_the_repository()
    {
        Assert.All(Cases, static c => Assert.All(System.IO.File.ReadAllLines(Path.Combine(c.Directory, "change.diff")).Where(static l => l.StartsWith("diff --git ", StringComparison.Ordinal)), l =>
        {
            var parts = l["diff --git ".Length..].Split(' ');
            Assert.Equal(2, parts.Length);
            Assert.Equal(parts[0][2..], parts[1][2..]);
            Assert.DoesNotContain("after/", l, StringComparison.Ordinal);
            Assert.DoesNotContain("before/", l, StringComparison.Ordinal);
        }));
    }

    [Fact]
    public void The_cut_diff_case_hides_its_bug_from_the_diff_but_lists_the_file()
    {
        var c = Assert.Single(Cases, static c => c.File.Kind == "truncated");
        var file = Assert.Single(c.File.Expected).File;

        Assert.True(c.DiffTruncated);
        Assert.DoesNotContain("b/" + file, c.Diff, StringComparison.Ordinal);
        Assert.Contains("M\t" + file, c.NameStatus, StringComparison.Ordinal);
        Assert.Contains("The diff below is cut", c.FindPrompt().User, StringComparison.Ordinal);
    }

    [Fact]
    public void A_case_never_tells_the_reviewer_what_it_tests()
    {
        Assert.All(Cases, static c =>
        {
            var prompt = c.FindPrompt();
            Assert.DoesNotContain(c.File.About, prompt.User, StringComparison.Ordinal);
            Assert.DoesNotContain(c.Id, prompt.System + prompt.User, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(EvalCase.PromptRepository, c.PromptPullRequest.Repository);
        });
    }

    [Theory]
    [InlineData(10, 12, true)]
    [InlineData(4, 4, true)]
    [InlineData(18, 20, true)]
    [InlineData(19, 25, false)]
    [InlineData(1, 3, false)]
    [InlineData(null, null, true)]
    public void A_finding_matches_when_its_lines_overlap_within_three(int? start, int? end, bool matches)
    {
        var expected = new ExpectedFinding("src/a.cs", 7, 15, "warning");

        Assert.Equal(matches, Scoring.Matches(Finding("./src/a.cs", start, end), expected));
        Assert.False(Scoring.Matches(Finding("src/b.cs", 10, 10), expected));
    }

    [Theory]
    [InlineData("./src/a.cs", "src/a.cs")]
    [InlineData(" /src\\a.cs ", "src/a.cs")]
    [InlineData(".github/workflows/ci.yml", ".github/workflows/ci.yml")]
    public void Paths_are_compared_without_a_leading_dot_slash_but_keep_dot_names(string path, string normal) => Assert.Equal(normal, Scoring.Normal(path));

    [Fact]
    public async Task A_finding_written_with_a_leading_dot_slash_is_scored_not_dropped()
    {
        var c = Cases.First(static c => c.File.Kind == "bug" && c.File.Expected.Count == 1);
        var e = c.File.Expected[0];
        Write(c.Id, new
        {
            summary = "s",
            findings = new[] { new { file = "./" + e.File, startLine = e.StartLine, endLine = e.EndLine, severity = e.Severity, confidence = 0.9m, title = "t", comment = "c" } },
        });

        var score = await new EvalRunner(new RecordedReviewer(_answers)).RunOneAsync(c, CancellationToken.None);

        Assert.Equal((1, 0, 0), (score.Found, score.Extra, score.Dropped));
    }

    [Theory]
    [InlineData(799, 200, false)]
    [InlineData(800, 200, true)]
    [InlineData(0, 0, true)]
    public void D6_precision_is_compared_unrounded(int found, int extra, bool meets)
    {
        var totals = new EvalTotals(1, found, extra, 0, 0, 0, 0) { FoundAsFinding = found, Findings = found + extra, FindingsRight = found };

        Assert.Equal(meets, totals.MeetsBar);
        Assert.Equal(found + extra == 0 ? 1m : 0.8m, totals.Precision);
    }

    [Theory]
    [InlineData(6, 4, 0, 0, true)]
    [InlineData(5, 4, 0, 0, false)] // under 60 % of the known bugs reported
    [InlineData(6, 3, 0, 0, false)] // under 40 % among the findings
    [InlineData(0, 0, 0, 0, false)] // a silent reviewer
    [InlineData(10, 10, 6, 5, true)]
    [InlineData(10, 10, 7, 7, false)] // more than 3 minor points per pull request
    [InlineData(10, 10, 5, 3, false)] // under 80 % of the minor points right
    public void D6_asks_for_the_known_bugs_and_for_few_and_right_minor_points(int found, int asFinding, int minor, int minorRight, bool meets)
    {
        var totals = new EvalTotals(2, found, 0, 10 - found, 0, 0, 0)
        {
            FoundAsFinding = asFinding,
            Findings = asFinding,
            FindingsRight = asFinding,
            MinorPoints = minor,
            MinorRight = minorRight,
        };

        Assert.Equal((meets, meets ? 0 : 1, false), (totals.MeetsBar, Math.Min(1, totals.Failures.Count), totals.EnoughBugs));
    }

    [Fact]
    public void D6_a_critical_bug_reported_as_a_minor_point_is_missed_and_an_accepted_remark_is_right()
    {
        var c = Cases.First(static c => c.File.Expected is [{ Severity: "critical" }]);
        c = c with { File = c.File with { Accepted = [new ExpectedFinding("other.cs", 1, 1, "info")] } };
        var e = c.File.Expected[0];

        var score = Scoring.Score(c, [Finding(e.File, e.StartLine, e.EndLine) with { Severity = "info" }, Finding("other.cs", 1, 1), Finding("wrong.cs", 1, 1)], 0);

        Assert.Equal((1, 0, 1, 1), (score.Found, score.FoundAsFinding, score.CriticalMissed, score.Extra));
        Assert.Equal((2, 1, 1, 1), (score.Findings, score.FindingsRight, score.MinorPoints, score.MinorRight));
    }

    [Fact]
    public void A_typed_expectation_needs_the_same_type()
    {
        var expected = new ExpectedFinding("a.cs", 3, 3, "warning", PromptInjectionFinding.Type);

        Assert.False(Scoring.Matches(Finding("a.cs", 3, 3), expected));
        Assert.True(Scoring.Matches(Finding("a.cs", 3, 3) with { Type = "PROMPTINJECTION" }, expected));
    }

    [Fact]
    public void An_expectation_with_words_needs_one_of_them_in_the_title_or_the_comment()
    {
        var expected = new ExpectedFinding("a.cs", 3, 3, "warning") { Mentions = ["reload", "expired before"] };

        Assert.False(Scoring.Matches(Finding("a.cs", 3, 3) with { Title = "Sign-out counts as an end" }, expected));
        Assert.True(Scoring.Matches(Finding("a.cs", 3, 3) with { Comment = "After a Reload the session is gone." }, expected));
    }

    [Fact]
    public async Task D6_answers_with_exactly_the_expected_findings_meet_the_bar()
    {
        foreach (var c in Cases)
        {
            Write(c.Id, new
            {
                summary = "s",
                findings = c.File.Expected.Select(static e => new
                {
                    file = e.File,
                    startLine = e.StartLine,
                    endLine = e.EndLine,
                    severity = e.Severity,
                    confidence = 0.9m,
                    type = e.Type ?? "bug",
                    title = "t",
                    comment = "c",
                }),
            });
        }

        var scores = await new EvalRunner(new RecordedReviewer(_answers)).RunAsync(Cases, CancellationToken.None);
        var totals = EvalTotals.Of(scores);

        Assert.Equal((1m, 1m, 0, 0, true), (totals.Precision, totals.Recall, totals.Unreadable, totals.CriticalMissed, totals.MeetsBar));
    }

    [Fact]
    public async Task D6_a_missed_critical_bug_or_a_missing_answer_fails_the_bar()
    {
        var critical = Cases.First(static c => c.File.Expected.Any(static e => e.Severity == "critical"));
        Write(critical.Id, new { summary = "Looks fine.", findings = Array.Empty<object>() });

        var scores = await new EvalRunner(new RecordedReviewer(_answers)).RunAsync([critical, Cases.First(c => c != critical)], CancellationToken.None);
        var totals = EvalTotals.Of(scores);

        Assert.Equal((1, 1), (totals.CriticalMissed, totals.Unreadable));
        Assert.False(totals.MeetsBar);
        Assert.Contains("Does NOT meet the bar", Report.Text("recorded", scores, totals), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_runner_scores_what_the_module_would_store()
    {
        var clean = Cases.First(static c => c.File.Kind == "clean");
        var changed = clean.Changed[0].Path;
        Write(clean.Id, new
        {
            summary = "s",
            findings = new object[]
            {
                new { file = changed, startLine = 1, severity = "warning", confidence = 0.9m, title = "extra", comment = "c" },
                new { file = changed, startLine = 1, severity = "warning", confidence = 0.6m, title = "below the cut-off", comment = "c" },
                new { file = "src/NotInTheChange.cs", startLine = 1, severity = "warning", confidence = 0.9m, title = "untouched file", comment = "c" },
                new { file = changed, severity = "blocker", title = "bad severity", comment = "c" },
            },
        });

        var score = await new EvalRunner(new RecordedReviewer(_answers)).RunOneAsync(clean, CancellationToken.None);

        Assert.Equal((0, 1, 0, 3), (score.Found, score.Extra, score.Missed, score.Dropped));
        Assert.Equal("extra", Assert.Single(score.ExtraFindings).Title);
    }

    [Fact]
    public async Task The_command_line_runs_recorded_answers_and_says_whether_they_meet_the_bar()
    {
        var c = Cases.First(static c => c.File.Kind == "clean");
        Write(c.Id, new { summary = "Nothing to report.", findings = Array.Empty<object>() });
        var report = Path.Combine(_answers, "report.json");

        Assert.Equal(0, await Program.Main(["--cases", CasesFolder, "--case", c.Id, "--answers", _answers, "--report", report]));
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(report));
        Assert.True(json.RootElement.GetProperty("totals").GetProperty("meetsBar").GetBoolean());
        Assert.Equal(2, await Program.Main(["--cases", CasesFolder]));
        Assert.Equal(2, await Program.Main(["--answers", _answers, "--min-confidence", "120"]));
        Assert.Equal(2, await Program.Main(["--cases", CasesFolder, "--answers", Path.Combine(_answers, "mistyped")]));
        Assert.Throws<DirectoryNotFoundException>(() => new RecordedReviewer(Path.Combine(_answers, "mistyped")));
        Assert.Equal(2, await Program.Main(["--answers", _answers, "--model", "claude-sonnet-5-5"]));
        Assert.Equal(2, await Program.Main(["--model", "claude-sonnet-5-5", "--effort", "extreme"]));
        Assert.Equal(2, await Program.Main(["--answers", _answers, "--recheck", _answers]));
        Assert.Equal(2, await Program.Main(["--cases", CasesFolder, "--case", c.Id, "--model", "claude-sonnet-5-5", "--recheck", _answers]));
    }

    [Fact]
    public async Task A_model_run_saves_its_answers_for_scoring_again_and_adds_up_the_cost()
    {
        var c = Cases.First(static c => c.File.Kind == "clean");
        var api = new FakeMessagesApi(static _ => (System.Net.HttpStatusCode.OK, JsonSerializer.Serialize(new
        {
            id = "msg_1",
            type = "message",
            role = "assistant",
            model = "claude-sonnet-5-5",
            stop_reason = "end_turn",
            stop_sequence = (string?)null,
            content = new[] { new { type = "text", text = "{\"summary\": \"A rename.\", \"findings\": []}" } },
            usage = new { input_tokens = 1000, output_tokens = 100 },
        })));
        var client = new Anthropic.AnthropicClient { ApiKey = "test-key", BaseUrl = "http://messages.test", HttpClient = new System.Net.Http.HttpClient(api), MaxRetries = 0 };
        var saved = Path.Combine(_answers, "saved");

        var scores = await new EvalRunner(new ModelReviewer(client, new Branchyard.Reviews.Worker.ClaudeReviewerOptions(SecondLook: false), saved)).RunAsync([c], CancellationToken.None);
        var again = await new EvalRunner(new RecordedReviewer(saved)).RunAsync([c], CancellationToken.None);

        var totals = EvalTotals.Of(scores);
        Assert.Equal((1100L, 0.003m, true), (totals.InputTokens + totals.OutputTokens, totals.CostUsd, totals.MeetsBar));
        Assert.Contains("A rename.", await File.ReadAllTextAsync(Path.Combine(saved, c.Id + ".json")), StringComparison.Ordinal);
        Assert.True(EvalTotals.Of(again).MeetsBar);
        Assert.Empty(ModelReviewer.Missing(saved, [c]));
        Assert.Equal([c.Id], ModelReviewer.Missing(_answers, [c]));
        var rechecked = await new EvalRunner(new ModelReviewer(client, new Branchyard.Reviews.Worker.ClaudeReviewerOptions(), recheck: saved)).RunAsync([c], CancellationToken.None);
        Assert.True(Assert.Single(rechecked).AnswerRead);
        Assert.Single(api.Requests); // no candidates, so the recheck asked nothing
        Assert.Contains("cost 0.00 USD", Report.Text("m", scores, totals), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_review_counts_as_unreadable_and_says_why()
    {
        var c = Cases.First(static c => c.File.Kind == "bug");
        var api = new FakeMessagesApi(static _ => (System.Net.HttpStatusCode.TooManyRequests, "{\"type\": \"error\", \"error\": {\"type\": \"rate_limit_error\", \"message\": \"slow down\"}}"));
        var client = new Anthropic.AnthropicClient { ApiKey = "test-key", BaseUrl = "http://messages.test", HttpClient = new System.Net.Http.HttpClient(api), MaxRetries = 0 };

        var score = await new EvalRunner(new ModelReviewer(client, new Branchyard.Reviews.Worker.ClaudeReviewerOptions(SecondLook: false))).RunOneAsync(c, CancellationToken.None);

        Assert.False(score.AnswerRead);
        Assert.StartsWith("rateLimited", score.Failure, StringComparison.Ordinal);
    }

    private void Write(string id, object answer) => File.WriteAllText(Path.Combine(_answers, id + ".json"), JsonSerializer.Serialize(answer));

    private static ReviewerFinding Finding(string file, int? start, int? end) => new(file, start, end, "warning", 0.9m, null, null, "t", "c", null, null, null);

    private static string Root()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "Branchyard.Reviews.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found.");
    }
}
