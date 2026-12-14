using System;
using Eolent.Kernel.Audit;
using Eolent.Kernel.Domain;
using Eolent.Kernel.Tenants;

namespace Branchyard.Reviews.Domain;

/// <summary>The severities of a finding, the most severe first (F2, X6).</summary>
public enum Severity
{
    /// <summary>Must be fixed.</summary>
    Critical,

    /// <summary>Should be looked at.</summary>
    Warning,

    /// <summary>For information.</summary>
    Info,

    /// <summary>A matter of taste.</summary>
    Nitpick,
}

/// <summary>
/// One concern of a completed run (ERD <c>Finding</c>). It is written once with its run's terminal state; afterwards only its resolution changes (F3). Its texts can contain code of the repository and
/// are never put in an event, an audit entry or a log line (F5), so they are kept out of the audit.
/// </summary>
public sealed class Finding : ITenantScoped, IVersioned
{
    /// <summary>The identifier, a UUIDv7 from <c>IIdGenerator</c>.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the row belongs to.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The run that found it.</summary>
    public Guid RunId { get; set; }

    /// <summary>The order of X6 and F2, from 1.</summary>
    public int Ordinal { get; set; }

    /// <summary>The path in the repository.</summary>
    [AuditIgnore]
    public string File { get; set; } = string.Empty;

    /// <summary>The first line; null for a finding about the whole file.</summary>
    public int? StartLine { get; set; }

    /// <summary>The last line; null for a finding about the whole file.</summary>
    public int? EndLine { get; set; }

    /// <summary>How severe it is.</summary>
    public Severity Severity { get; set; }

    /// <summary>0.00 to 1.00, when the reviewer gave one.</summary>
    public decimal? Confidence { get; set; }

    /// <summary>The kind of concern as the reviewer names it.</summary>
    public string? Type { get; set; }

    /// <summary>The category.</summary>
    public string? Category { get; set; }

    /// <summary>The title.</summary>
    [AuditIgnore]
    public string Title { get; set; } = string.Empty;

    /// <summary>The comment.</summary>
    [AuditIgnore]
    public string Comment { get; set; } = string.Empty;

    /// <summary>The evidence.</summary>
    [AuditIgnore]
    public string? Evidence { get; set; }

    /// <summary>What a person should check before acting on it.</summary>
    [AuditIgnore]
    public string? Verification { get; set; }

    /// <summary>The suggested fix.</summary>
    [AuditIgnore]
    public string? SuggestedFix { get; set; }

    /// <summary>F3.</summary>
    public bool IsResolved { get; set; }

    /// <summary>The person who resolved it.</summary>
    public Guid? ResolvedBy { get; set; }

    /// <summary>When it was resolved.</summary>
    public DateTimeOffset? ResolvedAt { get; set; }

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token; the data layer sets it.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>Bookkeeping that changes with every change.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Marks it resolved or not resolved again (F3); the same state twice changes nothing.</summary>
    public void SetResolved(bool resolved, Guid person, DateTimeOffset now)
    {
        if (resolved == IsResolved)
        {
            return;
        }

        IsResolved = resolved;
        ResolvedBy = resolved ? person : null;
        ResolvedAt = resolved ? now : null;
    }
}
