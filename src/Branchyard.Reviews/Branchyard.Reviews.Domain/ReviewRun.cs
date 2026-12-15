using System;
using Eolent.Kernel.Audit;
using Eolent.Kernel.Domain;
using Eolent.Kernel.Tenants;

namespace Branchyard.Reviews.Domain;

/// <summary>The states of a run (PRD section 5). The last five are terminal: a run never leaves them; asking again makes a new run.</summary>
public enum RunStatus
{
    /// <summary>Waiting for the checks of the head (W1).</summary>
    WaitingForChecks,

    /// <summary>Waiting for a worker (X1).</summary>
    Queued,

    /// <summary>Claimed by a worker that renews its heartbeat (X1).</summary>
    Running,

    /// <summary>The reviewer answered and the result was stored (X7).</summary>
    Completed,

    /// <summary>A start rule refused an automatic run (R3), or a check failed (W2).</summary>
    Skipped,

    /// <summary>The run failed; <see cref="ReviewRun.ReasonCode"/> says whether the reason may pass (X2).</summary>
    Failed,

    /// <summary>A newer head of the pull request was asked for (R5).</summary>
    Superseded,

    /// <summary>The pull request closed (R6) or a person cancelled the run (R7).</summary>
    Cancelled,
}

/// <summary>Why a run was asked for (PRD section 3).</summary>
public enum RunTrigger
{
    /// <summary>A new pull request or a new head.</summary>
    Automatic,

    /// <summary>A person asked ("another round").</summary>
    Manual,
}

/// <summary>Who asked for a run (PRD section 3).</summary>
public enum RunTriggerSource
{
    /// <summary>A <c>sources</c> event.</summary>
    Event,

    /// <summary>A person in Branchyard.</summary>
    Ui,

    /// <summary>Another add-on.</summary>
    Extension,
}

/// <summary>The stable reason codes of runs (ERD, <c>ReviewRun.reasonCode</c>). They are part of the contract: never rename one.</summary>
public static class ReasonCodes
{
    /// <summary>Skipped or refused: the target is disabled or its project deactivated (R3 rule 1).</summary>
    public const string TargetDisabled = "targetDisabled";

    /// <summary>Skipped or refused: the pull request is not open (R3 rule 2); also the reason a run is cancelled when it closes (R6).</summary>
    public const string PullRequestClosed = "pullRequestClosed";

    /// <summary>Refused: the head asked for is no longer the pull request's head (R3 rule 2; the reaper's repeat, X2).</summary>
    public const string HeadNotCurrent = "headNotCurrent";

    /// <summary>Refused, never stored: the head already has a run (R3 rule 3).</summary>
    public const string SameHead = "sameHead";

    /// <summary>Skipped: an automatic run of a pull request from a fork (R3 rule 4).</summary>
    public const string FromFork = "fromFork";

    /// <summary>Skipped: an automatic run of a draft (R3 rule 5).</summary>
    public const string Draft = "draft";

    /// <summary>Refused: a run of the same head is in progress (R3 rule 6).</summary>
    public const string RunInProgress = "runInProgress";

    /// <summary>Skipped: a check of the head failed (W2).</summary>
    public const string ChecksFailed = "checksFailed";

    /// <summary>Failed, may pass: the heartbeat stopped (X2).</summary>
    public const string Stalled = "stalled";

    /// <summary>Failed, may pass: the LLM endpoint could not be reached.</summary>
    public const string EndpointUnreachable = "endpointUnreachable";

    /// <summary>Failed, may pass: the LLM endpoint limited the rate.</summary>
    public const string RateLimited = "rateLimited";

    /// <summary>Failed, final: the API could not hand a clone credential.</summary>
    public const string CredentialUnavailable = "credentialUnavailable";

    /// <summary>Failed, final: the clone or the target branch could not be fetched.</summary>
    public const string CloneFailed = "cloneFailed";

    /// <summary>Failed, final: the reviewer's answer could not be read (X6).</summary>
    public const string InvalidAnswer = "invalidAnswer";

    /// <summary>Failed, final: any other error of the reviewer.</summary>
    public const string ReviewerError = "reviewerError";

