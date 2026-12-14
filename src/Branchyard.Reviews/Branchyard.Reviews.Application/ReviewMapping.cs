using System;
using Branchyard.Reviews.Contracts;
using Branchyard.Reviews.Domain;

namespace Branchyard.Reviews.Application;

/// <summary>The module's own types as its Contracts and its events show them.</summary>
public static class ReviewMapping
{
    /// <summary>The code of an enum value: its camelCase name, as stored and as the API shows it.</summary>
    public static string Code<T>(T value)
        where T : struct, Enum
    {
        var name = value.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    /// <summary>The counts.</summary>
    public static ReviewSeverityCounts Counts(SeverityCounts counts) => new(counts.Critical, counts.Warning, counts.Info, counts.Nitpick);

    /// <summary>A run.</summary>
    public static ReviewRunInfo Info(ReviewRun run, SeverityCounts counts)
    {
        ArgumentNullException.ThrowIfNull(run);
        return new ReviewRunInfo(run.Id, run.ProjectId, run.PullRequestId, run.PullRequestNumber, run.HeadCommit, Trigger(run.Trigger), Source(run.TriggerSource),
            RunEventPolicy.Status(run.Status), run.ReasonCode, run.StopRequested, run.Attempt, run.RepeatOfRunId, run.CreatedAt, run.FinishedAt, Counts(counts));
    }

    /// <summary>An outcome.</summary>
    public static ReviewOutcomeInfo Info(ReviewOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        var kind = outcome.Outcome switch
        {
            OutcomeKind.Clean => ReviewOutcomeKind.Clean,
            OutcomeKind.Findings => ReviewOutcomeKind.Findings,
            OutcomeKind.Failed => ReviewOutcomeKind.Failed,
            OutcomeKind.Skipped => ReviewOutcomeKind.Skipped,
            OutcomeKind.Superseded => ReviewOutcomeKind.Superseded,
            _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
        };
        return new ReviewOutcomeInfo(outcome.PullRequestId, outcome.HeadCommit, kind, outcome.LastRunId, Counts(outcome.Counts), outcome.UpdatedAt);
    }

    /// <summary>A finding.</summary>
    public static ReviewFindingInfo Info(Finding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        var severity = finding.Severity switch
        {
            Severity.Critical => ReviewSeverity.Critical,
            Severity.Warning => ReviewSeverity.Warning,
            Severity.Info => ReviewSeverity.Info,
            Severity.Nitpick => ReviewSeverity.Nitpick,
            _ => throw new ArgumentOutOfRangeException(nameof(finding)),
        };
        return new ReviewFindingInfo(finding.Id, finding.RunId, finding.Ordinal, finding.File, finding.StartLine, finding.EndLine, severity, finding.Title, finding.Comment,
            finding.SuggestedFix, finding.IsResolved);
    }

    /// <summary>The trigger as the Contracts name it.</summary>
    public static ReviewTrigger Trigger(RunTrigger trigger) => trigger == RunTrigger.Manual ? ReviewTrigger.Manual : ReviewTrigger.Automatic;

    /// <summary>The trigger source as the Contracts name it.</summary>
    public static ReviewTriggerSource Source(RunTriggerSource source) => source switch
    {
        RunTriggerSource.Event => ReviewTriggerSource.Event,
        RunTriggerSource.Ui => ReviewTriggerSource.Ui,
        RunTriggerSource.Extension => ReviewTriggerSource.Extension,
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };
}
