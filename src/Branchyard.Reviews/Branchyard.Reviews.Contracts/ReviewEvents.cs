using System;

namespace Branchyard.Reviews.Contracts;

/// <summary>The events the module publishes (PRD section 7). No event carries a title, a finding's text, code or a person's name.</summary>
public static class ReviewEventTypes
{
    /// <summary>A project became a review target.</summary>
    public const string TargetCreated = "reviews.target.created";

    /// <summary>A target's options changed.</summary>
    public const string TargetUpdated = "reviews.target.updated";

    /// <summary>A target was disabled (T3).</summary>
    public const string TargetDisabled = "reviews.target.disabled";

    /// <summary>A target was enabled again.</summary>
    public const string TargetEnabled = "reviews.target.enabled";

    /// <summary>A run reached a terminal state, any of them (completed, skipped, failed, superseded, cancelled).</summary>
    public const string RunCompleted = "reviews.run.completed";

    /// <summary>The outcome of a head changed (OC2).</summary>
    public const string OutcomeChanged = "reviews.outcome.changed";
}

/// <summary>The counts of findings per severity.</summary>
/// <param name="Critical">Critical findings.</param>
/// <param name="Warning">Warnings.</param>
/// <param name="Info">Information.</param>
/// <param name="Nitpick">Nitpicks.</param>
public sealed record ReviewSeverityCounts(int Critical, int Warning, int Info, int Nitpick)
{
    /// <summary>No findings.</summary>
    public static ReviewSeverityCounts None { get; } = new(0, 0, 0, 0);
}

/// <summary>The data of the target events.</summary>
/// <param name="TargetId">The target.</param>
/// <param name="ProjectId">Its project of <c>sources</c>.</param>
public sealed record ReviewTargetEventData(Guid TargetId, Guid ProjectId);

/// <summary>The data of <c>reviews.run.completed</c>. A consumer that needs more reads the run through <see cref="IReviewLookup"/>, never from this data alone.</summary>
/// <param name="RunId">The run.</param>
/// <param name="PullRequestId">Its pull request of <c>sources</c>.</param>
/// <param name="ProjectId">Its project of <c>sources</c>.</param>
/// <param name="HeadCommit">The head commit reviewed.</param>
/// <param name="Status">The terminal state: <c>completed</c>, <c>skipped</c>, <c>failed</c>, <c>superseded</c> or <c>cancelled</c>.</param>
/// <param name="ReasonCode">Why it was skipped, failed, superseded or cancelled; null when it completed.</param>
/// <param name="Counts">The findings per severity.</param>
public sealed record ReviewRunCompletedData(Guid RunId, Guid PullRequestId, Guid ProjectId, string HeadCommit, string Status, string? ReasonCode, ReviewSeverityCounts Counts);

/// <summary>The data of <c>reviews.outcome.changed</c>.</summary>
/// <param name="PullRequestId">The pull request of <c>sources</c>.</param>
/// <param name="HeadCommit">The head commit.</param>
/// <param name="Outcome">The new outcome: <c>clean</c>, <c>findings</c>, <c>failed</c>, <c>skipped</c> or <c>superseded</c>.</param>
/// <param name="Counts">The findings per severity of the run that set it.</param>
public sealed record ReviewOutcomeChangedData(Guid PullRequestId, string HeadCommit, string Outcome, ReviewSeverityCounts Counts);
