using System;
using Eolent.Kernel.Audit;
using Eolent.Kernel.Domain;
using Eolent.Kernel.Tenants;

namespace Branchyard.Reviews.Domain;

/// <summary>The outcome of one head commit (PRD section 3).</summary>
public enum OutcomeKind
{
    /// <summary>A completed run kept no finding.</summary>
    Clean,

    /// <summary>A completed run kept findings.</summary>
    Findings,

    /// <summary>The run failed.</summary>
    Failed,

    /// <summary>The run was skipped.</summary>
    Skipped,

    /// <summary>The run was superseded.</summary>
    Superseded,
}

/// <summary>The counts of the findings of a run per severity.</summary>
public readonly record struct SeverityCounts(int Critical, int Warning, int Info, int Nitpick)
{
    /// <summary>All the findings.</summary>
    public int Total => Critical + Warning + Info + Nitpick;
}

/// <summary>The outcome of one head commit of a pull request (OC1, ERD <c>ReviewOutcome</c>), changed only by <see cref="Apply"/>, which keeps the precedence of OC2.</summary>
public sealed class ReviewOutcome : ITenantScoped, IVersioned
{
    /// <summary>The identifier, a UUIDv7 from <c>IIdGenerator</c>.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the row belongs to.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The pull request of <c>sources</c>.</summary>
    public Guid PullRequestId { get; set; }

    /// <summary>The head commit.</summary>
    public string HeadCommit { get; set; } = string.Empty;

    /// <summary>The outcome.</summary>
    public OutcomeKind Outcome { get; set; }

    /// <summary>The run that set it.</summary>
    public Guid LastRunId { get; set; }

    /// <summary>Critical findings of <see cref="LastRunId"/>.</summary>
    public int CriticalCount { get; set; }

    /// <summary>Warnings of <see cref="LastRunId"/>.</summary>
    public int WarningCount { get; set; }

    /// <summary>Informational findings of <see cref="LastRunId"/>.</summary>
    public int InfoCount { get; set; }

    /// <summary>Nitpicks of <see cref="LastRunId"/>.</summary>
    public int NitpickCount { get; set; }

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token; the data layer sets it.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>Bookkeeping that changes with every change.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>
    /// The outcome a run in a terminal state gives its head, or null for a run that does not change the outcome (<see cref="RunStatus.Cancelled"/>, OC2). A completed run is <see cref="OutcomeKind.Findings"/>
    /// when it kept any finding, <see cref="OutcomeKind.Clean"/> otherwise (OC1).
    /// </summary>
    public static OutcomeKind? Of(RunStatus status, SeverityCounts counts) => status switch
    {
        RunStatus.Completed => counts.Total > 0 ? OutcomeKind.Findings : OutcomeKind.Clean,
        RunStatus.Failed => OutcomeKind.Failed,
        RunStatus.Skipped => OutcomeKind.Skipped,
        RunStatus.Superseded => OutcomeKind.Superseded,
        RunStatus.Cancelled => null,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Only a run in a terminal state has an outcome."),
    };

    /// <summary>
    /// Whether an outcome <paramref name="next"/> replaces <paramref name="current"/> (OC2): a weaker one never does. A completed run (<see cref="OutcomeKind.Clean"/> or <see cref="OutcomeKind.Findings"/>)
    /// is the strongest and the latest completed one wins (OC1); then <see cref="OutcomeKind.Failed"/>, <see cref="OutcomeKind.Skipped"/> and <see cref="OutcomeKind.Superseded"/>. An equal one replaces,
    /// so the outcome names the latest run of that strength.
    /// </summary>
    public static bool Replaces(OutcomeKind next, OutcomeKind? current) => current is null || Strength(next) >= Strength(current.Value);

    /// <summary>Applies the outcome of a run of this head; returns whether the outcome changed (the event <c>reviews.outcome.changed</c>).</summary>
    public bool Apply(Guid runId, OutcomeKind next, SeverityCounts counts)
    {
        if (!Replaces(next, Outcome))
        {
            return false;
        }

        var kept = Kept(next, counts);
        var changed = next != Outcome || kept != Counts;
        Outcome = next;
        LastRunId = runId;
        (CriticalCount, WarningCount, InfoCount, NitpickCount) = (kept.Critical, kept.Warning, kept.Info, kept.Nitpick);
        return changed;
    }

    /// <summary>The first outcome of a head, from its first run in a terminal state that has one.</summary>
    public static ReviewOutcome First(Guid id, Guid pullRequestId, string headCommit, Guid runId, OutcomeKind outcome, SeverityCounts counts)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headCommit);
        var kept = Kept(outcome, counts);
        return new ReviewOutcome
        {
            Id = id,
            PullRequestId = pullRequestId,
            HeadCommit = headCommit,
            Outcome = outcome,
            LastRunId = runId,
            CriticalCount = kept.Critical,
            WarningCount = kept.Warning,
            InfoCount = kept.Info,
            NitpickCount = kept.Nitpick,
        };
    }

    // The counts are kept only for findings: the ERD's constraint (all 0 unless the outcome is findings).
    private static SeverityCounts Kept(OutcomeKind outcome, SeverityCounts counts) => outcome == OutcomeKind.Findings ? counts : default;

    /// <summary>The counts of the run that set the outcome.</summary>
    public SeverityCounts Counts => new(CriticalCount, WarningCount, InfoCount, NitpickCount);

    private static int Strength(OutcomeKind kind) => kind switch
    {
        OutcomeKind.Clean or OutcomeKind.Findings => 3,
        OutcomeKind.Failed => 2,
        OutcomeKind.Skipped => 1,
        OutcomeKind.Superseded => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}
