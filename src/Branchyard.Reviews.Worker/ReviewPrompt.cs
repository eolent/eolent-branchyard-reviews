using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Branchyard.Reviews.Worker;

/// <summary>The pull request as the prompt shows it (its intent and where it goes). Every text is untrusted.</summary>
public sealed record PromptPullRequest(string Repository, int Number, string Title, string? Description, string SourceBranch, string TargetBranch, string HeadCommit);

/// <summary>The change: the changed files (<c>git diff --name-status</c>) and the unified diff, which may have been cut to fit.</summary>
public sealed record PromptChange(string NameStatus, string Diff, bool DiffTruncated);

/// <summary>
/// The instructions and rules of the repository, read from the <b>target branch</b>, never from the pull request's head (PRD X5): the three keys of <c>.reviewbot.yaml</c> the module reads,
/// and <c>AGENTS.md</c> and <c>CLAUDE.md</c> as repository rules (plan decision D4).
/// </summary>
public sealed record RepositoryGuidance(string? PreReview = null, string? PostReview = null, string? CustomSuggestions = null, string? AgentsMd = null, string? ClaudeMd = null);

/// <summary>An open finding of the previous review of the pull request (another round, R2).</summary>
public sealed record OpenFinding(string File, int? StartLine, string Title, string Comment);

/// <summary>A candidate of the find pass, as the check pass gets it.</summary>
public sealed record CandidateFinding(string File, int? StartLine, int? EndLine, string Severity, decimal? Confidence, string? Type, string? Category, string Title, string Comment, string? Evidence);

/// <summary>A prompt ready to send: the system text (ours), the user message (the data, in tagged blocks) and what the run should note (a rules file that was cut).</summary>
public sealed record BuiltPrompt(string System, string User, IReadOnlyList<string> Notes);

/// <summary>
/// The prompts of the LLM reviewer (docs/plans/review-prompt.md): the find pass and the check pass. The system texts are the module's own and fixed; everything that comes from the pull request
/// or the repository goes into the user message, each part in a tagged block whose closing tag cannot occur inside it, with the invisible characters that hide text from a reader removed.
/// </summary>
public static class ReviewPrompt
{
    /// <summary>The version of the prompt texts, recorded on each run (plan decision D5). Raise it with every change of a prompt file.</summary>
    public const string Version = "reviews-prompt/2";

    /// <summary>The longest a repository rules file (<c>AGENTS.md</c>, <c>CLAUDE.md</c>) may be in the prompt, in characters; a longer one is cut and the run notes it.</summary>
    public const int MaxRulesLength = 16_000;

    /// <summary>The longest one repository instruction of <c>.reviewbot.yaml</c> may be, in characters.</summary>
    public const int MaxInstructionLength = 8_000;

    private static readonly Lazy<string> FindText = new(() => Resource("find.md"));
    private static readonly Lazy<string> SecondLookText = new(() => Resource("second-look.md"));
    private static readonly Lazy<string> CheckText = new(() => Resource("check.md"));

    /// <summary>The prompt of the find pass.</summary>
    public static BuiltPrompt Find(PromptPullRequest pullRequest, PromptChange change, RepositoryGuidance? guidance = null, IReadOnlyList<OpenFinding>? openFindings = null)
    {
        ArgumentNullException.ThrowIfNull(pullRequest);
        ArgumentNullException.ThrowIfNull(change);
        var notes = new List<string>();
        var user = new StringBuilder();
        Block(user, "pull-request", PullRequestText(pullRequest));

        var index = new StringBuilder();
        if (change.DiffTruncated)
        {
            index.Append("The diff below is cut: it does not hold every change. Read a file before reporting anything in it.\n\n");
        }

        index.Append(change.NameStatus.Trim());
        Block(user, "change-index", index.ToString());
        Block(user, "diff", change.Diff);

        if (guidance is not null)
        {
            var instructions = new StringBuilder();
            Part(instructions, "Before the review", Cut(guidance.PreReview, MaxInstructionLength, ".reviewbot.yaml prePrReviewPrompt", notes));
            Part(instructions, "Checks to make", Cut(guidance.CustomSuggestions, MaxInstructionLength, ".reviewbot.yaml customSuggestions", notes));
            Part(instructions, "After the review", Cut(guidance.PostReview, MaxInstructionLength, ".reviewbot.yaml postPrReviewPrompt", notes));
            Block(user, "repository-instructions", instructions.ToString());

            var rules = new StringBuilder();
            Part(rules, "AGENTS.md", Cut(guidance.AgentsMd, MaxRulesLength, "AGENTS.md", notes));
            Part(rules, "CLAUDE.md", Cut(guidance.ClaudeMd, MaxRulesLength, "CLAUDE.md", notes));
            Block(user, "repository-rules", rules.ToString());
        }

        if (openFindings is { Count: > 0 })
        {
            var open = new StringBuilder();
            foreach (var f in openFindings)
            {
                open.Append("- ").Append(f.File);
                if (f.StartLine is { } line)
                {
                    open.Append(':').Append(line.ToString(CultureInfo.InvariantCulture));
                }

                open.Append(" | ").Append(OneLine(f.Title)).Append('\n').Append("  ").Append(OneLine(f.Comment)).Append('\n');
            }

            Block(user, "open-findings", open.ToString());
        }

        return new BuiltPrompt(FindText.Value, user.ToString(), notes);
    }

