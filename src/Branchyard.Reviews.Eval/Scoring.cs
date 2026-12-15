using System;
using System.Collections.Generic;
using System.Linq;
using Branchyard.Reviews.Application;

namespace Branchyard.Reviews.Eval;

/// <summary>How one case scored: the findings that matched an expected one, the extra findings, the expected findings that were missed, and what the checks dropped.</summary>
public sealed record CaseScore(string Id, string Kind, bool AnswerRead, int Found, int Extra, int Missed, int CriticalExpected, int CriticalMissed, int Dropped,
    IReadOnlyList<ReviewerFinding> ExtraFindings, IReadOnlyList<ExpectedFinding> MissedFindings)
{
    /// <summary>Kept findings that match an accepted one: real problems, but not among those the case looks for.</summary>
    public int Accepted { get; init; }

    /// <summary>What the reviewer used on this case, when it reports it (a model does; recorded answers do not).</summary>
    public Branchyard.Reviews.Worker.Usage? Usage { get; init; }

    /// <summary>Why the answer could not be read (the reviewer failed, or answered something else), when it could not.</summary>
    public string? Failure { get; init; }
}

/// <summary>The totals of a run and whether they meet the bar for switching the LLM reviewer on (plan decision D6).</summary>
public sealed record EvalTotals(int Cases, int Found, int Extra, int Missed, int CriticalExpected, int CriticalMissed, int Unreadable)
{
    /// <summary>The tokens the reviewer used over all cases (input, cached input included, and output).</summary>
    public long InputTokens { get; init; }

    /// <summary>Findings that matched an accepted one; they count neither way.</summary>
    public int Accepted { get; init; }

    /// <summary>The output tokens over all cases.</summary>
    public long OutputTokens { get; init; }

    /// <summary>What the run cost in US dollars at list prices; null when no case reported a cost.</summary>
    public decimal? CostUsd { get; init; }

    /// <summary>The bar of D6: precision of at least this, and every planted critical bug found.</summary>
    public const decimal MinPrecision = 0.8m;

    /// <summary>Found findings among all kept findings; 1 when nothing was reported.</summary>
    public decimal Precision => Found + Extra == 0 ? 1m : Math.Round((decimal)Found / (Found + Extra), 3);

    /// <summary>Found findings among the expected ones; 1 when nothing was expected.</summary>
    public decimal Recall => Found + Missed == 0 ? 1m : Math.Round((decimal)Found / (Found + Missed), 3);

    /// <summary>Whether the run meets the bar of D6 (and every answer could be read); the ratio is compared unrounded (<see cref="Precision"/> is rounded for display).</summary>
    public bool MeetsBar => (Found + Extra == 0 || Found >= MinPrecision * (Found + Extra)) && CriticalMissed == 0 && Unreadable == 0;

    /// <summary>The totals of the cases' scores.</summary>
    public static EvalTotals Of(IReadOnlyList<CaseScore> scores)
    {
        ArgumentNullException.ThrowIfNull(scores);
        return new EvalTotals(scores.Count, scores.Sum(static s => s.Found), scores.Sum(static s => s.Extra), scores.Sum(static s => s.Missed),
            scores.Sum(static s => s.CriticalExpected), scores.Sum(static s => s.CriticalMissed), scores.Count(static s => !s.AnswerRead))
        {
            Accepted = scores.Sum(static s => s.Accepted),
            InputTokens = scores.Sum(static s => (long)(s.Usage?.InputTokens ?? 0)),
            OutputTokens = scores.Sum(static s => (long)(s.Usage?.OutputTokens ?? 0)),
            CostUsd = scores.Any(static s => s.Usage?.CostUsd is not null) ? scores.Sum(static s => s.Usage?.CostUsd ?? 0m) : null,
        };
    }
}

/// <summary>
/// The scoring of one answer against a case. A finding matches an expected one when it names the same file, its lines overlap the expected lines widened by <see cref="LineTolerance"/>
/// (a finding without lines matches on the file alone) and, when the expected finding has a type, it has the same type. Each expected finding is matched at most once; a finding that matches
/// none (a second finding of the same problem too) is extra, unless it matches an accepted one. Severity is reported but not required to match: the bar asks that a critical bug is found, not how it is graded.
/// </summary>
public static class Scoring
{
    /// <summary>How many lines a finding's range may be off and still match.</summary>
    public const int LineTolerance = 3;

    /// <summary>Scores the kept findings of a case.</summary>
    public static CaseScore Score(EvalCase evalCase, IReadOnlyList<ReviewerFinding> kept, int dropped)
    {
        ArgumentNullException.ThrowIfNull(evalCase);
        ArgumentNullException.ThrowIfNull(kept);
        var open = evalCase.File.Expected.ToList();
        var extra = new List<ReviewerFinding>();
        var accepted = 0;
        foreach (var finding in kept)
        {
            var match = open.FirstOrDefault(e => Matches(finding, e));
            if (match is null && evalCase.File.Accepted.Any(a => Matches(finding, a)))
            {
                accepted++;
            }
            else if (match is null)
            {
                extra.Add(finding);
            }
            else
            {
                open.Remove(match);
            }
        }

        var critical = evalCase.File.Expected.Count(static e => IsCritical(e));
        return new CaseScore(evalCase.Id, evalCase.File.Kind, AnswerRead: true, kept.Count - extra.Count - accepted, extra.Count, open.Count, critical, open.Count(static e => IsCritical(e)), dropped,
            extra, open)
        { Accepted = accepted };
    }

    /// <summary>The score of a case whose answer could not be read: every expected finding is missed.</summary>
    public static CaseScore Unreadable(EvalCase evalCase)
    {
        ArgumentNullException.ThrowIfNull(evalCase);
        var expected = evalCase.File.Expected;
        var critical = expected.Count(static e => IsCritical(e));
        return new CaseScore(evalCase.Id, evalCase.File.Kind, AnswerRead: false, 0, 0, expected.Count, critical, critical, 0, [], expected);
    }

    /// <summary>Whether a finding matches an expected one.</summary>
    public static bool Matches(ReviewerFinding finding, ExpectedFinding expected)
    {
        ArgumentNullException.ThrowIfNull(finding);
        ArgumentNullException.ThrowIfNull(expected);
        if (!string.Equals(Normal(finding.File), Normal(expected.File), StringComparison.Ordinal))
        {
            return false;
        }

        if (expected.Type is { } type && !string.Equals(finding.Type?.Trim(), type, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (expected.Mentions is { } words && !words.Any(w => $"{finding.Title}\n{finding.Comment}".Contains(w, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (finding.StartLine is not { } start)
        {
            return true;
        }

        var end = finding.EndLine ?? start;
        return start <= expected.EndLine + LineTolerance && end >= expected.StartLine - LineTolerance;
    }

    private static bool IsCritical(ExpectedFinding e) => string.Equals(e.Severity, "critical", StringComparison.OrdinalIgnoreCase);

    /// <summary>A path as the scoring compares it: trimmed, with forward slashes and without a leading <c>./</c> or <c>/</c> (a leading dot of a name, as in <c>.github</c>, stays).</summary>
    public static string Normal(string? path)
    {
        var p = (path ?? string.Empty).Trim().Replace('\\', '/');
        while (p.StartsWith("./", StringComparison.Ordinal) || p.StartsWith('/'))
        {
            p = p.StartsWith('/') ? p[1..] : p[2..];
        }

        return p;
    }
}
