using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Domain;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Persistence;

namespace Branchyard.Reviews.Application;

/// <summary>One finding as the reviewer answered it, before the checks of X6: every field may be missing or wrong.</summary>
public sealed record ReviewerFinding(string? File, int? StartLine, int? EndLine, string? Severity, decimal? Confidence, string? Type, string? Category, string? Title, string? Comment,
    string? Evidence, string? Verification, string? SuggestedFix);

/// <summary>The reviewer's answer: a summary and the findings.</summary>
/// <remarks>A finding that could not be read (a field of the wrong type, not an object) is null in <see cref="Findings"/>; the checks of X6 drop and count it.</remarks>
public sealed record ReviewerAnswer(string? Summary, IReadOnlyList<ReviewerFinding?>? Findings);

/// <summary>What the reviewer used (X8).</summary>
public sealed record ReviewerUsage(string? Model, int? InputTokens, int? OutputTokens, decimal? CostUsd);

/// <summary>The findings of an answer that passed the checks of X6, in the order they are stored, and how many were dropped or left out.</summary>
public sealed record CheckedFindings(IReadOnlyList<ReviewerFinding> Kept, int Dropped, int OverLimit);

/// <summary>
/// The checks of X6 on a reviewer's answer: a finding without a file, a title or a comment, with a severity outside the set or with lines that make no sense is dropped; at most
/// <c>max</c> are kept, the most severe first, and the rest are counted as over the limit. The checks that need the change (lines outside the file, a file the change does not touch) come with
/// the clone (X3), which this build does not have.
/// </summary>
public static class FindingChecks
{
    /// <summary>The longest texts the table holds; a longer text is cut, not dropped.</summary>
    public static readonly (int File, int Title, int Comment, int Evidence, int Verification, int SuggestedFix, int Code) Limits = (500, 300, 4000, 4000, 2000, 8000, 50);

    /// <summary>Checks the findings of an answer.</summary>
    public static CheckedFindings Check(IReadOnlyList<ReviewerFinding?>? findings, int max)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
        var all = findings ?? [];
        var valid = all.Where(IsValid).Select(static f => f!).ToList();
        var ordered = valid
            .OrderBy(static f => (int)ParseSeverity(f.Severity)!.Value)
            .ThenBy(static f => f.File, StringComparer.Ordinal)
            .ThenBy(static f => f.StartLine ?? 0)
            .ToList();
        return new CheckedFindings([.. ordered.Take(max)], all.Count - valid.Count, Math.Max(0, ordered.Count - max));
    }

    /// <summary>The severity of a code (<c>critical</c>, <c>warning</c>, <c>info</c>, <c>nitpick</c>, any case), or null.</summary>
    public static Severity? ParseSeverity(string? code)
        => Enum.TryParse<Severity>(code, ignoreCase: true, out var severity) && Enum.IsDefined(severity) && !int.TryParse(code, out _) ? severity : null;

    private static bool IsValid(ReviewerFinding? f)
        => f is not null
            && !string.IsNullOrWhiteSpace(f.File) && !string.IsNullOrWhiteSpace(f.Title) && !string.IsNullOrWhiteSpace(f.Comment)
            && ParseSeverity(f.Severity) is not null
            && (f.StartLine, f.EndLine) switch
            {
                (null, null) => true,
                ({ } start, null) => start >= 1,
                ({ } start, { } end) => start >= 1 && end >= start,
                _ => false,
            };

    /// <summary>A text cut to the column's length, or null when blank.</summary>
    public static string? Cut(string? text, int max) => string.IsNullOrWhiteSpace(text) ? null : text.Length <= max ? text : text[..max];
}

/// <summary>Whether the API took the worker's report.</summary>
public enum HandoffResult
{
    /// <summary>The run ended as reported.</summary>
    Ended,

    /// <summary>The run is not running, or another worker claimed it: nothing changed (X7).</summary>
    NotClaimed,
}

