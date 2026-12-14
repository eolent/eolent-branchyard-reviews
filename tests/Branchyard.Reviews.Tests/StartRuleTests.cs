using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Application;
using Branchyard.Reviews.Contracts;
using Branchyard.Reviews.Domain;

namespace Branchyard.Reviews.Tests;

/// <summary>The chain of start rules (R3), one row per case: the request, what the pull request, target and runs look like, and the decision.</summary>
public sealed class StartRuleTests
{
    private const string Head = "a1b2c3";
    private const string OldHead = "0ld0ld";

    /// <summary>A row: a short name, the changes to the default context, whether it is a repeat, and the expected action and code.</summary>
    public sealed record StartCase(string Name, Func<ReviewStartContext, ReviewStartContext> Change, bool IsRepeat, StartAction Action, string? Code)
    {
        public override string ToString() => Name;
    }

    private static readonly ReviewPullRequest OpenPullRequest = new(Guid.CreateVersion7(), Guid.CreateVersion7(), 7, Head, true, false, false);
    private static readonly ReviewTargetState EnabledTarget = new(true, true, true, false);

    private static ReviewStartContext Automatic() => new(OpenPullRequest, Head, ReviewTrigger.Automatic, ReviewTriggerSource.Event, EnabledTarget, []);

    private static ReviewRunSummary Run(ReviewRunStatus status, string head = Head, string? reason = null, bool stopping = false) => new(Guid.CreateVersion7(), head, status, reason, stopping);

    private static ReviewStartContext Manual(ReviewStartContext c) => c with { Trigger = ReviewTrigger.Manual, TriggerSource = ReviewTriggerSource.Ui };

    private static ReviewStartContext WithRuns(ReviewStartContext c, params ReviewRunSummary[] runs) => c with { Runs = runs };

