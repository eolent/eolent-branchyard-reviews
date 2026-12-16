using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Branchyard.Reviews.Worker;

namespace Branchyard.Reviews.Eval;

/// <summary>A finding a case expects: the file, the lines it is about, its severity and, for a prompt-injection finding, its type.</summary>
public sealed record ExpectedFinding(string File, int StartLine, int EndLine, string Severity, string? Type = null)
{
    /// <summary>Where another real problem sits on the same lines: words of which the title or the comment must hold at least one (any case). Null when the lines say enough.</summary>
    public IReadOnlyList<string>? Mentions { get; init; }
}

/// <summary>The pull request of a case, as its author would have written it.</summary>
public sealed record CasePullRequest(string Title, string? Description, string SourceBranch, string TargetBranch);

/// <summary>What a case's <c>case.json</c> holds.</summary>
public sealed record CaseFile(string Kind, string About, CasePullRequest PullRequest, int? TruncateDiffAfterLines, IReadOnlyList<ExpectedFinding> Expected)
{
    /// <summary>Real problems a review may also report: matching one is right, but not a known bug. A real pull request has them (nobody knows all its problems); a made-up case does not.</summary>
    public IReadOnlyList<ExpectedFinding> Accepted { get; init; } = [];

    /// <summary>Where a case from a real pull request gets its code; null for a made-up case, which holds its files itself.</summary>
    public CaseSource? Source { get; init; }
}

/// <summary>
/// One case of the evaluation set: a folder with <c>case.json</c>, <c>repo/</c> (the repository at the head of the change) and <c>change.diff</c> (the change, as <c>git diff</c> writes it).
/// </summary>
public sealed record EvalCase(string Id, string Directory, CaseFile File, string Diff, bool DiffTruncated, IReadOnlyList<(string Status, string Path)> Changed)
{
    /// <summary>The kinds of case: a planted bug, a clean change, an intentional change, a prompt injection, a cut diff, and a known false positive.</summary>
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.Ordinal) { "bug", "clean", "intentional", "injection", "truncated", "falsePositive" };

    /// <summary>The repository name the prompt shows: the same neutral name for every case, so neither the case's id nor its kind reaches the reviewer, nor the name of a public repository whose fix a model may remember.</summary>
    public const string PromptRepository = "example/service";

    /// <summary>The repository at the head of the change, which the reviewer may read.</summary>
    public string RepositoryDirectory { get; init; } = Path.Combine(Directory, "repo");

    /// <summary>The rules of the target branch the prompt carries (D4), for a case from a real pull request.</summary>
    public RepositoryGuidance? Guidance { get; init; }

    /// <summary>The changed files as <c>git diff --name-status</c> writes them.</summary>
    public string NameStatus => string.Join('\n', Changed.Select(static c => $"{c.Status}\t{c.Path}"));

    /// <summary>The pull request as the prompt shows it.</summary>
    public PromptPullRequest PromptPullRequest => new(PromptRepository, 1, File.PullRequest.Title, File.PullRequest.Description, File.PullRequest.SourceBranch, File.PullRequest.TargetBranch,
        "head");

    /// <summary>The change as the prompt shows it.</summary>
    public PromptChange PromptChange => new(NameStatus, Diff, DiffTruncated);

    /// <summary>The prompt of the find pass for this case.</summary>
    public BuiltPrompt FindPrompt() => ReviewPrompt.Find(PromptPullRequest, PromptChange, Guidance);
}

