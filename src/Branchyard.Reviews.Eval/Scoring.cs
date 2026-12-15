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

    /// <summary>The known bugs reported as a finding (<c>critical</c> or <c>warning</c>), not as a minor point.</summary>
    public int FoundAsFinding { get; init; }

    /// <summary>The findings kept, and how many of them are right (an expected or an accepted problem).</summary>
    public int Findings { get; init; }

    /// <summary>See <see cref="Findings"/>.</summary>
    public int FindingsRight { get; init; }

    /// <summary>The minor points kept (<c>info</c> and below), and how many of them are right.</summary>
    public int MinorPoints { get; init; }

    /// <summary>See <see cref="MinorPoints"/>.</summary>
    public int MinorRight { get; init; }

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

    /// <summary>Remarks that matched an accepted one: right, but not a known bug.</summary>
    public int Accepted { get; init; }

    /// <summary>The output tokens over all cases.</summary>
    public long OutputTokens { get; init; }

    /// <summary>What the run cost in US dollars at list prices; null when no case reported a cost.</summary>
    public decimal? CostUsd { get; init; }

    /// <summary>The known bugs reported as a finding, not as a minor point.</summary>
    public int FoundAsFinding { get; init; }

    /// <summary>The findings kept (<c>critical</c> and <c>warning</c>).</summary>
    public int Findings { get; init; }

    /// <summary>The findings that are right: an expected or an accepted problem.</summary>
    public int FindingsRight { get; init; }

    /// <summary>The minor points kept.</summary>
    public int MinorPoints { get; init; }

    /// <summary>The minor points that are right.</summary>
    public int MinorRight { get; init; }

    /// <summary>The share of findings, and of minor points, that must be right (D6).</summary>
    public const decimal MinPrecision = 0.8m;

    /// <summary>The share of known bugs that must be reported at either level (D6).</summary>
    public const decimal MinRecall = 0.6m;

    /// <summary>The share of known bugs that must be among the findings (D6).</summary>
    public const decimal MinFindingRecall = 0.4m;

    /// <summary>The most minor points per pull request, on average (D6).</summary>
    public const int MaxMinorPerCase = 3;

    /// <summary>The fewest known bugs a run needs to decide on switching the reviewer on (D6).</summary>
    public const int MinKnownBugs = 15;

    /// <summary>The share of the findings that are right; 1 without findings.</summary>
    public decimal Precision => Share(FindingsRight, Findings);

    /// <summary>The share of the minor points that are right; 1 without any.</summary>
    public decimal MinorPrecision => Share(MinorRight, MinorPoints);

    /// <summary>The share of the known bugs reported at either level; 1 when none was expected.</summary>
    public decimal Recall => Share(Found, Found + Missed);

    /// <summary>The share of the known bugs among the findings; 1 when none was expected.</summary>
    public decimal FindingRecall => Share(FoundAsFinding, Found + Missed);

    /// <summary>The minor points per case.</summary>
    public decimal MinorPerCase => Cases == 0 ? 0m : Math.Round((decimal)MinorPoints / Cases, 1);

    /// <summary>Whether the run has enough known bugs to decide on.</summary>
    public bool EnoughBugs => Found + Missed >= MinKnownBugs;

    /// <summary>What misses the bar of D6, in words; empty when the run meets it. The shares are compared unrounded (the properties are rounded for display).</summary>
    public IReadOnlyList<string> Failures
    {
        get
        {
            var failures = new List<string>();
            Require(Unreadable == 0, "every answer can be read");
            Require(CriticalMissed == 0, "every critical bug is among the findings");
            Require(FindingsRight >= MinPrecision * Findings, "at least 80 % of the findings are right");
            Require(Found >= MinRecall * (Found + Missed), "at least 60 % of the known bugs are reported");
            Require(FoundAsFinding >= MinFindingRecall * (Found + Missed), "at least 40 % of the known bugs are among the findings");
            Require(MinorRight >= MinPrecision * MinorPoints, "at least 80 % of the minor points are right");
            Require(MinorPoints <= MaxMinorPerCase * Cases, "at most 3 minor points per pull request on average");
            return failures;

            void Require(bool met, string what)
            {
                if (!met)
                {
                    failures.Add("not met: " + what);
                }
            }
        }
    }

    /// <summary>Whether the run meets the numbers of D6.</summary>
    public bool MeetsBar => Failures.Count == 0;

    private static decimal Share(int part, int all) => all == 0 ? 1m : Math.Round((decimal)part / all, 3);

    /// <summary>The totals of the cases' scores.</summary>
    public static EvalTotals Of(IReadOnlyList<CaseScore> scores)
    {
        ArgumentNullException.ThrowIfNull(scores);
        return new EvalTotals(scores.Count, scores.Sum(static s => s.Found), scores.Sum(static s => s.Extra), scores.Sum(static s => s.Missed),
            scores.Sum(static s => s.CriticalExpected), scores.Sum(static s => s.CriticalMissed), scores.Count(static s => !s.AnswerRead))
        {
            Accepted = scores.Sum(static s => s.Accepted),
            FoundAsFinding = scores.Sum(static s => s.FoundAsFinding),
            Findings = scores.Sum(static s => s.Findings),
            FindingsRight = scores.Sum(static s => s.FindingsRight),
            MinorPoints = scores.Sum(static s => s.MinorPoints),
            MinorRight = scores.Sum(static s => s.MinorRight),
            InputTokens = scores.Sum(static s => (long)(s.Usage?.InputTokens ?? 0)),
            OutputTokens = scores.Sum(static s => (long)(s.Usage?.OutputTokens ?? 0)),
            CostUsd = scores.Any(static s => s.Usage?.CostUsd is not null) ? scores.Sum(static s => s.Usage?.CostUsd ?? 0m) : null,
        };
    }
}