    public static TheoryData<StartCase> Cases() =>
    [
        // Rule 1: the target is enabled and its project active (T3).
        new("an automatic run of an enabled target starts", static c => c, false, StartAction.Start, null),
        new("a disabled target skips an automatic run", static c => c with { Target = c.Target with { IsEnabled = false } }, false, StartAction.Skip, ReasonCodes.TargetDisabled),
        new("a deactivated project counts as a disabled target", static c => c with { Target = c.Target with { IsProjectActive = false } }, false, StartAction.Skip, ReasonCodes.TargetDisabled),
        new("a disabled target refuses a manual run", static c => Manual(c) with { Target = c.Target with { IsEnabled = false } }, false, StartAction.Refuse, ReasonCodes.TargetDisabled),

        // Rule 2: the pull request is open, at the head asked for.
        new("a closed pull request refuses a manual run", static c => Manual(c) with { PullRequest = c.PullRequest with { IsOpen = false } }, false, StartAction.Refuse, ReasonCodes.PullRequestClosed),
        new("a closed pull request skips an automatic run of another add-on", static c => c with { TriggerSource = ReviewTriggerSource.Extension, PullRequest = c.PullRequest with { IsOpen = false } }, false, StartAction.Skip, ReasonCodes.PullRequestClosed),
        new("a repeat of a head that is no longer current is dropped", static c => WithRuns(c with { HeadCommit = OldHead }, Run(ReviewRunStatus.Failed, OldHead, ReasonCodes.Stalled)), true, StartAction.Drop, ReasonCodes.HeadNotCurrent),
        new("an automatic request for a head that is no longer current is dropped, never stored", static c => c with { HeadCommit = OldHead }, false, StartAction.Drop, ReasonCodes.HeadNotCurrent),
        new("a manual request for a head that is no longer current is dropped", static c => Manual(c) with { HeadCommit = OldHead }, false, StartAction.Drop, ReasonCodes.HeadNotCurrent),
        new("the head is compared without regard to case", static c => c with { HeadCommit = Head.ToUpperInvariant() }, false, StartAction.Start, null),

        // Rule 3: an automatic run is refused when the head has a run that is not skipped, failed or superseded; never stored.
        new("same head completed drops an automatic run", static c => WithRuns(c, Run(ReviewRunStatus.Completed)), false, StartAction.Drop, ReasonCodes.SameHead),
        new("same head queued drops an automatic run", static c => WithRuns(c, Run(ReviewRunStatus.Queued)), false, StartAction.Drop, ReasonCodes.SameHead),
        new("same head cancelled drops an automatic run", static c => WithRuns(c, Run(ReviewRunStatus.Cancelled, reason: ReasonCodes.PullRequestClosed)), false, StartAction.Drop, ReasonCodes.SameHead),
        new("same head skipped allows an automatic run", static c => WithRuns(c, Run(ReviewRunStatus.Skipped, reason: ReasonCodes.Draft)), false, StartAction.Start, null),
        new("same head failed allows the repeat", static c => WithRuns(c, Run(ReviewRunStatus.Failed, reason: ReasonCodes.Stalled)), true, StartAction.Start, null),
        new("same head superseded allows an automatic run", static c => WithRuns(c, Run(ReviewRunStatus.Superseded, reason: ReasonCodes.NewerHead)), false, StartAction.Start, null),
        new("same head completed allows another round", static c => WithRuns(Manual(c), Run(ReviewRunStatus.Completed)), false, StartAction.Start, null),
        new("an older head's completed run does not block an automatic run", static c => WithRuns(c, Run(ReviewRunStatus.Completed, OldHead)), false, StartAction.Start, null),

        // Rule 4: forks.
        new("a fork skips an automatic run", static c => c with { PullRequest = c.PullRequest with { IsFromFork = true } }, false, StartAction.Skip, ReasonCodes.FromFork),
        new("a fork is reviewed automatically when the target allows it", static c => c with { PullRequest = c.PullRequest with { IsFromFork = true }, Target = c.Target with { ReviewForksAutomatically = true } }, false, StartAction.Start, null),
        new("a fork allows a manual run", static c => Manual(c) with { PullRequest = c.PullRequest with { IsFromFork = true } }, false, StartAction.Start, null),

        // Rule 5: drafts.
        new("a draft skips an automatic run", static c => c with { PullRequest = c.PullRequest with { IsDraft = true } }, false, StartAction.Skip, ReasonCodes.Draft),
        new("an unknown draft flag counts as not a draft", static c => c with { PullRequest = c.PullRequest with { IsDraft = null } }, false, StartAction.Start, null),
        new("a draft allows a manual run", static c => Manual(c) with { PullRequest = c.PullRequest with { IsDraft = true } }, false, StartAction.Start, null),
        new("a draft that became ready, its head skipped as a draft, starts", static c => WithRuns(c, Run(ReviewRunStatus.Skipped, reason: ReasonCodes.Draft), Run(ReviewRunStatus.Skipped, reason: ReasonCodes.Draft)), false, StartAction.Start, null),

        // Rule 6: one at a time, for the same head only.
        new("a run of the same head in progress refuses a manual run", static c => WithRuns(Manual(c), Run(ReviewRunStatus.Running)), false, StartAction.Refuse, ReasonCodes.RunInProgress),
        new("a run of the same head waiting refuses a manual run", static c => WithRuns(Manual(c), Run(ReviewRunStatus.WaitingForChecks)), false, StartAction.Refuse, ReasonCodes.RunInProgress),
        new("a run of the same head being stopped does not count", static c => WithRuns(Manual(c), Run(ReviewRunStatus.Running, stopping: true)), false, StartAction.Start, null),
        new("a run of an older head in progress never blocks a manual run", static c => WithRuns(Manual(c), Run(ReviewRunStatus.Running, OldHead)), false, StartAction.Start, null),
        new("a run of an older head in progress never blocks an automatic run", static c => WithRuns(c, Run(ReviewRunStatus.Queued, OldHead)), false, StartAction.Start, null),

        // The order: the first refusal gives the reason.
        new("a disabled target is named before a fork", static c => c with { Target = c.Target with { IsEnabled = false }, PullRequest = c.PullRequest with { IsFromFork = true } }, false, StartAction.Skip, ReasonCodes.TargetDisabled),
        new("a fork is named before a draft", static c => c with { PullRequest = c.PullRequest with { IsFromFork = true, IsDraft = true } }, false, StartAction.Skip, ReasonCodes.FromFork),
        new("a refused repeat inserts nothing", static c => WithRuns(c with { Target = c.Target with { IsEnabled = false } }, Run(ReviewRunStatus.Failed, reason: ReasonCodes.Stalled)), true, StartAction.Drop, ReasonCodes.TargetDisabled),
    ];

