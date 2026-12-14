using System;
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

    private readonly HttpClient _http;
    private readonly string _key;

    /// <summary>Creates the client; <paramref name="http"/> has the API's internal address as its base address.</summary>
    public ApiClient(HttpClient http, string key)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _http = http;
        _key = key;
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
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"internal/reviews/runs/{run.Id}/{what}", UriKind.Relative))
        {
            Content = JsonContent.Create(body, options: JsonSerializerOptions.Web),
        };
        request.Headers.Add(KeyHeader, _key);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return response.StatusCode switch
        {
            HttpStatusCode.NoContent or HttpStatusCode.OK => ReportOutcome.Taken,
            HttpStatusCode.Conflict => ReportOutcome.NotClaimed,
            _ => throw new HttpRequestException($"The API answered {(int)response.StatusCode} to the {what} of run {run.Id}.", null, response.StatusCode),
        };
    }
}
