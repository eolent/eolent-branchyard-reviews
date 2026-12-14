using System;
using Branchyard.Reviews.Domain;

namespace Branchyard.Reviews.Tests;

/// <summary>The outcome of a head (OC1, OC2), one row per pair of the current outcome and the next run's.</summary>
public sealed class OutcomeTests
{
    private static readonly SeverityCounts Two = new(1, 1, 0, 0);
    private static readonly SeverityCounts One = new(0, 0, 1, 0);

    public static TheoryData<OutcomeKind?, OutcomeKind, bool> Precedence() => new()
    {
        // No outcome yet: any outcome is the first.
        { null, OutcomeKind.Superseded, true },
        { null, OutcomeKind.Clean, true },
        // A completed run is never replaced by failed, skipped or superseded (OC2).
        { OutcomeKind.Clean, OutcomeKind.Failed, false },
        { OutcomeKind.Findings, OutcomeKind.Skipped, false },
        { OutcomeKind.Findings, OutcomeKind.Superseded, false },
        // The latest completed run wins, so another round can lower the counts (OC1).
        { OutcomeKind.Findings, OutcomeKind.Clean, true },
        { OutcomeKind.Clean, OutcomeKind.Findings, true },
        { OutcomeKind.Findings, OutcomeKind.Findings, true },
        // Failed beats skipped, which beats superseded.
        { OutcomeKind.Failed, OutcomeKind.Skipped, false },
        { OutcomeKind.Failed, OutcomeKind.Superseded, false },
        { OutcomeKind.Skipped, OutcomeKind.Superseded, false },
        { OutcomeKind.Superseded, OutcomeKind.Skipped, true },
        { OutcomeKind.Skipped, OutcomeKind.Failed, true },
        { OutcomeKind.Failed, OutcomeKind.Failed, true },
        // A completed run replaces any weaker outcome.
        { OutcomeKind.Failed, OutcomeKind.Clean, true },
        { OutcomeKind.Superseded, OutcomeKind.Findings, true },
    };

    [Theory]
    [Trait("requirement", "OC2")]
    [MemberData(nameof(Precedence))]
    public void A_weaker_outcome_never_replaces_a_stronger_one(OutcomeKind? current, OutcomeKind next, bool replaces)
        => Assert.Equal(replaces, ReviewOutcome.Replaces(next, current));

    public static TheoryData<RunStatus, int, OutcomeKind?> FromRun() => new()
    {
        { RunStatus.Completed, 0, OutcomeKind.Clean },
        { RunStatus.Completed, 2, OutcomeKind.Findings },
        { RunStatus.Failed, 0, OutcomeKind.Failed },
        { RunStatus.Skipped, 0, OutcomeKind.Skipped },
        { RunStatus.Superseded, 0, OutcomeKind.Superseded },
        { RunStatus.Cancelled, 0, null },
    };

    [Theory]
    [Trait("requirement", "OC1")]
    [MemberData(nameof(FromRun))]
    public void A_run_gives_its_head_an_outcome_and_a_cancelled_one_none(RunStatus status, int warnings, OutcomeKind? outcome)
        => Assert.Equal(outcome, ReviewOutcome.Of(status, new SeverityCounts(0, warnings, 0, 0)));

    [Fact]
    [Trait("requirement", "OC1")]
    public void Another_round_lowers_the_counts_and_a_later_failure_keeps_them()
    {
        var first = Guid.CreateVersion7();
        var outcome = ReviewOutcome.First(Guid.CreateVersion7(), Guid.CreateVersion7(), "a1b2c3", first, OutcomeKind.Findings, Two);
        Assert.Equal(Two, outcome.Counts);

        var second = Guid.CreateVersion7();
        Assert.True(outcome.Apply(second, OutcomeKind.Findings, One));
        Assert.Equal((OutcomeKind.Findings, second, One), (outcome.Outcome, outcome.LastRunId, outcome.Counts));

        Assert.False(outcome.Apply(Guid.CreateVersion7(), OutcomeKind.Failed, default));
        Assert.Equal((OutcomeKind.Findings, second, One), (outcome.Outcome, outcome.LastRunId, outcome.Counts));

        var third = Guid.CreateVersion7();
        Assert.True(outcome.Apply(third, OutcomeKind.Clean, default));
        Assert.Equal((OutcomeKind.Clean, third, default(SeverityCounts)), (outcome.Outcome, outcome.LastRunId, outcome.Counts));
    }

    [Fact]
    [Trait("requirement", "OC1")]
    public void Counts_are_kept_only_for_findings()
    {
        var outcome = ReviewOutcome.First(Guid.CreateVersion7(), Guid.CreateVersion7(), "a1b2c3", Guid.CreateVersion7(), OutcomeKind.Skipped, Two);
        Assert.Equal(default, outcome.Counts);
        Assert.False(outcome.Apply(Guid.CreateVersion7(), OutcomeKind.Superseded, Two));
    }

    [Fact]
    [Trait("requirement", "F3")]
    public void A_finding_is_resolved_and_not_resolved_again()
    {
        var person = Guid.CreateVersion7();
        var now = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
        var finding = new Finding { Id = Guid.CreateVersion7(), Title = "t", Comment = "c", File = "a.cs" };
        finding.SetResolved(true, person, now);
        Assert.Equal((true, (Guid?)person, (DateTimeOffset?)now), (finding.IsResolved, finding.ResolvedBy, finding.ResolvedAt));
        finding.SetResolved(true, Guid.CreateVersion7(), now.AddDays(1));
        Assert.Equal((Guid?)person, finding.ResolvedBy);
        finding.SetResolved(false, person, now);
        Assert.Equal((false, (Guid?)null, (DateTimeOffset?)null), (finding.IsResolved, finding.ResolvedBy, finding.ResolvedAt));
    }
}