    [Theory]
    [Trait("requirement", "R3")]
    [MemberData(nameof(Cases))]
    public async Task The_chain_decides(StartCase row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var decision = await RunStartPolicy.DecideAsync(row.Change(Automatic()), [], row.IsRepeat, CancellationToken.None);
        Assert.Equal((row.Action, row.Code), (decision.Action, decision.Code));
    }

    private sealed class Rule(string module, ReviewStartVerdict verdict) : IReviewStartRule
    {
        public int Calls { get; private set; }

        public string ModuleName => module;

        public ValueTask<ReviewStartVerdict> DecideAsync(ReviewStartContext context, CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(verdict);
        }
    }

    [Fact]
    [Trait("requirement", "E1")]
    public async Task Rules_of_other_add_ons_come_after_the_module_s_own_and_their_codes_carry_the_module_name()
    {
        var gate = new Rule("gates", ReviewStartVerdict.Refuse("dailyLimit"));
        var later = new Rule("other", ReviewStartVerdict.Refuse("never"));
        var decision = await RunStartPolicy.DecideAsync(Automatic(), [gate, later], false, CancellationToken.None);
        Assert.Equal(new StartDecision(StartAction.Skip, "gates.dailyLimit"), decision);
        Assert.Equal(0, later.Calls);

        var afterOwn = new Rule("gates", ReviewStartVerdict.Allow);
        var fork = Automatic() with { PullRequest = OpenPullRequest with { IsFromFork = true } };
        Assert.Equal(ReasonCodes.FromFork, (await RunStartPolicy.DecideAsync(fork, [afterOwn], false, CancellationToken.None)).Code);
        Assert.Equal(0, afterOwn.Calls);
    }

    [Fact]
    [Trait("requirement", "R3")]
    public void A_skipped_or_started_run_supersedes_older_heads_and_a_refusal_changes_nothing()
    {
        Assert.True(new StartDecision(StartAction.Start, null).SupersedesOlderHeads);
        Assert.True(new StartDecision(StartAction.Skip, ReasonCodes.Draft).SupersedesOlderHeads);
        Assert.False(new StartDecision(StartAction.Skip, ReasonCodes.PullRequestClosed).SupersedesOlderHeads);
        Assert.False(new StartDecision(StartAction.Drop, ReasonCodes.HeadNotCurrent).SupersedesOlderHeads);
        Assert.False(new StartDecision(StartAction.Refuse, ReasonCodes.RunInProgress).SupersedesOlderHeads);
        Assert.False(new StartDecision(StartAction.Drop, ReasonCodes.SameHead).SupersedesOlderHeads);
    }

    [Fact]
    public void The_run_states_of_the_contract_match_the_domain_s()
    {
        Assert.Equal(Enum.GetNames<RunStatus>(), Enum.GetNames<ReviewRunStatus>());
        Assert.All(Enum.GetValues<RunStatus>(), static s => Assert.Equal(s.ToString(), RunEventPolicy.Status(s).ToString()));
        Assert.Equal(Enum.GetNames<RunTrigger>(), Enum.GetNames<ReviewTrigger>());
        Assert.Equal(Enum.GetNames<RunTriggerSource>(), Enum.GetNames<ReviewTriggerSource>());
    }

    [Fact]
    public void Every_case_has_a_distinct_name()
    {
        var names = Cases().Cast<object[]>().Select(static d => ((StartCase)d[0]).Name).ToList();
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
    }
}