    /// <summary>Superseded: a newer head was asked for (R5).</summary>
    public const string NewerHead = "newerHead";

    /// <summary>Cancelled: a person cancelled the run (R7).</summary>
    public const string CancelledByPerson = "cancelledByPerson";

    /// <summary>Whether a failure may pass and the run is asked again once (X2).</summary>
    public static bool MayPass(string reasonCode) => reasonCode is Stalled or EndpointUnreachable or RateLimited;

    /// <summary>Whether a worker may report a run failed with this code (X7); <see cref="Stalled"/> is the reaper's own.</summary>
    public static bool IsWorkerFailure(string reasonCode)
        => reasonCode is EndpointUnreachable or RateLimited or CredentialUnavailable or CloneFailed or InvalidAnswer or ReviewerError;
}

/// <summary>
/// One attempt to review one head commit of one pull request (PRD section 3, ERD <c>ReviewRun</c>). The state changes of section 5 of the PRD are its methods; a change a state does not allow throws,
/// because the callers decide first (the start rules, the worker's claim) and a refused change is a bug.
/// </summary>
public sealed class ReviewRun : ITenantScoped, IVersioned
{
    /// <summary>The identifier, a UUIDv7 from <c>IIdGenerator</c>.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the row belongs to; the data layer stamps it.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The project of <c>sources</c>, copied when the run is asked for.</summary>
    public Guid ProjectId { get; set; }

    /// <summary>The pull request of <c>sources</c>.</summary>
    public Guid PullRequestId { get; set; }

    /// <summary>A snapshot of the pull request's number.</summary>
    public int PullRequestNumber { get; set; }

    /// <summary>The commit reviewed.</summary>
    public string HeadCommit { get; set; } = string.Empty;

    /// <summary>A snapshot of the target branch.</summary>
    public string? TargetBranch { get; set; }

    /// <summary>The target branch's head the change was computed against (X3).</summary>
    public string? BaseCommit { get; set; }

    /// <summary>A snapshot: the pull request comes from a fork.</summary>
    public bool IsFromFork { get; set; }

    /// <summary>Why the run was asked for.</summary>
    public RunTrigger Trigger { get; set; }

    /// <summary>Who asked for it.</summary>
    public RunTriggerSource TriggerSource { get; set; }

    /// <summary>The person, for <see cref="RunTriggerSource.Ui"/> only.</summary>
    public Guid? RequestedBy { get; set; }

    /// <summary>The state.</summary>
    public RunStatus Status { get; set; }

    /// <summary>Why the run was skipped, failed, superseded or cancelled; null otherwise.</summary>
    public string? ReasonCode { get; set; }

    /// <summary>1 for a new run; 2 for the one repeat of X2.</summary>
    public int Attempt { get; set; } = 1;

    /// <summary>The failed run this one repeats.</summary>
    public Guid? RepeatOfRunId { get; set; }

    /// <summary>Set by the reaper once it has asked for this failed run's repeat (X2).</summary>
    public bool RepeatDecided { get; set; }

    /// <summary>While waiting for checks: when the wait ends (W1).</summary>
    public DateTimeOffset? WaitUntil { get; set; }

    /// <summary>When the run was queued.</summary>
    public DateTimeOffset? QueuedAt { get; set; }

    /// <summary>When a worker claimed it.</summary>
    public DateTimeOffset? StartedAt { get; set; }

    /// <summary>When it reached a terminal state.</summary>
    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>The worker instance that claimed it.</summary>
    public string? ClaimedBy { get; set; }

    /// <summary>Renewed by the worker while running.</summary>
    public DateTimeOffset? HeartbeatAt { get; set; }

    /// <summary>A running run was told to stop (R5, R6, R7).</summary>
    public bool StopRequested { get; set; }

    /// <summary>With <see cref="StopRequested"/>: the reason the run ends with when it stops.</summary>
    public string? StopReasonCode { get; set; }

    /// <summary>The model asked (X8).</summary>
    public string? Model { get; set; }

    /// <summary>Input tokens (X8).</summary>
    public int? InputTokens { get; set; }

    /// <summary>Output tokens (X8).</summary>
    public int? OutputTokens { get; set; }

