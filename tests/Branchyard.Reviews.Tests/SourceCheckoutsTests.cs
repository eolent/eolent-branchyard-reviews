using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Eval;

namespace Branchyard.Reviews.Tests;

/// <summary>The cases from real pull requests: their shape (no network needed), and the checkout, against a repository made here.</summary>
[Trait("requirement", "D6")]
public sealed class SourceCheckoutsTests : IDisposable
{
    private static readonly string RealFolder = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "eval", "real");

    private readonly string _root = Directory.CreateTempSubdirectory("sources-").FullName;

    public void Dispose()
    {
        // git writes its objects read-only.
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Every_real_case_names_a_public_repository_two_commits_and_what_it_expects()
    {
        var folders = Directory.GetDirectories(RealFolder);
        Assert.NotEmpty(folders);
        foreach (var folder in folders)
        {
            var id = Path.GetFileName(folder);
            var file = EvalCases.ReadFile(folder);
            Assert.True(file.Source is { PullRequest: > 0, Base.Length: 40, Head.Length: 40 } source && source.Repository.StartsWith("eolent/", StringComparison.Ordinal), id);
            Assert.True(file.Kind is "bug" ? file.Expected.Count > 0 : file.Kind is "clean" && file.Expected.Count == 0, id);
            Assert.False(string.IsNullOrWhiteSpace(file.About) || string.IsNullOrWhiteSpace(file.PullRequest.Title), id);
            Assert.All(file.Expected.Concat(file.Accepted), e => Assert.True(e.StartLine >= 1 && e.EndLine >= e.StartLine && e.Severity is "critical" or "warning" or "info", id));
        }
    }

    [Fact]
    public async Task A_real_case_gets_its_files_diff_and_target_branch_rules_from_the_two_commits()
    {
        var (origin, first, second) = Origin();
        var cases = Cases(first, second, "./App.cs");

        var one = Assert.Single(EvalCases.Load(cases, checkouts: new SourceCheckouts(Path.Combine(_root, "cache"), _ => origin)));

        Assert.Equal("line 1\nline two\n", await File.ReadAllTextAsync(Path.Combine(one.RepositoryDirectory, "src", "App.cs")));
        Assert.Equal([("M", "AGENTS.md"), ("M", "src/App.cs")], one.Changed);
        Assert.Contains("+line two", one.Diff, StringComparison.Ordinal);
        Assert.Equal("src/App.cs", Assert.Single(one.File.Expected).File);

        // The rules come from the commit the change starts from: a pull request does not change the rules it is reviewed by.
        Assert.Equal("old rules\n", one.Guidance?.AgentsMd);
        Assert.Null(one.Guidance?.ClaudeMd);

        // The prompt does not name the public repository: a model may remember the fix.
        Assert.DoesNotContain("eolent/app", one.FindPrompt().User, StringComparison.Ordinal);

        // The second time nothing is fetched: the repository is gone.
        Assert.Single(EvalCases.Load(cases, checkouts: new SourceCheckouts(Path.Combine(_root, "cache"), static _ => "/does/not/exist")));
    }

    [Theory]
    [InlineData("eolent/app", "main")]
    [InlineData("eolent/app", "--upload-pack=touch")]
    [InlineData("../app", "0123456789012345678901234567890123456789")]
    [InlineData("--config/app", "0123456789012345678901234567890123456789 ")]
    public void Only_a_repository_name_and_full_commit_ids_reach_git(string repository, string commit) =>
        Assert.Throws<InvalidDataException>(() => new SourceCheckouts(Path.Combine(_root, "cache")).Get(new CaseSource(repository, 1, commit, commit)));

    [Fact]
    public void An_expected_file_the_change_does_not_touch_is_refused()
    {
        var (origin, first, second) = Origin();
        Assert.Contains("Other.cs", Assert.Throws<InvalidDataException>(() => EvalCases.Load(Cases(first, second, "Other.cs"), checkouts: new SourceCheckouts(Path.Combine(_root, "cache"), _ => origin))).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_accepted_finding_counts_neither_way_and_cases_run_in_parallel_keep_their_order()
    {
        var (origin, first, second) = Origin();
        var loaded = EvalCases.Load(Cases(first, second, "App.cs"), checkouts: new SourceCheckouts(Path.Combine(_root, "cache"), _ => origin))[0];
        var accepting = loaded with { File = loaded.File with { Accepted = loaded.File.Expected, Expected = [] } };

        foreach (var id in (string[])["a", "b", "c"])
        {
            await File.WriteAllTextAsync(Path.Combine(_root, id + ".json"), """
                { "summary": "s", "findings": [ { "file": "src/App.cs", "startLine": 2, "endLine": 2, "severity": "warning", "type": "bug", "title": "t", "comment": "c", "confidence": 0.9 } ] }
                """);
        }

        var scores = await new EvalRunner(new RecordedReviewer(_root), parallel: 2).RunAsync([accepting with { Id = "a" }, loaded with { Id = "b" }, accepting with { Id = "c" }], CancellationToken.None);

        Assert.Equal(["a", "b", "c"], scores.Select(static s => s.Id));
        Assert.Equal([(0, 0, 1), (1, 0, 0), (0, 0, 1)], scores.Select(static s => (s.Found, s.Extra, s.Accepted)));
        Assert.Equal(2, EvalTotals.Of(scores).Accepted);
    }

    private string Cases(string first, string second, string file)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "cases", "real-one")).FullName;
        File.WriteAllText(Path.Combine(folder, "case.json"), $$"""
            { "kind": "bug", "about": "x", "source": { "repository": "eolent/app", "pullRequest": 7, "base": "{{first}}", "head": "{{second}}" },
              "pullRequest": { "title": "t", "description": null, "sourceBranch": "f", "targetBranch": "main" },
              "expected": [ { "file": "{{file}}", "startLine": 2, "endLine": 2, "severity": "warning" } ] }
            """);
        return Path.Combine(_root, "cases");
    }

    private (string Origin, string First, string Second) Origin()
    {
        var origin = Directory.CreateDirectory(Path.Combine(_root, "origin")).FullName;
        Git(origin, "init", "--quiet");
        Git(origin, "config", "uploadpack.allowAnySHA1InWant", "true");
        return (origin, Commit("old rules\n", "line 1\nline 2\n"), Commit("new rules\n", "line 1\nline two\n"));

        string Commit(string rules, string code)
        {
            Directory.CreateDirectory(Path.Combine(origin, "src"));
            File.WriteAllText(Path.Combine(origin, "AGENTS.md"), rules);
            File.WriteAllText(Path.Combine(origin, "src", "App.cs"), code);
            Git(origin, "add", "-A");
            Git(origin, "-c", "user.name=t", "-c", "user.email=t@example.test", "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "c");
            return Git(origin, "rev-parse", "HEAD").Trim();
        }
    }

    private static string Git(string folder, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("git", (string[])["-c", "core.autocrlf=false", .. arguments]) { WorkingDirectory = folder, RedirectStandardOutput = true })!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output;
    }
}
