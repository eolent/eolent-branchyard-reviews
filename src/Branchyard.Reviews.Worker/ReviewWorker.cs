using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Branchyard.Reviews.Worker;

/// <summary>The settings of the worker process, from its environment.</summary>
public sealed class WorkerOptions
{
    /// <summary>This process's instance id, the runs' <c>claimedBy</c>; unique per process.</summary>
    public string InstanceId { get; set; } = $"{Environment.MachineName}-{Guid.NewGuid():N}";

    /// <summary>How long the worker waits when no run is queued.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How often it renews the heartbeat of the run it works on (ERD section 5: every minute).</summary>
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>What one turn of the worker did.</summary>
public enum TurnOutcome
{
    /// <summary>No run was queued.</summary>
    Idle,

    /// <summary>The run's result was handed over.</summary>
    Completed,

    /// <summary>The run's failure was handed over.</summary>
    Failed,

    /// <summary>The run was told to stop; the worker stopped and said so.</summary>
    Stopped,

    /// <summary>The run was ended by someone else (the reaper, a person); what the worker had was discarded.</summary>
    Lost,
}

/// <summary>
/// One turn of the worker (ERD section 5): claim, then review while a heartbeat is renewed every <see cref="WorkerOptions.HeartbeatInterval"/>; a heartbeat that finds the run told to stop cancels
/// the review and reports the stop, one that finds the run gone cancels it and discards it. The result or failure goes to the API; the worker writes no terminal state itself.
/// </summary>
public sealed partial class ReviewWorker
{
    private readonly RunClaims _claims;
    private readonly IReviewer _reviewer;
    private readonly ApiClient _api;
    private readonly WorkerOptions _options;
    private readonly ILogger<ReviewWorker> _logger;

    /// <summary>Creates the worker.</summary>
    public ReviewWorker(RunClaims claims, IReviewer reviewer, ApiClient api, WorkerOptions options, ILogger<ReviewWorker> logger)
    {
        ArgumentNullException.ThrowIfNull(claims);
        ArgumentNullException.ThrowIfNull(reviewer);
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        _claims = claims;
        _reviewer = reviewer;
        _api = api;
        _options = options;
        _logger = logger;
    }

    /// <summary>Claims one run and works it to the end.</summary>
    public async Task<TurnOutcome> RunOnceAsync(CancellationToken cancellationToken)
    {
        var worker = _options.InstanceId;
        var run = await _claims.ClaimAsync(worker, cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            return TurnOutcome.Idle;
        }

        LogClaimed(run.Id);
        using var review = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var stop = StopSignal.None;
        var heartbeat = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(_options.HeartbeatInterval);
            while (await timer.WaitForNextTickAsync(review.Token).ConfigureAwait(false))
            {
                bool? stopRequested;
                try
                {
                    stopRequested = await _claims.HeartbeatAsync(run.Id, worker, review.Token).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // A failed heartbeat (a dropped connection, a timeout) must not throw away the review: it is tried again at the next tick, and the reaper is the backstop.
                catch (Exception e) when (e is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    LogHeartbeatError(e, run.Id);
                    continue;
                }

                if (stopRequested != false)
                {
                    stop = stopRequested is null ? StopSignal.Lost : StopSignal.Stop;
                    await review.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
        }, CancellationToken.None);

        ReviewerReply? reply = null;
        string? failure = null;
        Usage? usage = null;
        try
        {
            reply = await _reviewer.ReviewAsync(run, review.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }
        catch (ReviewerFailedException e)
        {
            failure = WorkerFailureCodes.Reportable(e.ReasonCode);
        }
#pragma warning disable CA1031 // Any other error of the reviewer fails the run with reviewerError; the worker goes on with the next run.
        catch (Exception e) when (e is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogReviewerError(e, run.Id);
            failure = WorkerFailureCodes.ReviewerError;
        }
        finally
        {
            await review.CancelAsync().ConfigureAwait(false);
            try
            {
                await heartbeat.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (stop == StopSignal.Lost)
        {
            return TurnOutcome.Lost;
        }

        if (stop == StopSignal.Stop)
        {
            return await _api.StoppedAsync(run, worker, cancellationToken).ConfigureAwait(false) == ReportOutcome.Taken ? TurnOutcome.Stopped : TurnOutcome.Lost;
        }

        if (failure is not null || reply is null)
        {
            return await _api.FailureAsync(run, worker, failure ?? WorkerFailureCodes.ReviewerError, usage, cancellationToken).ConfigureAwait(false) == ReportOutcome.Taken ? TurnOutcome.Failed : TurnOutcome.Lost;
        }

        return await _api.ResultAsync(run, worker, reply, cancellationToken).ConfigureAwait(false) == ReportOutcome.Taken ? TurnOutcome.Completed : TurnOutcome.Lost;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Claimed run {RunId}.")]
    private partial void LogClaimed(Guid runId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The heartbeat of run {RunId} failed; it is tried again at the next tick.")]
    private partial void LogHeartbeatError(Exception exception, Guid runId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The reviewer failed on run {RunId}.")]
    private partial void LogReviewerError(Exception exception, Guid runId);

    private enum StopSignal
    {
        None,
        Stop,
        Lost,
    }
}

/// <summary>The worker process's loop: one turn after another, waiting when nothing is queued; an error of a turn is logged and the loop goes on (the reaper ends a run left behind).</summary>
public sealed partial class WorkerService(ReviewWorker worker, WorkerOptions options, ILogger<WorkerService> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            TurnOutcome outcome;
            try
            {
                outcome = await worker.RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (WorkerRefusedException e)
            {
                // Misconfigured: stop the process (the host stops when a background service fails) rather than claim run after run that cannot be handed over.
                LogRefused(e);
                throw;
            }
#pragma warning disable CA1031 // A failed turn must not stop the process; the run it held is reaped.
            catch (Exception e)
#pragma warning restore CA1031
            {
                LogTurnFailed(e);
                outcome = TurnOutcome.Idle;
            }

            if (outcome == TurnOutcome.Idle)
            {
                try
                {
                    await Task.Delay(options.PollInterval, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "The API refused the review worker; the worker stops.")]
    private partial void LogRefused(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "A turn of the review worker failed.")]
    private partial void LogTurnFailed(Exception exception);
}