    /// <summary>What the second find session gets after the same user message as the first: what to look for, and what the first one reported, so that nothing is reported twice.</summary>
    public static string SecondLook(IReadOnlyList<CandidateFinding> reported)
    {
        ArgumentNullException.ThrowIfNull(reported);
        var list = new StringBuilder();
        foreach (var f in reported)
        {
            list.Append("- ").Append(OneLine(f.File)).Append(':').Append(Lines(f.StartLine, f.EndLine)).Append(" | ").Append(OneLine(f.Title)).Append('\n').Append("  ").Append(OneLine(f.Comment)).Append('\n');
        }

        var text = new StringBuilder();
        Block(text, "reported", list.Length == 0 ? "nothing" : list.ToString());
        return text.Append('\n').Append(SecondLookText.Value).ToString();
    }

    /// <summary>The prompt of the check pass for one candidate.</summary>
    public static BuiltPrompt Check(PromptPullRequest pullRequest, CandidateFinding candidate)
    {
        ArgumentNullException.ThrowIfNull(pullRequest);
        ArgumentNullException.ThrowIfNull(candidate);
        var user = new StringBuilder();
        Block(user, "pull-request", PullRequestText(pullRequest));
        var finding = new StringBuilder()
            .Append("file: ").Append(candidate.File).Append('\n')
            .Append("lines: ").Append(Lines(candidate.StartLine, candidate.EndLine)).Append('\n')
            .Append("severity: ").Append(candidate.Severity).Append('\n');
        if (candidate.Confidence is { } confidence)
        {
            finding.Append("confidence: ").Append(confidence.ToString("0.00", CultureInfo.InvariantCulture)).Append('\n');
        }

        Field(finding, "type", candidate.Type);
        Field(finding, "category", candidate.Category);
        finding.Append("title: ").Append(OneLine(candidate.Title)).Append('\n').Append("comment: ").Append(candidate.Comment).Append('\n');
        Field(finding, "evidence", candidate.Evidence);
        Block(user, "finding", finding.ToString());
        return new BuiltPrompt(CheckText.Value, user.ToString(), []);
    }

    /// <summary>
    /// The text without the characters that hide text from a person reading it but not from a model: zero-width characters, bidirectional controls, the byte order mark, invisible
    /// operators, the soft hyphen and the Unicode tag characters.
    /// </summary>
    public static string Visible(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (!IsHidden(rune.Value))
            {
                result.Append(rune.ToString());
            }
        }

        return result.ToString();
    }

    private static bool IsHidden(int c)
        => c is 0x00AD or 0x061C or 0x180E or 0xFEFF
            || (c >= 0x200B && c <= 0x200F)
            || (c >= 0x202A && c <= 0x202E)
            || (c >= 0x2060 && c <= 0x2064)
            || (c >= 0x2066 && c <= 0x2069)
            || (c >= 0xE0000 && c <= 0xE007F);

    private static string PullRequestText(PromptPullRequest pr)
    {
        var text = new StringBuilder()
            .Append("repository: ").Append(pr.Repository).Append('\n')
            .Append("number: ").Append(pr.Number.ToString(CultureInfo.InvariantCulture)).Append('\n')
            .Append("title: ").Append(OneLine(pr.Title)).Append('\n')
            .Append("branches: ").Append(pr.SourceBranch).Append(" -> ").Append(pr.TargetBranch).Append('\n')
            .Append("head: ").Append(pr.HeadCommit).Append('\n');
        if (!string.IsNullOrWhiteSpace(pr.Description))
        {
            text.Append("description:\n").Append(pr.Description.Trim()).Append('\n');
        }

        return text.ToString();
    }

    // A tagged block: the text is made visible, and anything that would close (or open) a block of the same name inside it is broken, so the data cannot end its own block.
    private static void Block(StringBuilder user, string name, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        // Only a whole tag of the block ("<diff>", "</ diff >"; not "<DiffModel>" nor "count < diff") is broken, so the code in the block stays exactly as it is.
        var safe = Regex.Replace(Visible(text.Trim()), "<(/?)(?=\\s*" + Regex.Escape(name) + "\\s*>)", @"<\$1", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));
        if (user.Length > 0)
        {
            user.Append('\n');
        }

        user.Append('<').Append(name).Append(">\n").Append(safe).Append("\n</").Append(name).Append(">\n");
    }

    private static void Part(StringBuilder text, string heading, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (text.Length > 0)
        {
            text.Append('\n');
        }

        text.Append("## ").Append(heading).Append('\n').Append(value.Trim()).Append('\n');
    }

    private static void Field(StringBuilder text, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            text.Append(name).Append(": ").Append(value.Trim()).Append('\n');
        }
    }

    private static string? Cut(string? value, int max, string what, List<string> notes)
    {
        if (value is null || value.Length <= max)
        {
            return value;
        }

        notes.Add(string.Create(CultureInfo.InvariantCulture, $"{what} was cut to {max} characters."));
        return value[..max];
    }

    private static string Lines(int? start, int? end)
        => start is null ? "whole file" : end is null || end == start ? start.Value.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{start}-{end}");

    private static string OneLine(string text) => text.ReplaceLineEndings(" ").Trim();

    private static string Resource(string name)
    {
        using var stream = typeof(ReviewPrompt).Assembly.GetManifestResourceStream("Branchyard.Reviews.Worker.Prompts." + name)
            ?? throw new InvalidOperationException($"The prompt {name} is not in the worker.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Trim() + "\n";
    }
}
