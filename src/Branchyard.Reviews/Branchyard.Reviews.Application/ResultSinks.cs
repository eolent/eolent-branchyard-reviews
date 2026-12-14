using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Contracts;
using Eolent.Kernel.Events;
using Eolent.Kernel.Outbox;

namespace Branchyard.Reviews.Application;

/// <summary>
/// The one place that calls result sinks (E2): the module's handler of its own <c>reviews.run.completed</c>, in the API process. It reads the run, its outcome and its findings as stored, by the run id
/// of the event, never from the event's other content, and calls every sink. A failure is retried by the platform's delivery of events. The worker registers no event handler, so it never calls a sink.
/// </summary>
public sealed class ResultSinks : IEventSubscriber
{
    private readonly IEnumerable<IReviewResultSink> _sinks;
    private readonly IReviewLookup _lookup;
    private readonly IReviewOutcomeStore _outcomes;

    /// <summary>Creates the handler.</summary>
    public ResultSinks(IEnumerable<IReviewResultSink> sinks, IReviewLookup lookup, IReviewOutcomeStore outcomes)
    {
        ArgumentNullException.ThrowIfNull(sinks);
        ArgumentNullException.ThrowIfNull(lookup);
        ArgumentNullException.ThrowIfNull(outcomes);
        _sinks = sinks;
        _lookup = lookup;
        _outcomes = outcomes;
    }

    /// <inheritdoc />
    public IReadOnlyCollection<string> EventTypes { get; } = [ReviewEventTypes.RunCompleted];

    /// <inheritdoc />
    public async Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var sinks = _sinks.ToList();
        if (sinks.Count == 0)
        {
            return;
        }

        var runId = envelope.Data.Deserialize<ReviewRunCompletedData>(JsonSerializerOptions.Web)?.RunId ?? throw new InvalidOperationException("The reviews.run.completed event has no data.");
        var run = await _lookup.GetRunAsync(runId, cancellationToken).ConfigureAwait(false);
        if (run is null || !IsTerminal(run.Status))
        {
            // Not a run of this tenant, or not one this module ended: nothing a sink may be told.
            return;
        }

        var stored = await _outcomes.GetAsync(run.PullRequestId, run.HeadCommit, cancellationToken).ConfigureAwait(false);
        var outcome = stored is null ? null : ReviewMapping.Info(stored);
        var findings = await _lookup.GetFindingsAsync(run.Id, cancellationToken).ConfigureAwait(false);
        var result = new ReviewResult(run, outcome, findings);
        foreach (var sink in sinks)
        {
            await sink.OnRunFinishedAsync(result, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool IsTerminal(ReviewRunStatus status)
        => status is ReviewRunStatus.Completed or ReviewRunStatus.Skipped or ReviewRunStatus.Failed or ReviewRunStatus.Superseded or ReviewRunStatus.Cancelled;
}
