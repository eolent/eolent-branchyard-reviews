using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Domain;
using Branchyard.Sources.Contracts;
using Eolent.Kernel.Events;
using Eolent.Kernel.Outbox;
using Eolent.Kernel.Persistence;

namespace Branchyard.Reviews.Application;

/// <summary>The data of the <c>sources.pull-request.*</c> events, as <c>sources</c> writes it: ids and the number, the new head when it moved, and the draft flag after the change.</summary>
/// <param name="PullRequestId">The pull request.</param>
/// <param name="ProjectId">Its project.</param>
/// <param name="Number">Its number at the host.</param>
/// <param name="HeadCommit">The new head, or null when the head did not move.</param>
/// <param name="IsDraft">The draft flag after the change; null when the host does not report drafts.</param>
public sealed record PullRequestEventData(Guid PullRequestId, Guid ProjectId, int Number, string? HeadCommit, bool? IsDraft);

/// <summary>
/// The handler of <c>sources.pull-request.created</c>, <c>.updated</c> and <c>.closed</c> (R1, R5, R6). Delivery is at least once, so it is safe to repeat: a head with a run is ignored (R1), and
/// a closed pull request has no active run the second time. When two decisions race (R4), the save fails on the index of runs in progress and the platform delivers the event again; the next
/// attempt decides from what the winner wrote.
/// </summary>
public sealed class PullRequestEvents : IEventSubscriber
{
    /// <summary>The event types of <c>sources</c>.</summary>
    public const string Created = "sources.pull-request.created";

    /// <summary>A pull request's head, branches or state changed.</summary>
    public const string Updated = "sources.pull-request.updated";

    /// <summary>A pull request stopped being open.</summary>
    public const string Closed = "sources.pull-request.closed";

    private readonly IReviewRunStore _runs;
    private readonly IReviewTargetStore _targets;
    private readonly IPullRequestLookup _pullRequests;
    private readonly IProjectLookup _projects;
    private readonly RunStarter _starter;
    private readonly RunResults _results;
    private readonly IUnitOfWork _unit;
    private readonly TimeProvider _time;

    /// <summary>Creates the handler.</summary>
    public PullRequestEvents(IReviewRunStore runs, IReviewTargetStore targets, IPullRequestLookup pullRequests, IProjectLookup projects, RunStarter starter, RunResults results, IUnitOfWork unit,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(pullRequests);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(starter);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(time);
        _runs = runs;
        _targets = targets;
        _pullRequests = pullRequests;
        _projects = projects;
        _starter = starter;
        _results = results;
        _unit = unit;
        _time = time;
    }

    /// <inheritdoc />
    public IReadOnlyCollection<string> EventTypes { get; } = [Created, Updated, Closed];

    /// <inheritdoc />
    public async Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var data = envelope.Data.Deserialize<PullRequestEventData>(JsonSerializerOptions.Web) ?? throw new InvalidOperationException($"The {envelope.Type} event has no data.");
        if (envelope.Type == Closed)
        {
            await CloseAsync(data.PullRequestId, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await HeadAsync(data, cancellationToken).ConfigureAwait(false);
        }
    }

    // R6: the active runs become cancelled, a running one is told to stop.
    private async Task CloseAsync(Guid pullRequestId, CancellationToken cancellationToken)
    {
        var inProgress = await _runs.InProgressAsync(pullRequestId, cancellationToken).ConfigureAwait(false);
        var changed = RunEventPolicy.CancelForClosedPullRequest(inProgress, _time.GetUtcNow());
        if (changed.Count == 0)
        {
            return;
        }

        await _results.RecordEndedAsync(changed, cancellationToken).ConfigureAwait(false);
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    // R1: a new pull request or a new head asks for an automatic run, unless the head has a run already; R3 rule 5: a draft that became ready asks again.
    private async Task HeadAsync(PullRequestEventData data, CancellationToken cancellationToken)
    {
        var head = data.HeadCommit;
        if (head is null)
        {
            if (data.IsDraft != false)
            {
                return;
            }

            head = (await _pullRequests.GetAsync(data.PullRequestId, cancellationToken).ConfigureAwait(false))?.HeadCommit;
            if (head is null)
            {
                return;
            }
        }

        var target = await _targets.GetByProjectAsync(data.ProjectId, cancellationToken).ConfigureAwait(false);
        var project = target is null ? null : await _projects.GetAsync(data.ProjectId, cancellationToken).ConfigureAwait(false);
        var runsOfHead = await _runs.ListForHeadAsync(data.PullRequestId, head, cancellationToken).ConfigureAwait(false);
        if (!RunEventPolicy.AsksForRun(target is null ? null : ReviewRunService.TargetState(target, project), data.IsDraft, runsOfHead))
        {
            return;
        }

        var start = await _starter.StartAsync(new RunRequest(data.PullRequestId, head, RunTrigger.Automatic, RunTriggerSource.Event, null), cancellationToken).ConfigureAwait(false);
        if (start.Run is null)
        {
            return;
        }

        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