    /// <summary>The cost, when the endpoint reports it (X8).</summary>
    public decimal? CostUsd { get; set; }

    /// <summary>The version of the reviewer's prompt (X8, for example <c>reviews-prompt/1</c>); null for a reviewer that uses none, such as the fake one.</summary>
    public string? PromptVersion { get; set; }

    /// <summary>The reviewer's summary of a completed run.</summary>
    public string? Summary { get; set; }

    /// <summary>Findings of the answer that failed the checks (X6).</summary>
    public int FindingsDropped { get; set; }

    /// <summary>Valid findings left out over the limit (X6).</summary>
    public int FindingsOverLimit { get; set; }

    /// <summary>What the run wants a person to know (X5); never a secret.</summary>
    public string? Notes { get; set; }

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The concurrency token; the data layer sets it.</summary>
    [AuditIgnore]
    public string Version { get; set; } = string.Empty;

    /// <summary>Bookkeeping that changes with every change.</summary>
    [AuditIgnore]
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Waiting for checks, queued or running.</summary>
    public bool IsInProgress => Status is RunStatus.WaitingForChecks or RunStatus.Queued or RunStatus.Running;

    /// <summary>In progress and not being stopped: what the partial unique index of the ERD counts (R4, R3 rule 6).</summary>
    public bool IsActive => IsInProgress && !StopRequested;

    /// <summary>A terminal state, never left.</summary>
    public bool IsTerminal => !IsInProgress;

    /// <summary>The worker claims a queued run (X1).</summary>
    public void Claim(string worker, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(worker);
        Require(Status == RunStatus.Queued, "claimed");
        Status = RunStatus.Running;
        ClaimedBy = worker;
        StartedAt = now;
        HeartbeatAt = now;
        UpdatedAt = now;
    }

    /// <summary>A waiting run whose wait is over is queued (W1, W3).</summary>
    public void Release(DateTimeOffset now)
    {
        Require(Status == RunStatus.WaitingForChecks && !StopRequested, "released");
        Status = RunStatus.Queued;
        WaitUntil = null;
        QueuedAt = now;
        UpdatedAt = now;
    }

    /// <summary>What the reviewer used (X8); kept whatever the run's end.</summary>
    public void RecordUsage(string? model, int? inputTokens, int? outputTokens, decimal? costUsd, string? promptVersion = null)
    {
        if (inputTokens < 0 || outputTokens < 0 || costUsd < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(inputTokens), "Usage is never negative.");
        }

