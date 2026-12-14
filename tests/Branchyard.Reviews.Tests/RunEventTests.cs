using System;
using System.Linq;
using Branchyard.Reviews.Application;
using Branchyard.Reviews.Contracts;
using Branchyard.Reviews.Domain;

namespace Branchyard.Reviews.Tests;

/// <summary>What the events of <c>sources</c> do (R1, R5, R6) and how a run moves through its states (PRD section 5).</summary>
public sealed class RunEventTests
{
    private const string Head = "a1b2c3";
    private const string NewHead = "d4e5f6";
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
    private static readonly ReviewTargetState Enabled = new(true, true, true, false);

    private static ReviewRun Run(RunStatus status, string head = Head, string? reason = null) => new()
    {
        Id = Guid.CreateVersion7(),
        HeadCommit = head,
        Status = status,
        ReasonCode = reason,
        ClaimedBy = status == RunStatus.Running ? "worker-1" : null,
    };

    public sealed record EventCase(string Name, ReviewTargetState? Target, bool? IsDraftNow, RunStatus[] Runs, string?[] Reasons, bool Asks)
    {
        public override string ToString() => Name;
    }

    public static TheoryData<EventCase> EventCases() =>
    [
        new("a new head of an enabled target asks", Enabled, false, [], [], true),
        new("a project that is not a target never asks", null, false, [], [], false),
        new("a disabled target never asks", Enabled with { IsEnabled = false }, false, [], [], false),
        new("automatic reviews off never asks", Enabled with { AutomaticReviews = false }, false, [], [], false),
        new("a head with a completed run is ignored", Enabled, false, [RunStatus.Completed], [null], false),
        new("a head with a failed run is ignored (only the reaper repeats)", Enabled, false, [RunStatus.Failed], [ReasonCodes.Stalled], false),
        new("a head whose runs were cancelled (reopened) is ignored", Enabled, false, [RunStatus.Cancelled], [ReasonCodes.PullRequestClosed], false),
        new("a head skipped for another reason is ignored", Enabled, false, [RunStatus.Skipped], [ReasonCodes.FromFork], false),
        new("a draft that became ready asks", Enabled, false, [RunStatus.Skipped, RunStatus.Skipped], [ReasonCodes.Draft, ReasonCodes.Draft], true),
        new("a draft still a draft is ignored", Enabled, true, [RunStatus.Skipped], [ReasonCodes.Draft], false),
        new("an unknown draft flag is not a draft that became ready", Enabled, null, [RunStatus.Skipped], [ReasonCodes.Draft], false),
        new("a ready draft whose head also has another run is ignored", Enabled, false, [RunStatus.Skipped, RunStatus.Completed], [ReasonCodes.Draft, null], false),
    ];

    [Theory]
    [Trait("requirement", "R1")]
    [MemberData(nameof(EventCases))]
    public void An_event_asks_for_a_run_only_for_a_head_without_one(EventCase row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var runs = row.Runs.Select((s, i) => Run(s, reason: row.Reasons[i])).ToList();
        Assert.Equal(row.Asks, RunEventPolicy.AsksForRun(row.Target, row.IsDraftNow, runs));
    }

    [Fact]
    [Trait("requirement", "R5")]
    public void A_newer_head_supersedes_waiting_and_queued_runs_and_stops_a_running_one()
    {
        var waiting = Run(RunStatus.WaitingForChecks);
        waiting.WaitUntil = Now.AddMinutes(30);
        var queued = Run(RunStatus.Queued);
        var running = Run(RunStatus.Running);
        var done = Run(RunStatus.Completed);
        var sameHead = Run(RunStatus.Queued, NewHead);

        var changed = RunEventPolicy.SupersedeOlderHeads([waiting, queued, running, done, sameHead], NewHead, Now);

        Assert.Equal([waiting, queued, running], changed);
        Assert.All(new[] { waiting, queued }, static r => Assert.Equal((RunStatus.Superseded, ReasonCodes.NewerHead, (DateTimeOffset?)Now), (r.Status, r.ReasonCode, r.FinishedAt)));
        Assert.Null(waiting.WaitUntil);
        Assert.Equal((RunStatus.Running, true, ReasonCodes.NewerHead, (string?)null), (running.Status, running.StopRequested, running.StopReasonCode, running.ReasonCode));
        Assert.False(running.IsActive);
        Assert.Equal(RunStatus.Completed, done.Status);
        Assert.Equal(RunStatus.Queued, sameHead.Status);

        running.EndStopped(Now.AddMinutes(1));
        Assert.Equal((RunStatus.Superseded, ReasonCodes.NewerHead), (running.Status, running.ReasonCode));
    }

    [Fact]
    [Trait("requirement", "R5")]
    public void A_run_already_being_stopped_is_not_superseded_again()
    {
        var running = Run(RunStatus.Running);
        running.Cancel(ReasonCodes.CancelledByPerson, Now);
        Assert.Empty(RunEventPolicy.SupersedeOlderHeads([running], NewHead, Now));
        Assert.Equal(ReasonCodes.CancelledByPerson, running.StopReasonCode);
    }

