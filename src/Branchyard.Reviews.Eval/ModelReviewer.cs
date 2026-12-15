using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Anthropic;
using Branchyard.Reviews.Worker;

namespace Branchyard.Reviews.Eval;

/// <summary>
/// The LLM reviewer itself, run on a case: both passes of <see cref="ClaudeReviewer"/>, with the read-only tools over the case's <c>repo/</c>. Every call costs money. With
/// <paramref name="saveAnswers"/> each answer is written to <c>&lt;folder&gt;/&lt;case id&gt;.json</c>, so the run can be scored again with <c>--answers</c> without calling the model.
/// </summary>
public sealed class ModelReviewer(AnthropicClient client, ClaudeReviewerOptions options, string? saveAnswers = null, TextWriter? log = null) : IEvalReviewer
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private readonly ClaudeReviewer _reviewer = new(client, options);

    /// <inheritdoc />
    public string Name => $"{options.Model} (effort {options.Effort})";

    /// <inheritdoc />
    public async Task<ReviewerReply?> ReviewAsync(EvalCase evalCase, BuiltPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(evalCase);
        var review = await _reviewer.ReviewAsync(evalCase.PromptPullRequest, prompt, new RepositoryTools(evalCase.RepositoryDirectory), cancellationToken).ConfigureAwait(false);
        if (log is not null)
        {
            await log.WriteLineAsync(
                string.Create(CultureInfo.InvariantCulture, $"{evalCase.Id}: {review.Candidates} candidates, {review.DroppedByCheck} dropped by the check, {review.LeftOut} left out, {review.ToolCalls} tool calls, ${review.Reply.Usage?.CostUsd}"))
                .ConfigureAwait(false);
        }

        if (saveAnswers is not null)
        {
            Directory.CreateDirectory(saveAnswers);
            await File.WriteAllTextAsync(Path.Combine(saveAnswers, evalCase.Id + ".json"), JsonSerializer.Serialize(review.Reply.Answer, Indented), cancellationToken).ConfigureAwait(false);
        }

        return review.Reply;
    }
}
