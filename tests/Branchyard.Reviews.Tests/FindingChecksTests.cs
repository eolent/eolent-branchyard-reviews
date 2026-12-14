using System.Linq;
using Branchyard.Reviews.Application;

namespace Branchyard.Reviews.Tests;

/// <summary>X6 as a table: which findings of an answer are kept, which dropped, and what the limit leaves out.</summary>
public sealed class FindingChecksTests
{
    private static ReviewerFinding F(string? file = "a.cs", int? start = 1, int? end = 2, string? severity = "warning", string? title = "t", string? comment = "c")
        => new(file, start, end, severity, null, null, null, title, comment, null, null, null);

    public static TheoryData<string, ReviewerFinding, bool> Cases() => new()
    {
        { "complete", F(), true },
        { "no lines", F(start: null, end: null), true },
        { "start only", F(end: null), true },
        { "severity in another case", F(severity: "Critical"), true },
        { "no file", F(file: " "), false },
        { "no title", F(title: null), false },
        { "no comment", F(comment: ""), false },
        { "severity outside the set", F(severity: "blocker"), false },
        { "severity as a number", F(severity: "1"), false },
        { "no severity", F(severity: null), false },
        { "line zero", F(start: 0), false },
        { "end before start", F(start: 5, end: 4), false },
        { "end without start", F(start: null, end: 3), false },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void X6_a_finding_is_kept_only_when_it_is_complete_and_sensible(string name, ReviewerFinding finding, bool kept)
    {
        _ = name;
        var result = FindingChecks.Check([finding], 50);
        Assert.Equal(kept ? 1 : 0, result.Kept.Count);
        Assert.Equal(kept ? 0 : 1, result.Dropped);
    }

    [Fact]
    public void X6_the_most_severe_are_kept_first_and_the_rest_counted_over_the_limit()
    {
        var result = FindingChecks.Check([F(severity: "nitpick"), F(file: "b.cs", severity: "critical"), F(severity: "info"), F(file: "a.cs", severity: "critical"), F(title: null)], 2);
        Assert.Equal(["a.cs", "b.cs"], result.Kept.Select(static f => f.File));
        Assert.Equal(1, result.Dropped);
        Assert.Equal(2, result.OverLimit);
    }

    [Fact]
    public void X6_a_missing_list_of_findings_is_an_empty_one()
    {
        var result = FindingChecks.Check(null, 50);
        Assert.Empty(result.Kept);
        Assert.Equal(0, result.Dropped);
    }
}