    [Fact]
    [Trait("requirement", "R6")]
    public void A_closed_pull_request_cancels_its_runs_in_progress()
    {
        var queued = Run(RunStatus.Queued);
        var running = Run(RunStatus.Running);
        var old = Run(RunStatus.Queued, NewHead);
        var failed = Run(RunStatus.Failed, reason: ReasonCodes.Stalled);

        var changed = RunEventPolicy.CancelForClosedPullRequest([queued, running, old, failed], Now);

        Assert.Equal([queued, running, old], changed);
        Assert.Equal((RunStatus.Cancelled, ReasonCodes.PullRequestClosed), (queued.Status, queued.ReasonCode));
        Assert.Equal((RunStatus.Running, ReasonCodes.PullRequestClosed), (running.Status, running.StopReasonCode));
        running.EndStopped(Now);
        Assert.Equal((RunStatus.Cancelled, ReasonCodes.PullRequestClosed), (running.Status, running.ReasonCode));
        Assert.Equal(RunStatus.Failed, failed.Status);
    }

    [Fact]
    [Trait("requirement", "R7")]
    public void A_person_cancels_a_queued_run_at_once_and_a_running_one_through_its_worker()
    {
        var queued = Run(RunStatus.Queued);
        queued.Cancel(ReasonCodes.CancelledByPerson, Now);
        Assert.Equal((RunStatus.Cancelled, ReasonCodes.CancelledByPerson), (queued.Status, queued.ReasonCode));
        Assert.Throws<ArgumentException>(() => Run(RunStatus.Queued).Cancel(ReasonCodes.NewerHead, Now));
    }

    [Fact]
    [Trait("requirement", "X1")]
    public void A_queued_run_is_claimed_once_and_a_terminal_state_is_never_left()
    {
        var run = Run(RunStatus.Queued);
        run.Claim("worker-1", Now);
        Assert.Equal((RunStatus.Running, "worker-1", (DateTimeOffset?)Now, (DateTimeOffset?)Now), (run.Status, run.ClaimedBy, run.StartedAt, run.HeartbeatAt));
        Assert.Throws<InvalidOperationException>(() => run.Claim("worker-2", Now));

        run.Complete("Fine.", 1, 0, Now.AddMinutes(3));
        Assert.Equal((RunStatus.Completed, (string?)null, (DateTimeOffset?)Now.AddMinutes(3), 1), (run.Status, run.ReasonCode, run.FinishedAt, run.FindingsDropped));
        Assert.True(run.IsTerminal);
        Assert.Throws<InvalidOperationException>(() => run.Fail(ReasonCodes.Stalled, Now));
        Assert.Throws<InvalidOperationException>(() => run.Supersede(Now));
        Assert.Throws<InvalidOperationException>(() => run.Cancel(ReasonCodes.CancelledByPerson, Now));
    }

    [Fact]
    [Trait("requirement", "R5")]
    public void A_run_told_to_stop_cannot_complete_its_partial_result_is_not_kept()
    {
        var run = Run(RunStatus.Running);
        run.Supersede(Now);
        Assert.Throws<InvalidOperationException>(() => run.Complete("late", 0, 0, Now));
        run.Fail(ReasonCodes.Stalled, Now);
        Assert.Equal(RunStatus.Superseded, run.Status);
        Assert.Equal(ReasonCodes.NewerHead, run.ReasonCode);
    }

    // ERD section 5: a stopped run that fails or stalls ends as its stop reason says, so a failure nobody waits for never becomes the outcome of a head (OC2).
    [Fact]
    public void A_run_told_to_stop_that_fails_ends_cancelled_when_its_pull_request_closed()
    {
        var run = Run(RunStatus.Running);
        run.Cancel(ReasonCodes.PullRequestClosed, Now);
        run.Fail(ReasonCodes.CloneFailed, Now);
        Assert.Equal(RunStatus.Cancelled, run.Status);
        Assert.Equal(ReasonCodes.PullRequestClosed, run.ReasonCode);
    }

    public static TheoryData<string, bool> FailureReasons() => new()
    {
        { ReasonCodes.Stalled, true },
        { ReasonCodes.EndpointUnreachable, true },
        { ReasonCodes.RateLimited, true },
        { ReasonCodes.CredentialUnavailable, false },
        { ReasonCodes.CloneFailed, false },
        { ReasonCodes.InvalidAnswer, false },
        { ReasonCodes.ReviewerError, false },
    };

    [Theory]
    [Trait("requirement", "X2")]
    [MemberData(nameof(FailureReasons))]
    public void Only_some_failures_may_pass(string reason, bool mayPass) => Assert.Equal(mayPass, ReasonCodes.MayPass(reason));

    [Fact]
    [Trait("requirement", "R3")]
    public void The_summary_the_rules_see_carries_the_run_s_state()
    {
        var run = Run(RunStatus.Running);
        run.Supersede(Now);
        Assert.Equal(new ReviewRunSummary(run.Id, Head, ReviewRunStatus.Running, null, true), RunEventPolicy.Summary(run));
    }
}
