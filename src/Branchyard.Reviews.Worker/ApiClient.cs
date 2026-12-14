using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Branchyard.Reviews.Worker;

/// <summary>How the API took a report.</summary>
public enum ReportOutcome
{
    /// <summary>The run ended as reported.</summary>
    Taken,

    /// <summary>The run is no longer this worker's running run: the report changed nothing.</summary>
    NotClaimed,
}

/// <summary>
/// The worker's side of the internal endpoint (X4, X7): every report carries the worker process's credential in <c>X-Reviews-Worker-Key</c>, the run's tenant and the worker's instance id. The
/// credential is given to the process by the installation and never written anywhere by the worker.
/// </summary>
public sealed class ApiClient
{
    /// <summary>The header of the credential (the API's <c>WorkerEndpoints.KeyHeader</c>).</summary>
    public const string KeyHeader = "X-Reviews-Worker-Key";

    /// <summary>The shortest credential the API accepts (the API's <c>WorkerEndpoints.MinimumKeyLength</c>).</summary>
    public const int MinimumKeyLength = 32;

    /// <summary>The waits before each repeat of a report that met a server error or no answer: a finished review is not given up on one failure, and the reaper is the backstop.</summary>
    public static readonly IReadOnlyList<TimeSpan> DefaultRetryDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)];

    private readonly HttpClient _http;
    private readonly string _key;
    private readonly IReadOnlyList<TimeSpan> _retryDelays;

    /// <summary>Creates the client; <paramref name="http"/> has the API's internal address as its base address.</summary>
    public ApiClient(HttpClient http, string key, IReadOnlyList<TimeSpan>? retryDelays = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _http = http;
        _key = key;
        _retryDelays = retryDelays ?? DefaultRetryDelays;
    }

    /// <summary>Hands the reviewer's answer over.</summary>
    public Task<ReportOutcome> ResultAsync(ClaimedRun run, string worker, ReviewerReply reply, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reply);
        return SendAsync(run, "result", new { tenantId = run.TenantId, worker, answer = reply.Answer, usage = reply.Usage }, cancellationToken);
    }

    /// <summary>Reports a failure with its code.</summary>
    public Task<ReportOutcome> FailureAsync(ClaimedRun run, string worker, string reasonCode, Usage? usage, CancellationToken cancellationToken)
        => SendAsync(run, "failure", new { tenantId = run.TenantId, worker, reasonCode, usage }, cancellationToken);

    /// <summary>Reports that the worker stopped because the run was told to stop.</summary>
    public Task<ReportOutcome> StoppedAsync(ClaimedRun run, string worker, CancellationToken cancellationToken)
        => SendAsync(run, "stopped", new { tenantId = run.TenantId, worker }, cancellationToken);

    private async Task<ReportOutcome> SendAsync(ClaimedRun run, string what, object body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var status = await SendOnceAsync(run, what, body, cancellationToken).ConfigureAwait(false);
                switch (status)
                {
                    case HttpStatusCode.NoContent or HttpStatusCode.OK:
                        return ReportOutcome.Taken;
                    case HttpStatusCode.Conflict:
                        // Also the answer to a repeat of a report the API took before the connection failed: the run is no longer running.
                        return ReportOutcome.NotClaimed;
                    case >= HttpStatusCode.InternalServerError or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests when attempt < _retryDelays.Count:
                        break;
                    case HttpStatusCode.Unauthorized or HttpStatusCode.NotFound:
                        throw new WorkerRefusedException($"The API answered {(int)status} to the {what} of run {run.Id}: the credential is wrong or the API has no Reviews:Worker:Key.");
                    default:
                        throw new HttpRequestException($"The API answered {(int)status} to the {what} of run {run.Id}.", null, status);
                }
            }
            catch (HttpRequestException e) when (e.StatusCode is null && attempt < _retryDelays.Count)
            {
                // No answer (the API restarts, the connection dropped): try again.
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested && attempt < _retryDelays.Count)
            {
                // The request timed out: try again.
            }

            await Task.Delay(_retryDelays[attempt], cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<HttpStatusCode> SendOnceAsync(ClaimedRun run, string what, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"internal/reviews/runs/{run.Id}/{what}", UriKind.Relative))
        {
            Content = JsonContent.Create(body, options: JsonSerializerOptions.Web),
        };
        request.Headers.Add(KeyHeader, _key);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return response.StatusCode;
    }
}

/// <summary>
/// The API refused the worker process itself (a wrong credential, or no credential configured there). Every further claim would end the same way and leave a run to be reaped as stalled, so
/// the worker stops instead of draining the queue.
/// </summary>
public sealed class WorkerRefusedException(string message) : Exception(message);
