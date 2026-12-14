using System;
using Eolent.Kernel.Audit;
using Eolent.Kernel.Domain;
using Eolent.Kernel.Tenants;

namespace Branchyard.Reviews.Domain;

/// <summary>The lengths of the target's texts (ERD <c>ReviewTarget</c>).</summary>
public static class ReviewTargetLimits
{
    /// <summary>The pattern of check names to ignore.</summary>
    public const int IgnoredChecks = 500;

    /// <summary>The model.</summary>
    public const int Model = 200;
}

/// <summary>
/// A project of <c>sources</c> that is reviewed, with its options (T1, T2). It is referenced by the project's id only; it is never deleted while runs name its project (T4), so the module
/// offers no delete: a target is disabled instead (T3).
/// </summary>
public sealed class ReviewTarget : ITenantScoped, IVersioned
{
    /// <summary>The identifier, a UUIDv7 from <c>IIdGenerator</c>.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the row belongs to; the data layer stamps it and never lets it change.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The project of <c>sources</c> (no foreign key, ADR 0009).</summary>
    public Guid ProjectId { get; set; }

    /// <summary>A disabled target starts no run (T3).</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>New pull requests and new heads are reviewed without being asked (T2).</summary>
    public bool AutomaticReviews { get; set; } = true;

    /// <summary>Pull requests from forks are reviewed automatically too (T2, off by default).</summary>
    public bool ReviewForksAutomatically { get; set; }

    /// <summary>Runs wait for the checks of the head (T2, W1); no effect until <c>sources</c> offers a build status.</summary>
    public bool WaitForChecks { get; set; } = true;

    /// <summary>A pattern of check names W1 does not wait for.</summary>
    public string? IgnoredChecks { get; set; }

    /// <summary>The model; null takes the installation's default.</summary>
    public string? Model { get; set; }

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token and the version the API shows; the data layer sets it on every change.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>Bookkeeping that changes with every change.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }
}