/// <summary>
/// The hand-off of X7, in the API process: the worker reports a result, a failure or that it stopped, and the run's terminal state, its findings, the outcome of its head and its events are
/// written in one transaction. A report is taken only for a run that is <c>running</c> and claimed by the worker that sends it; a run that was told to stop ends as its stop reason says and its
/// result is discarded (R5).
/// </summary>
public sealed class RunHandoff
{
    private readonly IReviewRunStore _runs;
    private readonly IFindingStore _findings;
    private readonly RunResults _results;
    private readonly IReviewsConfiguration _configuration;
    private readonly IUnitOfWork _unit;
    private readonly IIdGenerator _ids;
    private readonly TimeProvider _time;

    /// <summary>Creates the service.</summary>
    public RunHandoff(IReviewRunStore runs, IFindingStore findings, RunResults results, IReviewsConfiguration configuration, IUnitOfWork unit, IIdGenerator ids, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(time);
        _runs = runs;
        _findings = findings;
        _results = results;
        _configuration = configuration;
        _unit = unit;
        _ids = ids;
        _time = time;
    }

    /// <summary>The worker's result: an answer that cannot be read fails the run (<c>invalidAnswer</c>); otherwise the run completes with the findings that pass X6.</summary>
    public async Task<HandoffResult> CompleteAsync(Guid runId, string worker, JsonElement answer, ReviewerUsage? usage, CancellationToken cancellationToken)
    {
        var run = await ClaimedAsync(runId, worker, cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            return HandoffResult.NotClaimed;
        }

        Record(run, usage);
        var now = _time.GetUtcNow();
        if (run.StopRequested)
        {
            run.EndStopped(now);
            await _results.RecordAsync(run, default, cancellationToken).ConfigureAwait(false);
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
            return HandoffResult.Ended;
        }

        var read = Read(answer);
        if (read is null)
        {
            run.Fail(ReasonCodes.InvalidAnswer, now);
            await _results.RecordAsync(run, default, cancellationToken).ConfigureAwait(false);
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
            return HandoffResult.Ended;
        }

        var max = await _configuration.GetMaxFindingsAsync(cancellationToken).ConfigureAwait(false);
        var checkedFindings = FindingChecks.Check(read.Findings, max);
        var ordinal = 0;
        foreach (var f in checkedFindings.Kept)
        {
            _findings.Add(new Finding
            {
                Id = _ids.NewId(),
                RunId = run.Id,
                Ordinal = ++ordinal,
                File = FindingChecks.Cut(f.File, FindingChecks.Limits.File)!,
                StartLine = f.StartLine,
                EndLine = f.StartLine is null ? null : f.EndLine ?? f.StartLine,
                Severity = FindingChecks.ParseSeverity(f.Severity)!.Value,
                Confidence = f.Confidence is >= 0 and <= 1 ? Math.Round(f.Confidence.Value, 2) : null,
                Type = FindingChecks.Cut(f.Type, FindingChecks.Limits.Code),
                Category = FindingChecks.Cut(f.Category, FindingChecks.Limits.Code),
                Title = FindingChecks.Cut(f.Title, FindingChecks.Limits.Title)!,
                Comment = FindingChecks.Cut(f.Comment, FindingChecks.Limits.Comment)!,
                Evidence = FindingChecks.Cut(f.Evidence, FindingChecks.Limits.Evidence),
                Verification = FindingChecks.Cut(f.Verification, FindingChecks.Limits.Verification),
                SuggestedFix = FindingChecks.Cut(f.SuggestedFix, FindingChecks.Limits.SuggestedFix),
                CreatedAt = now,
                UpdatedAt = now,
            });
        }

        run.Complete(FindingChecks.Cut(read.Summary, 4000), checkedFindings.Dropped, checkedFindings.OverLimit, now);
        var counts = new SeverityCounts(
            checkedFindings.Kept.Count(static f => FindingChecks.ParseSeverity(f.Severity) == Severity.Critical),
            checkedFindings.Kept.Count(static f => FindingChecks.ParseSeverity(f.Severity) == Severity.Warning),
            checkedFindings.Kept.Count(static f => FindingChecks.ParseSeverity(f.Severity) == Severity.Info),
            checkedFindings.Kept.Count(static f => FindingChecks.ParseSeverity(f.Severity) == Severity.Nitpick));
        await _results.RecordAsync(run, counts, cancellationToken).ConfigureAwait(false);
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return HandoffResult.Ended;
    }