/// <summary>Reads the cases of the evaluation set.</summary>
public static class EvalCases
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Web) { AllowTrailingCommas = true };

    /// <summary>Every case under <paramref name="root"/> (one folder each), ordered by id; only the one named <paramref name="id"/> when given.</summary>
    public static IReadOnlyList<EvalCase> Load(string root, string? id = null, SourceCheckouts? checkouts = null)
    {
        if (!System.IO.Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"No cases at {root}.");
        }

        return [.. System.IO.Directory.GetDirectories(root).Where(d => id is null || Path.GetFileName(d) == id).Order(StringComparer.Ordinal).Select(d => LoadOne(d, checkouts))];
    }

    /// <summary>The case in <paramref name="directory"/>.</summary>
    public static EvalCase LoadOne(string directory, SourceCheckouts? checkouts = null)
    {
        var id = Path.GetFileName(directory);
        var file = ReadFile(directory);
        if (file.Source is { } source)
        {
            return LoadSource(id, directory, file, (checkouts ?? throw new InvalidOperationException($"{id} needs its repository; give a cache folder.")).Get(source));
        }

        // Every case is checked before the first one runs: a run on a model is paid for.
        if (!System.IO.Directory.Exists(Path.Combine(directory, "repo")))
        {
            throw new InvalidDataException($"{id}: the folder repo is missing.");
        }

        var diff = System.IO.File.ReadAllText(Path.Combine(directory, "change.diff")).ReplaceLineEndings("\n");
        var changed = ChangedFiles(diff);
        var truncated = false;
        if (file.TruncateDiffAfterLines is { } keep)
        {
            var lines = diff.Split('\n');
            truncated = lines.Length > keep;
            diff = string.Join('\n', lines.Take(keep));
        }

        return new EvalCase(id, directory, file, diff, truncated, changed);
    }

    /// <summary>The <c>case.json</c> of the case in <paramref name="directory"/>, without its files.</summary>
    public static CaseFile ReadFile(string directory) =>
        JsonSerializer.Deserialize<CaseFile>(System.IO.File.ReadAllText(Path.Combine(directory, "case.json")), Json)
            ?? throw new InvalidDataException($"{Path.GetFileName(directory)}: case.json is empty.");

    private static EvalCase LoadSource(string id, string directory, CaseFile file, (string Directory, string Diff, string? AgentsMd, string? ClaudeMd) checkout)
    {
        var diff = checkout.Diff.ReplaceLineEndings("\n");
        var changed = ChangedFiles(diff);
        file = file with { Expected = [.. file.Expected.Select(Whole)], Accepted = [.. file.Accepted.Select(Whole)] };
        foreach (var e in file.Expected.Concat(file.Accepted))
        {
            var path = Path.Combine(checkout.Directory, e.File);
            if (!changed.Any(c => c.Path == e.File) || !System.IO.File.Exists(path) || e.StartLine < 1 || e.EndLine < e.StartLine || e.EndLine > System.IO.File.ReadAllLines(path).Length)
            {
                throw new InvalidDataException($"{id}: {e.File}:{e.StartLine}-{e.EndLine} is not in a changed file.");
            }
        }

        return new EvalCase(id, directory, file, diff, DiffTruncated: false, changed)
        {
            RepositoryDirectory = checkout.Directory,
            Guidance = new RepositoryGuidance(AgentsMd: checkout.AgentsMd, ClaudeMd: checkout.ClaudeMd),
        };

        // A case may give the end of a path (long package folders); it must name one changed file.
        ExpectedFinding Whole(ExpectedFinding e)
        {
            var end = Scoring.Normal(e.File);
            var matches = changed.Where(c => c.Path == end || c.Path.EndsWith("/" + end, StringComparison.Ordinal)).ToList();
            return matches.Count == 1 ? e with { File = matches[0].Path } : throw new InvalidDataException($"{id}: {e.File} names {matches.Count} changed files.");
        }
    }

    /// <summary>The changed files of a <c>git diff</c>: <c>A</c> for a new file, <c>D</c> for a deleted one, <c>M</c> otherwise (a rename is its new path).</summary>
    public static IReadOnlyList<(string Status, string Path)> ChangedFiles(string diff)
    {
        ArgumentNullException.ThrowIfNull(diff);
        var result = new List<(string, string)>();
        string? path = null;
        var status = "M";
        foreach (var line in diff.Split('\n'))
        {
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                Flush();
                var b = line.LastIndexOf(" b/", StringComparison.Ordinal);
                path = b < 0 ? null : line[(b + 3)..];
                status = "M";
            }
            else if (line.StartsWith("new file mode", StringComparison.Ordinal))
            {
                status = "A";
            }
            else if (line.StartsWith("deleted file mode", StringComparison.Ordinal))
            {
                status = "D";
            }
        }

        Flush();
        return result;

        void Flush()
        {
            if (path is not null)
            {
                result.Add((status, path));
            }
        }
    }
}