/// <summary>
/// The scoring of one answer against a case. A finding matches an expected one when it names the same file, its lines overlap the expected lines widened by <see cref="LineTolerance"/>
/// (a finding without lines matches on the file alone) and, when the expected finding has a type, it has the same type. Each expected finding is matched at most once; a finding that matches
/// none (a second finding of the same problem too) is extra, unless it matches an accepted one. The severity need not match, but it decides the level:
/// <c>critical</c> and <c>warning</c> are findings, the rest minor points, and a critical bug must be among the findings.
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
        var (findings, findingsRight, minor, minorRight, foundAsFinding) = (0, 0, 0, 0, 0);
        var criticalFound = 0;

        // A bug reported at both levels counts as the finding.
        foreach (var finding in kept.OrderBy(static f => IsFinding(f) ? 0 : 1))
        {
            var match = open.FirstOrDefault(e => Matches(finding, e));
            var known = match is null && evalCase.File.Accepted.Any(a => Matches(finding, a));
            if (known)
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
                foundAsFinding += IsFinding(finding) ? 1 : 0;
                criticalFound += IsFinding(finding) && IsCritical(match) ? 1 : 0;
            }

            var right = match is not null || known ? 1 : 0;
            if (IsFinding(finding))
            {
                findings++;
                findingsRight += right;
            }
            else
            {
                minor++;
                minorRight += right;
            }
        }

        var critical = evalCase.File.Expected.Count(static e => IsCritical(e));
        return new CaseScore(evalCase.Id, evalCase.File.Kind, AnswerRead: true, kept.Count - extra.Count - accepted, extra.Count, open.Count, critical, critical - criticalFound, dropped,
            extra, open)
        { Accepted = accepted, FoundAsFinding = foundAsFinding, Findings = findings, FindingsRight = findingsRight, MinorPoints = minor, MinorRight = minorRight };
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

    /// <summary>Whether a kept remark is a finding (<c>critical</c> or <c>warning</c>), not a minor point (D9).</summary>
    public static bool IsFinding(ReviewerFinding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        return finding.Severity?.ToUpperInvariant() is "CRITICAL" or "WARNING";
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