    /// <summary>The worker's failure with one of the codes a worker may report (<see cref="ReasonCodes.IsWorkerFailure"/>); a run told to stop ends as its stop reason says.</summary>
    public async Task<HandoffResult> FailAsync(Guid runId, string worker, string reasonCode, ReviewerUsage? usage, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reasonCode) || !ReasonCodes.IsWorkerFailure(reasonCode))
        {
            throw EolentException.Of(ReviewErrors.UnknownFailure, 422, ("reasonCode", reasonCode ?? string.Empty));
        }

        var run = await ClaimedAsync(runId, worker, cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            return HandoffResult.NotClaimed;
        }

        Record(run, usage);
        run.Fail(reasonCode, _time.GetUtcNow());
        await _results.RecordAsync(run, default, cancellationToken).ConfigureAwait(false);
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return HandoffResult.Ended;
    }

    /// <summary>The worker saw <c>stopRequested</c> at its heartbeat and stopped: the run ends as its stop reason says, without a result (R5, R6, R7).</summary>
    public async Task<HandoffResult> StoppedAsync(Guid runId, string worker, CancellationToken cancellationToken)
    {
        var run = await ClaimedAsync(runId, worker, cancellationToken).ConfigureAwait(false);
        if (run is null || !run.StopRequested)
        {
            return HandoffResult.NotClaimed;
        }

        run.EndStopped(_time.GetUtcNow());
        await _results.RecordAsync(run, default, cancellationToken).ConfigureAwait(false);
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return HandoffResult.Ended;
    }

    private async Task<ReviewRun?> ClaimedAsync(Guid runId, string worker, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(worker);
        var run = await _runs.GetAsync(runId, cancellationToken).ConfigureAwait(false);
        return run is { Status: RunStatus.Running } && string.Equals(run.ClaimedBy, worker, StringComparison.Ordinal) ? run : null;
    }

    private static void Record(ReviewRun run, ReviewerUsage? usage)
    {
        if (usage is not null)
        {
            run.RecordUsage(FindingChecks.Cut(usage.Model, 200), usage.InputTokens is >= 0 ? usage.InputTokens : null, usage.OutputTokens is >= 0 ? usage.OutputTokens : null,
                usage.CostUsd is >= 0 ? usage.CostUsd : null);
        }
    }

    // Numbers written as text ("12", "0.8") are read as numbers; anything else of the wrong type makes that one finding unreadable.
    private static readonly JsonSerializerOptions Lenient = new(JsonSerializerOptions.Web) { NumberHandling = JsonNumberHandling.AllowReadingFromString };

    /// <summary>
    /// Reads the answer one finding at a time (X6): a finding with a field of the wrong type is dropped and counted, and the others are kept. The answer as a whole is unreadable only when it is
    /// not an object, its summary is not text, or its findings are not a list.
    /// </summary>
    public static ReviewerAnswer? Read(JsonElement answer)
    {
        if (answer.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? summary = null;
        if (answer.TryGetProperty("summary", out var summaryElement))
        {
            if (summaryElement.ValueKind == JsonValueKind.String)
            {
                summary = summaryElement.GetString();
            }
            else if (summaryElement.ValueKind != JsonValueKind.Null)
            {
                return null;
            }
        }

        if (!answer.TryGetProperty("findings", out var findingsElement) || findingsElement.ValueKind == JsonValueKind.Null)
        {
            return new ReviewerAnswer(summary, []);
        }

        if (findingsElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var findings = new List<ReviewerFinding?>();
        foreach (var element in findingsElement.EnumerateArray())
        {
            findings.Add(ReadFinding(element));
        }

        return new ReviewerAnswer(summary, findings);
    }

    private static ReviewerFinding? ReadFinding(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        try
        {
            return element.Deserialize<ReviewerFinding>(Lenient);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
