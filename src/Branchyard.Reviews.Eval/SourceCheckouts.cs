using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Branchyard.Reviews.Eval;

/// <summary>
/// Where a case from a real pull request gets its code: a public GitHub repository (<c>owner/name</c>), the commit the change starts from (the merge base) and the commit that was reviewed.
/// </summary>
public sealed record CaseSource(string Repository, int PullRequest, string Base, string Head);

/// <summary>
/// Fetches the two commits of a <see cref="CaseSource"/> with <c>git</c> into a cache folder (not committed), so a case of a real pull request holds no copy of the repository. Nothing of the
/// fetched repository runs: its files are checked out without hooks and only read.
/// </summary>
public sealed partial class SourceCheckouts(string cacheFolder, Func<string, string>? remote = null)
{
    private readonly Func<string, string> _remote = remote ?? (static repository => $"https://github.com/{repository}.git");

    /// <summary>The folder with the files at the head, the diff from base to head, and the base's <c>AGENTS.md</c> and <c>CLAUDE.md</c> (D4; null when absent).</summary>
    public (string Directory, string Diff, string? AgentsMd, string? ClaudeMd) Get(CaseSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!RepositoryName().IsMatch(source.Repository) || !CommitId().IsMatch(source.Base) || !CommitId().IsMatch(source.Head))
        {
            throw new InvalidDataException("A source needs a repository as owner/name and full commit ids.");
        }

        var name = source.Repository.Replace('/', '_');
        var git = Path.GetFullPath(Path.Combine(cacheFolder, name + ".git"));
        if (!Directory.Exists(git))
        {
            Directory.CreateDirectory(git);
            Git(git, "init", "--quiet", "--bare");
        }

        if (!Has(git, source.Base) || !Has(git, source.Head))
        {
            Git(git, "fetch", "--quiet", "--depth", "1", "--no-tags", _remote(source.Repository), source.Base, source.Head);
        }

        var files = Path.GetFullPath(Path.Combine(cacheFolder, name, source.Head));
        if (!Directory.Exists(files))
        {
            // Into a folder of its own first: an interrupted checkout must not pass for a complete one.
            var partial = files + ".partial";
            if (Directory.Exists(partial))
            {
                Directory.Delete(partial, recursive: true);
            }

            Directory.CreateDirectory(partial);
            Git(git, $"--work-tree={partial}", "checkout", "--quiet", "--force", source.Head, "--", ".");
            Directory.Move(partial, files);
        }

        return (files, Git(git, "diff", "--no-color", "--no-ext-diff", "--no-textconv", "--find-renames", "--src-prefix=a/", "--dst-prefix=b/", source.Base, source.Head),
            Show(git, source.Base, "AGENTS.md"), Show(git, source.Base, "CLAUDE.md"));
    }

    private static bool Has(string git, string commit) => Run(git, ["cat-file", "-e", commit + "^{commit}"]).ExitCode == 0;

    private static string? Show(string git, string commit, string path)
    {
        var (exitCode, output, _) = Run(git, ["show", $"{commit}:{path}"]);
        return exitCode == 0 ? output : null;
    }

    private static string Git(string git, params string[] arguments)
    {
        var (exitCode, output, error) = Run(git, arguments);
        return exitCode == 0 ? output : throw new InvalidOperationException($"git {arguments.First(static a => !a.StartsWith('-'))} failed: {error.Trim()}");
    }

    private static (int ExitCode, string Output, string Error) Run(string git, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in (string[])[$"--git-dir={git}", "-c", "core.hooksPath=/dev/null", "-c", "core.autocrlf=false", "-c", "core.quotePath=false", .. arguments])
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("git did not start.");
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error.GetAwaiter().GetResult());
    }

    [GeneratedRegex("^[A-Za-z0-9-]+/[A-Za-z0-9_-][A-Za-z0-9._-]*$")]
    private static partial Regex RepositoryName();

    [GeneratedRegex("^[0-9a-f]{40}$")]
    private static partial Regex CommitId();
}