        Model = string.IsNullOrWhiteSpace(model) ? Model : model.Trim();
        InputTokens = inputTokens ?? InputTokens;
        OutputTokens = outputTokens ?? OutputTokens;
        CostUsd = costUsd ?? CostUsd;
        PromptVersion = string.IsNullOrWhiteSpace(promptVersion) ? PromptVersion : promptVersion.Trim();
    }

    /// <summary>A newer head was asked for (R5): a waiting or queued run is superseded at once, a running one is told to stop and ends when its worker notices.</summary>
    public void Supersede(DateTimeOffset now) => EndOrStop(RunStatus.Superseded, ReasonCodes.NewerHead, now);

    /// <summary>The pull request closed (R6) or a person cancelled the run (R7), with <see cref="ReasonCodes.PullRequestClosed"/> or <see cref="ReasonCodes.CancelledByPerson"/>.</summary>
    public void Cancel(string reasonCode, DateTimeOffset now)
    {
        if (reasonCode is not (ReasonCodes.PullRequestClosed or ReasonCodes.CancelledByPerson))
        {
            throw new ArgumentException($"A run is not cancelled with the reason '{reasonCode}'.", nameof(reasonCode));
        }

        EndOrStop(RunStatus.Cancelled, reasonCode, now);
    }

    /// <summary>The stop of a running run took effect (its worker reported it, or the reaper found it stalled): it ends as its <see cref="StopReasonCode"/> says, and its partial result is not kept.</summary>
    public void EndStopped(DateTimeOffset now)
    {
        Require(Status == RunStatus.Running && StopRequested, "ended as stopped");
        Finish(StopReasonCode == ReasonCodes.NewerHead ? RunStatus.Superseded : RunStatus.Cancelled, StopReasonCode, now);
    }

    /// <summary>The result was stored (X7).</summary>
    public void Complete(string? summary, int findingsDropped, int findingsOverLimit, DateTimeOffset now)
    {
        Require(Status == RunStatus.Running && !StopRequested, "completed");
        ArgumentOutOfRangeException.ThrowIfNegative(findingsDropped);
        ArgumentOutOfRangeException.ThrowIfNegative(findingsOverLimit);
        Summary = summary;
        FindingsDropped = findingsDropped;
        FindingsOverLimit = findingsOverLimit;
        Finish(RunStatus.Completed, null, now);
    }

    /// <summary>
    /// The run failed (X2, X7) with a failure reason code. A run that was told to stop ends as its <see cref="StopReasonCode"/> says instead (superseded or cancelled), as the reaper ends a stopped
    /// run that stalled (ERD section 5): its head was replaced or its pull request closed, and a failure of a run nobody waits for must not become the head's outcome (OC2).
    /// </summary>
    public void Fail(string reasonCode, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        Require(Status == RunStatus.Running, "failed");
        if (StopRequested)
        {
            EndStopped(now);
            return;
        }

        Finish(RunStatus.Failed, reasonCode, now);
    }

    /// <summary>
    /// A new run of a head, as the start rules decided (ERD section 4, step 4): queued when they allowed it, skipped with the refusing rule's code otherwise. Waiting for checks (W1) needs a build
    /// status that <c>sources</c> does not offer, so a run is never waiting yet.
    /// </summary>
    public static ReviewRun New(Guid id, Guid projectId, Guid pullRequestId, int pullRequestNumber, string headCommit, string? targetBranch, bool isFromFork, RunTrigger trigger,
        RunTriggerSource triggerSource, Guid? requestedBy, string? model, string? skippedFor, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headCommit);
        ArgumentOutOfRangeException.ThrowIfLessThan(pullRequestNumber, 1);
        if ((triggerSource == RunTriggerSource.Event && trigger != RunTrigger.Automatic) || (triggerSource == RunTriggerSource.Ui && trigger != RunTrigger.Manual))
        {
            throw new ArgumentException($"A run asked by {triggerSource} is not {trigger}.", nameof(trigger));
        }

        if ((triggerSource == RunTriggerSource.Ui) != requestedBy.HasValue)
        {
            throw new ArgumentException("A person is named exactly when a person asked.", nameof(requestedBy));
        }

        var run = new ReviewRun
        {
            Id = id,
            ProjectId = projectId,
            PullRequestId = pullRequestId,
            PullRequestNumber = pullRequestNumber,
            HeadCommit = headCommit,
            TargetBranch = targetBranch,
            IsFromFork = isFromFork,
            Trigger = trigger,
            TriggerSource = triggerSource,
            RequestedBy = requestedBy,
            Model = model,
            CreatedAt = now,
            UpdatedAt = now,
        };
        if (skippedFor is null)
        {
            run.Status = RunStatus.Queued;
            run.QueuedAt = now;
        }
        else
        {
            run.Finish(RunStatus.Skipped, skippedFor, now);
        }

        return run;
    }

    private void EndOrStop(RunStatus terminal, string reasonCode, DateTimeOffset now)
    {
        Require(IsActive, terminal == RunStatus.Superseded ? "superseded" : "cancelled");
        if (Status == RunStatus.Running)
        {
            StopRequested = true;
            StopReasonCode = reasonCode;
            UpdatedAt = now;
            return;
        }

        WaitUntil = null;
        Finish(terminal, reasonCode, now);
    }

    private void Finish(RunStatus terminal, string? reasonCode, DateTimeOffset now)
    {
        Status = terminal;
        ReasonCode = reasonCode;
        FinishedAt = now;
        UpdatedAt = now;
    }

    private void Require(bool allowed, string change)
    {
        if (!allowed)
        {
            throw new InvalidOperationException($"A run that is {Status}{(StopRequested ? " and being stopped" : string.Empty)} cannot be {change}.");
        }
    }
}
