using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Branchyard.Reviews.Application;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Manifests;
using Eolent.Kernel.Tenants;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;

namespace Branchyard.Reviews.Api;

/// <summary>What the worker sends with every report: the tenant of the run, its own instance id (the run's <c>claimedBy</c>), and what the reviewer used.</summary>
/// <param name="TenantId">The tenant of the run.</param>
/// <param name="Worker">The worker's instance id.</param>
/// <param name="Answer">For a result: the reviewer's answer as it came (checked here, X6).</param>
/// <param name="ReasonCode">For a failure: its code.</param>
/// <param name="Usage">What the reviewer used (X8), if known.</param>
public sealed record WorkerReport(Guid TenantId, string Worker, JsonElement? Answer, string? ReasonCode, ReviewerUsage? Usage);

/// <summary>
/// The internal endpoint of X4 and X7: where the worker process hands its result, its failure or its stop to the API process. It is not an operation of the module's API (not in the manifest, not
/// in the API description); the host maps it with <see cref="MapEolentReviewsWorker"/> where only the worker can reach it. A request must carry the worker process's credential (configuration
/// <c>Reviews:Worker:Key</c>, an environment secret of at least 32 characters, never stored in the database) in the header <c>X-Reviews-Worker-Key</c>; it is checked before the run is read, and the
/// run's <c>claimedBy</c> only after it. Without a configured key the endpoint answers 404.
/// </summary>
public static class WorkerEndpoints
{
    /// <summary>The header that carries the worker process's credential.</summary>
    public const string KeyHeader = "X-Reviews-Worker-Key";

    /// <summary>The configuration key of the credential.</summary>
    public const string KeySetting = "Reviews:Worker:Key";

    /// <summary>The shortest credential the endpoint accepts.</summary>
    public const int MinimumKeyLength = 32;

    /// <summary>Maps the endpoint under <c>/internal/reviews</c>.</summary>
    public static IEndpointRouteBuilder MapEolentReviewsWorker(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var group = endpoints.MapGroup("/internal/reviews/runs/{runId:guid}").AllowAnonymous().ExcludeFromDescription()
            .WithMetadata(new EolentTenancyAttribute(Tenancy.None)); // No tenant from the request: the report names the run's tenant, set below once the credential is checked.
        group.MapPost("/result", (Func<Guid, HttpContext, IConfiguration, Task<IResult>>)ResultAsync);
        group.MapPost("/failure", (Func<Guid, HttpContext, IConfiguration, Task<IResult>>)FailureAsync);
        group.MapPost("/stopped", (Func<Guid, HttpContext, IConfiguration, Task<IResult>>)StoppedAsync);
        return endpoints;
    }

    private static Task<IResult> ResultAsync(Guid runId, HttpContext context, IConfiguration configuration)
        => HandleAsync(runId, context, configuration, static async (handoff, id, report, ct) =>
            report.Answer is { } answer ? await handoff.CompleteAsync(id, report.Worker, answer, report.Usage, ct).ConfigureAwait(false) : null);

    private static Task<IResult> FailureAsync(Guid runId, HttpContext context, IConfiguration configuration)
        => HandleAsync(runId, context, configuration, static async (handoff, id, report, ct) =>
            report.ReasonCode is { } code ? await handoff.FailAsync(id, report.Worker, code, report.Usage, ct).ConfigureAwait(false) : null);

    private static Task<IResult> StoppedAsync(Guid runId, HttpContext context, IConfiguration configuration)
        => HandleAsync(runId, context, configuration, static async (handoff, id, report, ct) => await handoff.StoppedAsync(id, report.Worker, ct).ConfigureAwait(false));

    private static async Task<IResult> HandleAsync(Guid runId, HttpContext context, IConfiguration configuration,
        Func<RunHandoff, Guid, WorkerReport, System.Threading.CancellationToken, Task<HandoffResult?>> act)
    {
        var expected = configuration[KeySetting];
        if (string.IsNullOrEmpty(expected) || expected.Length < MinimumKeyLength)
        {
            return Results.NotFound();
        }

        if (!Matches(context.Request.Headers[KeyHeader].ToString(), expected))
        {
            return Results.Unauthorized();
        }

        WorkerReport? report;
        try
        {
            report = await context.Request.ReadFromJsonAsync<WorkerReport>(JsonSerializerOptions.Web, context.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (report is null || report.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(report.Worker))
        {
            return Results.BadRequest();
        }

        // The run is tenant-scoped: the report names its tenant, and the run is read in it (a wrong tenant finds no run, so it is not claimed by the sender).
        using (AmbientTenantContext.Use(report.TenantId))
        {
            var handoff = context.RequestServices.GetService(typeof(RunHandoff)) as RunHandoff ?? throw new InvalidOperationException("The reviews module is not registered.");
            var result = await act(handoff, runId, report, context.RequestAborted).ConfigureAwait(false);
            return result switch
            {
                HandoffResult.Ended => Results.NoContent(),
                HandoffResult.NotClaimed => Results.Conflict(),
                _ => Results.BadRequest(),
            };
        }
    }

    private static bool Matches(string given, string expected)
    {
        var a = Encoding.UTF8.GetBytes(given);
        var b = Encoding.UTF8.GetBytes(expected);
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(a), SHA256.HashData(b));
    }
}
