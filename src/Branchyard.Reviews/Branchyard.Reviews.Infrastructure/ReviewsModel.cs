using System;
using System.Linq;
using Branchyard.Reviews.Application;
using Branchyard.Reviews.Domain;
using Eolent.Kernel.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Branchyard.Reviews.Infrastructure;

/// <summary>An enum stored as its camelCase name (<c>waitingForChecks</c>), the codes the ERD and the API use.</summary>
/// <typeparam name="T">The enum.</typeparam>
public sealed class CodeConverter<T> : ValueConverter<T, string>
    where T : struct, Enum
{
    /// <summary>Creates the converter.</summary>
    public CodeConverter()
        : base(static v => Codes.Of(v), static s => Codes.Parse<T>(s))
    {
    }
}

/// <summary>The codes of the module's enums: the camelCase name.</summary>
public static class Codes
{
    /// <summary>The code of a value.</summary>
    public static string Of<T>(T value)
        where T : struct, Enum
    {
        var name = value.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    /// <summary>The value of a code.</summary>
    public static T Parse<T>(string code)
        where T : struct, Enum
        => Enum.Parse<T>(code, ignoreCase: true);

    /// <summary>The SQL list of every code of the enum, for a check constraint.</summary>
    public static string SqlList<T>()
        where T : struct, Enum
        => string.Join(",", Enum.GetValues<T>().Select(static v => $"'{Of(v)}'"));
}

/// <summary>The tables of the module (ERD section 3): every key and foreign key carries the tenant, every id of <c>sources</c> is a plain column.</summary>
public sealed class ReviewsModel : IModuleModel
{
    /// <inheritdoc />
    public void Configure(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        var inProgress = $"\"Status\" in ('{Codes.Of(RunStatus.WaitingForChecks)}','{Codes.Of(RunStatus.Queued)}','{Codes.Of(RunStatus.Running)}')";
        var terminal = $"\"Status\" in ('{Codes.Of(RunStatus.Completed)}','{Codes.Of(RunStatus.Skipped)}','{Codes.Of(RunStatus.Failed)}','{Codes.Of(RunStatus.Superseded)}','{Codes.Of(RunStatus.Cancelled)}')";
        var withReason = $"\"Status\" in ('{Codes.Of(RunStatus.Skipped)}','{Codes.Of(RunStatus.Failed)}','{Codes.Of(RunStatus.Superseded)}','{Codes.Of(RunStatus.Cancelled)}')";

        modelBuilder.Entity<ReviewTarget>(e =>
        {
            e.ToTable("reviews_targets");
            e.HasKey(static x => x.Id);
            e.HasAlternateKey(static x => new { x.TenantId, x.Id });
            e.Property(static x => x.IgnoredChecks).HasMaxLength(ReviewTargetLimits.IgnoredChecks);
            e.Property(static x => x.Model).HasMaxLength(ReviewTargetLimits.Model);
            e.HasIndex(static x => new { x.TenantId, x.ProjectId }).IsUnique().HasDatabaseName(RunIndexes.TargetOfProject);
            e.HasIndex(static x => new { x.TenantId, x.CreatedAt });
        });

        modelBuilder.Entity<ReviewRun>(e =>
        {
            e.ToTable("reviews_runs", t =>
            {
                t.HasCheckConstraint("ck_reviews_runs_status", $"\"Status\" in ({Codes.SqlList<RunStatus>()})");
                t.HasCheckConstraint("ck_reviews_runs_trigger", $"\"Trigger\" in ({Codes.SqlList<RunTrigger>()})");
                t.HasCheckConstraint("ck_reviews_runs_trigger_source", $"\"TriggerSource\" in ({Codes.SqlList<RunTriggerSource>()})");
                t.HasCheckConstraint("ck_reviews_runs_trigger_agrees", "(\"TriggerSource\" <> 'event' or \"Trigger\" = 'automatic') and (\"TriggerSource\" <> 'ui' or \"Trigger\" = 'manual')");
                t.HasCheckConstraint("ck_reviews_runs_requested_by", "(\"TriggerSource\" = 'ui') = (\"RequestedBy\" is not null)");
                t.HasCheckConstraint("ck_reviews_runs_attempt", "\"Attempt\" in (1, 2)");
                t.HasCheckConstraint("ck_reviews_runs_repeat", "(\"Attempt\" = 2) = (\"RepeatOfRunId\" is not null)");
                t.HasCheckConstraint("ck_reviews_runs_number", "\"PullRequestNumber\" > 0");
                t.HasCheckConstraint("ck_reviews_runs_counts", "\"FindingsDropped\" >= 0 and \"FindingsOverLimit\" >= 0 and coalesce(\"InputTokens\", 0) >= 0 and coalesce(\"OutputTokens\", 0) >= 0");
                t.HasCheckConstraint("ck_reviews_runs_reason", $"({withReason}) = (\"ReasonCode\" is not null)");
                t.HasCheckConstraint("ck_reviews_runs_running", "\"Status\" <> 'running' or (\"ClaimedBy\" is not null and \"StartedAt\" is not null and \"HeartbeatAt\" is not null)");
                t.HasCheckConstraint("ck_reviews_runs_finished", $"({terminal}) = (\"FinishedAt\" is not null)");
                t.HasCheckConstraint("ck_reviews_runs_waiting", "\"Status\" <> 'waitingForChecks' or \"WaitUntil\" is not null");
                t.HasCheckConstraint("ck_reviews_runs_stop", "\"StopRequested\" = (\"StopReasonCode\" is not null)");
            });
            e.HasKey(static x => x.Id);
            e.HasAlternateKey(static x => new { x.TenantId, x.Id });
            e.Property(static x => x.HeadCommit).HasMaxLength(64).IsRequired();
            e.Property(static x => x.TargetBranch).HasMaxLength(255);
            e.Property(static x => x.BaseCommit).HasMaxLength(64);
            e.Property(static x => x.Status).HasConversion(new CodeConverter<RunStatus>()).HasMaxLength(20).IsRequired();
            e.Property(static x => x.Trigger).HasConversion(new CodeConverter<RunTrigger>()).HasMaxLength(20).IsRequired();
            e.Property(static x => x.TriggerSource).HasConversion(new CodeConverter<RunTriggerSource>()).HasMaxLength(20).IsRequired();
            e.Property(static x => x.ReasonCode).HasMaxLength(100);
            e.Property(static x => x.StopReasonCode).HasMaxLength(100);
            e.Property(static x => x.ClaimedBy).HasMaxLength(200);
            e.Property(static x => x.Model).HasMaxLength(200);
            e.Property(static x => x.CostUsd).HasPrecision(12, 6);
            e.Property(static x => x.PromptVersion).HasMaxLength(50);
            e.Property(static x => x.Summary).HasMaxLength(4000);
            e.Property(static x => x.Notes).HasMaxLength(1000);
            e.HasOne<ReviewRun>().WithMany().HasForeignKey(static x => new { x.TenantId, x.RepeatOfRunId }).HasPrincipalKey(static r => new { r.TenantId, r.Id }).OnDelete(DeleteBehavior.Restrict);

            // At most one run in progress per pull request that is not being stopped (R4, R3 rule 6): what makes two decisions at the same moment safe (ERD section 4).
            e.HasIndex(static x => new { x.TenantId, x.PullRequestId }).IsUnique().HasFilter($"{inProgress} and not \"StopRequested\"").HasDatabaseName(RunIndexes.InProgress);
            e.HasIndex(static x => new { x.TenantId, x.Status, x.QueuedAt }).HasFilter("\"Status\" = 'queued'").HasDatabaseName("ix_reviews_runs_queue");
            e.HasIndex(static x => new { x.TenantId, x.Status, x.HeartbeatAt }).HasFilter("\"Status\" = 'running'").HasDatabaseName("ix_reviews_runs_running");
            e.HasIndex(static x => new { x.TenantId, x.Status, x.WaitUntil }).HasFilter("\"Status\" = 'waitingForChecks'").HasDatabaseName("ix_reviews_runs_waiting");
            e.HasIndex(static x => new { x.TenantId, x.PullRequestId, x.HeadCommit, x.CreatedAt }).HasDatabaseName("ix_reviews_runs_head");
            e.HasIndex(static x => new { x.TenantId, x.RepeatOfRunId }).IsUnique().HasFilter("\"RepeatOfRunId\" is not null").HasDatabaseName("ux_reviews_runs_repeat");
            e.HasIndex(static x => new { x.TenantId, x.FinishedAt })
                .HasFilter("\"Status\" = 'failed' and \"Attempt\" = 1 and not \"RepeatDecided\" and \"ReasonCode\" in ('stalled','endpointUnreachable','rateLimited')")
                .HasDatabaseName("ix_reviews_runs_to_repeat");
        });

        modelBuilder.Entity<Finding>(e =>
        {
            e.ToTable("reviews_findings", t =>
            {
                t.HasCheckConstraint("ck_reviews_findings_severity", $"\"Severity\" in ({Codes.SqlList<Severity>()})");
                t.HasCheckConstraint("ck_reviews_findings_ordinal", "\"Ordinal\" >= 1");
                t.HasCheckConstraint("ck_reviews_findings_confidence", "\"Confidence\" is null or (\"Confidence\" >= 0 and \"Confidence\" <= 1)");
                t.HasCheckConstraint("ck_reviews_findings_lines", "(\"StartLine\" is null and \"EndLine\" is null) or (\"StartLine\" >= 1 and \"EndLine\" >= \"StartLine\")");
                t.HasCheckConstraint("ck_reviews_findings_resolved", "\"IsResolved\" = (\"ResolvedBy\" is not null) and \"IsResolved\" = (\"ResolvedAt\" is not null)");
            });
            e.HasKey(static x => x.Id);
            e.HasAlternateKey(static x => new { x.TenantId, x.Id });
            e.Property(static x => x.File).HasMaxLength(500).IsRequired();
            e.Property(static x => x.Severity).HasConversion(new CodeConverter<Severity>()).HasMaxLength(20).IsRequired();
            e.Property(static x => x.Confidence).HasPrecision(3, 2);
            e.Property(static x => x.Type).HasMaxLength(50);
            e.Property(static x => x.Category).HasMaxLength(50);
            e.Property(static x => x.Title).HasMaxLength(300).IsRequired();
            e.Property(static x => x.Comment).HasMaxLength(4000).IsRequired();
            e.Property(static x => x.Evidence).HasMaxLength(4000);
            e.Property(static x => x.Verification).HasMaxLength(2000);
            e.Property(static x => x.SuggestedFix).HasMaxLength(8000);
            e.HasOne<ReviewRun>().WithMany().HasForeignKey(static x => new { x.TenantId, x.RunId }).HasPrincipalKey(static r => new { r.TenantId, r.Id }).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(static x => new { x.TenantId, x.RunId, x.Ordinal }).IsUnique();
            e.HasIndex(static x => new { x.TenantId, x.RunId, x.Severity });
        });

        modelBuilder.Entity<ReviewOutcome>(e =>
        {
            e.ToTable("reviews_outcomes", t =>
            {
                t.HasCheckConstraint("ck_reviews_outcomes_outcome", $"\"Outcome\" in ({Codes.SqlList<OutcomeKind>()})");
                t.HasCheckConstraint("ck_reviews_outcomes_counts", "\"CriticalCount\" >= 0 and \"WarningCount\" >= 0 and \"InfoCount\" >= 0 and \"NitpickCount\" >= 0");
                t.HasCheckConstraint("ck_reviews_outcomes_findings", "(\"Outcome\" = 'findings') = (\"CriticalCount\" + \"WarningCount\" + \"InfoCount\" + \"NitpickCount\" > 0)");
            });
            e.HasKey(static x => x.Id);
            e.HasAlternateKey(static x => new { x.TenantId, x.Id });
            e.Property(static x => x.HeadCommit).HasMaxLength(64).IsRequired();
            e.Property(static x => x.Outcome).HasConversion(new CodeConverter<OutcomeKind>()).HasMaxLength(20).IsRequired();
            e.HasOne<ReviewRun>().WithMany().HasForeignKey(static x => new { x.TenantId, x.LastRunId }).HasPrincipalKey(static r => new { r.TenantId, r.Id }).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(static x => new { x.TenantId, x.PullRequestId, x.HeadCommit }).IsUnique();
            e.HasIndex(static x => new { x.TenantId, x.PullRequestId, x.UpdatedAt });
        });
    }
}
