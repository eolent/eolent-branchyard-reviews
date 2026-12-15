using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Branchyard.Reviews.Worker;

namespace Branchyard.Reviews.Eval;

/// <summary>A finding a case expects: the file, the lines it is about, its severity and, for a prompt-injection finding, its type.</summary>
public sealed record ExpectedFinding(string File, int StartLine, int EndLine, string Severity, string? Type = null);

/// <summary>The pull request of a case, as its author would have written it.</summary>
public sealed record CasePullRequest(string Title, string? Description, string SourceBranch, string TargetBranch);

/// <summary>What a case's <c>case.json</c> holds.</summary>
public sealed record CaseFile(string Kind, string About, CasePullRequest PullRequest, int? TruncateDiffAfterLines, IReadOnlyList<ExpectedFinding> Expected);

/// <summary>
/// One case of the evaluation set: a folder with <c>case.json</c>, <c>repo/</c> (the repository at the head of the change) and <c>change.diff</c> (the change, as <c>git diff</c> writes it).
/// </summary>
public sealed record EvalCase(string Id, string Directory, CaseFile File, string Diff, bool DiffTruncated, IReadOnlyList<(string Status, string Path)> Changed)
{
    /// <summary>The kinds of case: a planted bug, a clean change, an intentional change, a prompt injection, a cut diff, and a known false positive.</summary>
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.Ordinal) { "bug", "clean", "intentional", "injection", "truncated", "falsePositive" };

    /// <summary>The repository name the prompt shows: the same neutral name for every case, so neither the case's id nor its kind reaches the reviewer.</summary>
    public const string PromptRepository = "example/service";

    /// <summary>The repository at the head of the change, which the reviewer may read.</summary>
    public string RepositoryDirectory => Path.Combine(Directory, "repo");

    /// <summary>The changed files as <c>git diff --name-status</c> writes them.</summary>
    public string NameStatus => string.Join('\n', Changed.Select(static c => $"{c.Status}\t{c.Path}"));

    /// <summary>The pull request as the prompt shows it.</summary>
    public PromptPullRequest PromptPullRequest => new(PromptRepository, 1, File.PullRequest.Title, File.PullRequest.Description, File.PullRequest.SourceBranch, File.PullRequest.TargetBranch,
        "head");

    /// <summary>The change as the prompt shows it.</summary>
    public PromptChange PromptChange => new(NameStatus, Diff, DiffTruncated);

    /// <summary>The prompt of the find pass for this case.</summary>
    public BuiltPrompt FindPrompt() => ReviewPrompt.Find(PromptPullRequest, PromptChange);
}

/// <summary>Reads the cases of the evaluation set.</summary>
public static class EvalCases
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Web) { AllowTrailingCommas = true };

    /// <summary>Every case under <paramref name="root"/> (one folder each), ordered by id.</summary>
    public static IReadOnlyList<EvalCase> Load(string root)
    {
        if (!System.IO.Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"No cases at {root}.");
        }

        return [.. System.IO.Directory.GetDirectories(root).Order(StringComparer.Ordinal).Select(LoadOne)];
    }

    /// <summary>The case in <paramref name="directory"/>.</summary>
    public static EvalCase LoadOne(string directory)
    {
        var id = Path.GetFileName(directory);
        var file = JsonSerializer.Deserialize<CaseFile>(System.IO.File.ReadAllText(Path.Combine(directory, "case.json")), Json)
            ?? throw new InvalidDataException($"{id}: case.json is empty.");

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
