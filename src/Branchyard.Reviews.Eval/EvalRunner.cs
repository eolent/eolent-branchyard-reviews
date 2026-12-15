using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Application;
using Branchyard.Reviews.Worker;

namespace Branchyard.Reviews.Eval;

/// <summary>A reviewer under evaluation: it gets a case and the prompt the worker would send, and answers as the worker's reviewer does (a JSON object with summary and findings).</summary>
public interface IEvalReviewer
{
    /// <summary>A short name for the report (the model, or "recorded").</summary>
    string Name { get; }

    /// <summary>Reviews one case; null when it has no answer for it.</summary>
    Task<ReviewerReply?> ReviewAsync(EvalCase evalCase, BuiltPrompt prompt, CancellationToken cancellationToken);
}

/// <summary>Answers recorded earlier (a model's saved answers, or hand-written ones for tests): <c>&lt;folder&gt;/&lt;case id&gt;.json</c>, the answer object itself.</summary>
public sealed class RecordedReviewer : IEvalReviewer
{
    private readonly string _folder;

    /// <summary>Answers from <paramref name="folder"/>, which must exist (a mistyped folder is an error, not a run of unreadable answers).</summary>
    public RecordedReviewer(string folder)
    {
        _folder = Directory.Exists(folder) ? folder : throw new DirectoryNotFoundException($"No answers folder at {folder}.");
    }

    /// <summary>The cases that have no answer file in the folder.</summary>
    public IReadOnlyList<string> Missing(IEnumerable<EvalCase> cases) => [.. cases.Where(c => !File.Exists(Path.Combine(_folder, c.Id + ".json"))).Select(static c => c.Id)];

    /// <inheritdoc />
    public string Name => "recorded";

    /// <inheritdoc />
    public async Task<ReviewerReply?> ReviewAsync(EvalCase evalCase, BuiltPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(evalCase);
        var path = Path.Combine(_folder, evalCase.Id + ".json");
        if (!File.Exists(path))
        {
            return null;
        }

        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
        return new ReviewerReply(document.RootElement.Clone(), null);
    }
}

/// <summary>
/// Runs a reviewer over the cases and scores what the module would store: the answer goes through the API's reading and checks (X6, the confidence cut-off), and a finding in a file the change
/// does not touch is dropped too, as X6 requires once the change is known.
/// </summary>
public sealed class EvalRunner(IEvalReviewer reviewer, decimal minConfidence = 0.8m, int maxFindings = 50, int parallel = 1)
{
    /// <summary>Scores every case.</summary>
    public async Task<IReadOnlyList<CaseScore>> RunAsync(IReadOnlyList<EvalCase> cases, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cases);
        using var gate = new SemaphoreSlim(Math.Max(1, parallel));
        return await Task.WhenAll(cases.Select(async evalCase =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await RunOneAsync(evalCase, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);
    }

    /// <summary>Scores one case.</summary>
    public async Task<CaseScore> RunOneAsync(EvalCase evalCase, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(evalCase);
        ReviewerReply? reply;
        try
        {
            reply = await reviewer.ReviewAsync(evalCase, evalCase.FindPrompt(), cancellationToken).ConfigureAwait(false);
        }
        catch (ReviewerFailedException e)
        {
            return Scoring.Unreadable(evalCase) with { Usage = e.Usage, Failure = $"{e.ReasonCode}: {e.Message}" };
        }

        var answer = reply is null ? null : RunHandoff.Read(reply.Answer);
        if (answer is null)
        {
            return Scoring.Unreadable(evalCase) with { Usage = reply?.Usage, Failure = reply is null ? "no answer" : "the answer is not the expected JSON" };
        }

        var checkedFindings = FindingChecks.Check(answer.Findings, maxFindings, minConfidence);
        var touched = evalCase.Changed.Select(static c => Scoring.Normal(c.Path)).ToHashSet(StringComparer.Ordinal);
        var inChange = checkedFindings.Kept.Where(f => touched.Contains(Scoring.Normal(f.File))).ToList();
        return Scoring.Score(evalCase, inChange, checkedFindings.Dropped + checkedFindings.Kept.Count - inChange.Count) with { Usage = reply!.Usage };
    }
}
