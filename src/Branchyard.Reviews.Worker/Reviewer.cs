using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Branchyard.Reviews.Worker;

/// <summary>What a reviewer used (X8): the model, the tokens, the cost and the version of its prompt (<see cref="ReviewPrompt.Version"/>; null for the fake reviewer, which has none).</summary>
public sealed record Usage(string? Model, int? InputTokens, int? OutputTokens, decimal? CostUsd, string? PromptVersion = null);

/// <summary>A reviewer's answer as it came, before any check: the API checks it (X6), the worker does not.</summary>
/// <param name="Answer">The answer, a JSON object with <c>summary</c> and <c>findings</c>.</param>
/// <param name="Usage">What the reviewer used.</param>
public sealed record ReviewerReply(JsonElement Answer, Usage? Usage);

/// <summary>The failure codes the API takes from a worker (the module's <c>ReasonCodes.IsWorkerFailure</c>); <c>stalled</c> is the reaper's own.</summary>
public static class WorkerFailureCodes
{
    /// <summary>The code of any other error of the reviewer.</summary>
    public const string ReviewerError = "reviewerError";

    private static readonly HashSet<string> Accepted = new(StringComparer.Ordinal)
    {
        "endpointUnreachable", "rateLimited", "credentialUnavailable", "cloneFailed", "invalidAnswer", ReviewerError,
    };

    /// <summary>The code as the API takes it: one it does not take (a typo, <c>stalled</c>) is reported as <see cref="ReviewerError"/>, so the run still ends now.</summary>
    public static string Reportable(string? code) => code is not null && Accepted.Contains(code) ? code : ReviewerError;
}

/// <summary>A reviewer failed in a way the worker reports with one of the failure codes of the ERD (for example <c>rateLimited</c>).</summary>
public sealed class ReviewerFailedException(string reasonCode, string message) : Exception(message)
{
    /// <summary>The failure code.</summary>
    public string ReasonCode { get; } = reasonCode;

    /// <summary>What the reviewer had used when it failed, when it knows.</summary>
    public Usage? Usage { get; init; }
}

/// <summary>Reviews one claimed run. The LLM reviewer (X3, X5) comes later; this build has the fake one.</summary>
public interface IReviewer
{
    /// <summary>Reviews the run; cancelled when the run is told to stop.</summary>
    Task<ReviewerReply> ReviewAsync(ClaimedRun run, CancellationToken cancellationToken);
}

/// <summary>
/// The fake reviewer of this build: it reads no code and calls no model. It answers one warning on <c>README.md</c> for every head, so a run goes the whole way through the worker, the hand-off
/// and the checks; tests give it other answers.
/// </summary>
public sealed class FakeReviewer(Func<ClaimedRun, ReviewerReply>? answer = null) : IReviewer
{
    /// <summary>The model name the fake reports.</summary>
    public const string Model = "fake";

    /// <inheritdoc />
    public Task<ReviewerReply> ReviewAsync(ClaimedRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(answer?.Invoke(run) ?? Default(run));
    }

    private static ReviewerReply Default(ClaimedRun run) => new(
        JsonSerializer.SerializeToElement(new
        {
            summary = $"The fake reviewer looked at {run.HeadCommit[..Math.Min(12, run.HeadCommit.Length)]}.",
            findings = new List<object>
            {
                new { file = "README.md", startLine = 1, endLine = 1, severity = "warning", title = "A finding of the fake reviewer", comment = "The fake reviewer reports this on every head." },
            },
        }),
        new Usage(Model, 0, 0, 0m));
}
