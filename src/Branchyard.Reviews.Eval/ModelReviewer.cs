using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Anthropic;
using Branchyard.Reviews.Worker;

namespace Branchyard.Reviews.Eval;

/// <summary>
/// The LLM reviewer itself, run on a case: both passes of <see cref="ClaudeReviewer"/>, with the read-only tools over the case's <c>repo/</c>. Every call costs money. With
/// <paramref name="saveAnswers"/> each answer is written to <c>&lt;folder&gt;/&lt;case id&gt;.json</c>, so the run can be scored again with <c>--answers</c> without calling the model,
/// and every candidate with what became of it to <c>&lt;folder&gt;/candidates/&lt;case id&gt;.json</c>. With <paramref name="recheck"/>, such a folder of an earlier run, only the checks run, on that
/// run's candidates.
/// </summary>
public sealed class ModelReviewer(AnthropicClient client, ClaudeReviewerOptions options, string? saveAnswers = null, TextWriter? log = null, string? recheck = null) : IEvalReviewer
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private readonly ClaudeReviewer _reviewer = new(client, options);

    /// <inheritdoc />
    public string Name => $"{options.Model} (effort {options.Effort}{(recheck is null ? string.Empty : ", checks only")})";

    /// <summary>The cases that the earlier run has no candidates for.</summary>
    public static IReadOnlyList<string> Missing(string recheck, IEnumerable<EvalCase> cases) =>
        [.. cases.Where(c => !File.Exists(CandidatesFile(recheck, c.Id)) || !File.Exists(Path.Combine(recheck, c.Id + ".json"))).Select(static c => c.Id)];

    /// <inheritdoc />
    public async Task<ReviewerReply?> ReviewAsync(EvalCase evalCase, BuiltPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(evalCase);
        var tools = new RepositoryTools(evalCase.RepositoryDirectory);
        ClaudeReview review;
        if (recheck is null)
        {
            review = await _reviewer.ReviewAsync(evalCase.PromptPullRequest, prompt, tools, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var saved = JsonSerializer.Deserialize<List<CandidateOutcome>>(await File.ReadAllTextAsync(CandidatesFile(recheck, evalCase.Id), cancellationToken).ConfigureAwait(false))!;
            using var answer = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(recheck, evalCase.Id + ".json"), cancellationToken).ConfigureAwait(false));
            var summary = answer.RootElement.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            review = await _reviewer.RecheckAsync(evalCase.PromptPullRequest, summary, [.. saved.Select(static o => o.Candidate)], tools, cancellationToken).ConfigureAwait(false);
        }

        if (log is not null)
        {
            await log.WriteLineAsync(
                string.Create(CultureInfo.InvariantCulture, $"{evalCase.Id}: {review.Candidates} candidates, {review.DroppedByCheck} dropped by the check, {review.LeftOut} left out, {review.ToolCalls} tool calls, ${review.Reply.Usage?.CostUsd}"))
                .ConfigureAwait(false);
        }

        if (saveAnswers is not null)
        {
            var candidates = Directory.CreateDirectory(Path.Combine(saveAnswers, "candidates")).FullName;
            await File.WriteAllTextAsync(Path.Combine(candidates, evalCase.Id + ".json"), JsonSerializer.Serialize(review.Outcomes, Indented), cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(saveAnswers, evalCase.Id + ".json"), JsonSerializer.Serialize(review.Reply.Answer, Indented), cancellationToken).ConfigureAwait(false);
        }

        return review.Reply;
    }

    private static string CandidatesFile(string folder, string id) => Path.Combine(folder, "candidates", id + ".json");
}
