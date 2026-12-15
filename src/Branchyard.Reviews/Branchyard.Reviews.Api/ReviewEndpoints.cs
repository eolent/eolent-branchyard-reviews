using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Branchyard.Reviews.Application;
using Branchyard.Reviews.Domain;
using Branchyard.Reviews.Infrastructure;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Manifests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Branchyard.Reviews.Api;

/// <summary>A target as the API shows it.</summary>
public sealed record ReviewTargetResponse(Guid Id, Guid ProjectId, bool IsEnabled, bool AutomaticReviews, bool ReviewForksAutomatically, bool WaitForChecks, string? IgnoredChecks, string? Model,
    string Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>A page of targets.</summary>
public sealed record ReviewTargetListResponse(IReadOnlyList<ReviewTargetResponse> Items, string? NextCursor);

/// <summary>What a person sends for another round (R2).</summary>
/// <param name="PullRequestId">The pull request of <c>sources</c>; its current head is reviewed.</param>
public sealed record RequestReviewRun(Guid PullRequestId);

/// <summary>A run as the API shows it. The worker's instance and heartbeat are left out: they are the worker's bookkeeping.</summary>
public sealed record ReviewRunResponse(Guid Id, Guid ProjectId, Guid PullRequestId, int PullRequestNumber, string HeadCommit, string? TargetBranch, string? BaseCommit, bool IsFromFork,
    string Trigger, string TriggerSource, Guid? RequestedBy, string Status, string? ReasonCode, int Attempt, Guid? RepeatOfRunId, bool StopRequested, string? Model, int? InputTokens,
    int? OutputTokens, decimal? CostUsd, string? PromptVersion, string? Summary, int FindingsDropped, int FindingsOverLimit, string? Notes, DateTimeOffset? QueuedAt, DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt, string Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>The newest runs of a pull request (at most 100), newest first; <paramref name="HasMore"/> says that older runs exist and are not listed.</summary>
public sealed record ReviewRunListResponse(IReadOnlyList<ReviewRunResponse> Items, bool HasMore);

/// <summary>A finding as the API shows it (F1). Its texts can contain code of the repository (F5).</summary>
public sealed record FindingResponse(Guid Id, Guid RunId, int Ordinal, string File, int? StartLine, int? EndLine, string Severity, decimal? Confidence, string? Type, string? Category,
    string Title, string Comment, string? Evidence, string? Verification, string? SuggestedFix, bool IsResolved, Guid? ResolvedBy, DateTimeOffset? ResolvedAt, string Version,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>The findings of a run.</summary>
public sealed record FindingListResponse(IReadOnlyList<FindingResponse> Items);

/// <summary>The operations of targets, runs and findings (PRD sections 4.1, 4.2, 4.6 and 6).</summary>
public static class ReviewEndpoints
{
    private const string Module = ReviewsEndpoints.Module;
    private const string CursorPurpose = "reviews-targets";

    private static readonly ListQuerySpec TargetSpec = new()
    {
        Sortable = ["createdAt"],
        DefaultSort = new ListSort("createdAt", Descending: true),
    };

    /// <summary>Maps the operations.</summary>
    public static IEndpointRouteBuilder MapReviewOperations(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapGet("/api/v1/review-targets", (Func<HttpContext, ReviewTargetService, ListCursorCodec, Task<IResult>>)ListTargetsAsync)
            .RequirePermission(ReviewPermissions.TargetsRead)
            .EolentOperation(Module, "reviewsTargetsList", Tenancy.TenantScoped, "ReviewTarget", "The review targets, newest first.")
            .EolentList(TargetSpec)
            .Produces<ReviewTargetListResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/review-targets", (Func<HttpContext, ReviewTargetService, Task<IResult>>)CreateTargetAsync)
            .RequirePermission(ReviewPermissions.TargetsManage)
            .EolentOperation(Module, "reviewsTargetsCreate", Tenancy.TenantScoped, "ReviewTarget", "Make a project of sources a review target (T1).")
            .Idempotent()
            .Accepts<CreateReviewTarget>("application/json")
            .EmitsETag()
            .Produces<ReviewTargetResponse>(StatusCodes.Status201Created);
        endpoints.MapGet("/api/v1/review-targets/{targetId}", (Func<string, HttpContext, ReviewTargetService, Task<IResult>>)GetTargetAsync)
            .RequirePermission(ReviewPermissions.TargetsRead)
            .EolentOperation(Module, "reviewsTargetsGet", Tenancy.TenantScoped, "ReviewTarget", "One review target.")
            .EmitsETag()
            .Produces<ReviewTargetResponse>(StatusCodes.Status200OK);
        endpoints.MapPatch("/api/v1/review-targets/{targetId}", (Func<string, HttpContext, ReviewTargetService, Task<IResult>>)UpdateTargetAsync)
            .RequirePermission(ReviewPermissions.TargetsManage)
            .EolentOperation(Module, "reviewsTargetsUpdate", Tenancy.TenantScoped, "ReviewTarget", "Change a target's options, disable or enable it (T2, T3; JSON Merge Patch).")
            .Accepts<JsonElement>("application/merge-patch+json", "application/json")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<ReviewTargetResponse>(StatusCodes.Status200OK);

        endpoints.MapGet("/api/v1/review-runs", (Func<HttpContext, ReviewRunService, Task<IResult>>)ListRunsAsync)
            .RequirePermission(ReviewPermissions.RunsRead)
            .EolentOperation(Module, "reviewsRunsList", Tenancy.TenantScoped, "ReviewRun", "The newest 100 runs of a pull request (query pullRequestId), newest first; hasMore says older ones exist (F1).")
            .WithQueryParameter("pullRequestId", "string", "The pull request whose runs are listed.", required: true, format: "uuid")
            .Produces<ReviewRunListResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/review-runs", (Func<HttpContext, ReviewRunService, Task<IResult>>)RequestRunAsync)
            .RequirePermission(ReviewPermissions.RunsRequest)
            .EolentOperation(Module, "reviewsRunsRequest", Tenancy.TenantScoped, "ReviewRun", "Another round: a manual run of the pull request's current head (R2).")
            .Idempotent()
            .Accepts<RequestReviewRun>("application/json")
            .EmitsETag()
            .Produces<ReviewRunResponse>(StatusCodes.Status201Created);
        endpoints.MapGet("/api/v1/review-runs/{runId}", (Func<string, HttpContext, ReviewRunService, Task<IResult>>)GetRunAsync)
            .RequirePermission(ReviewPermissions.RunsRead)
            .EolentOperation(Module, "reviewsRunsGet", Tenancy.TenantScoped, "ReviewRun", "One run.")
            .EmitsETag()
            .Produces<ReviewRunResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/review-runs/{runId}/cancel", (Func<string, HttpContext, ReviewRunService, Task<IResult>>)CancelRunAsync)
            .RequirePermission(ReviewPermissions.RunsCancel)
            .EolentOperation(Module, "reviewsRunsCancel", Tenancy.TenantScoped, "ReviewRun", "Cancel a run that is waiting, queued or running (R7).")
            .EmitsETag()
            .Produces<ReviewRunResponse>(StatusCodes.Status200OK);

        endpoints.MapGet("/api/v1/review-runs/{runId}/findings", (Func<string, HttpContext, FindingService, Task<IResult>>)ListFindingsAsync)
            .RequirePermission(ReviewPermissions.FindingsRead)
            .EolentOperation(Module, "reviewsFindingsList", Tenancy.TenantScoped, "Finding", "The findings of a run by severity, file and line; filters unresolved=true and severity (F2).")
            .WithQueryParameter("unresolved", "boolean", "true: only the findings not resolved yet.")
            .WithQueryParameter("severity", "string", "Only the findings of this severity: critical, warning, info or nitpick.")
            .Produces<FindingListResponse>(StatusCodes.Status200OK);
        endpoints.MapPatch("/api/v1/review-findings/{findingId}", (Func<string, HttpContext, FindingService, Task<IResult>>)ResolveFindingAsync)
            .RequirePermission(ReviewPermissions.FindingsResolve)
            .EolentOperation(Module, "reviewsFindingsResolve", Tenancy.TenantScoped, "Finding", "Mark a finding resolved or not resolved again (F3; JSON Merge Patch of isResolved).")
            .Accepts<JsonElement>("application/merge-patch+json", "application/json")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<FindingResponse>(StatusCodes.Status200OK);
        return endpoints;
    }

    /// <summary>A target as the API shows it.</summary>
    public static ReviewTargetResponse Show(ReviewTarget t)
    {
        ArgumentNullException.ThrowIfNull(t);
        return new(t.Id, t.ProjectId, t.IsEnabled, t.AutomaticReviews, t.ReviewForksAutomatically, t.WaitForChecks, t.IgnoredChecks, t.Model, t.Version, t.CreatedAt, t.UpdatedAt);
    }

    /// <summary>A run as the API shows it.</summary>
    public static ReviewRunResponse Show(ReviewRun r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new(r.Id, r.ProjectId, r.PullRequestId, r.PullRequestNumber, r.HeadCommit, r.TargetBranch, r.BaseCommit, r.IsFromFork, Codes.Of(r.Trigger), Codes.Of(r.TriggerSource),
            r.RequestedBy, Codes.Of(r.Status), r.ReasonCode, r.Attempt, r.RepeatOfRunId, r.StopRequested, r.Model, r.InputTokens, r.OutputTokens, r.CostUsd, r.PromptVersion, r.Summary, r.FindingsDropped,
            r.FindingsOverLimit, r.Notes, r.QueuedAt, r.StartedAt, r.FinishedAt, r.Version, r.CreatedAt, r.UpdatedAt);
    }

    /// <summary>A finding as the API shows it.</summary>
    public static FindingResponse Show(Finding f)
    {
        ArgumentNullException.ThrowIfNull(f);
        return new(f.Id, f.RunId, f.Ordinal, f.File, f.StartLine, f.EndLine, Codes.Of(f.Severity), f.Confidence, f.Type, f.Category, f.Title, f.Comment, f.Evidence, f.Verification,
            f.SuggestedFix, f.IsResolved, f.ResolvedBy, f.ResolvedAt, f.Version, f.CreatedAt, f.UpdatedAt);
    }

    private static async Task<IResult> ListTargetsAsync(HttpContext context, ReviewTargetService service, ListCursorCodec codec)
    {
        var request = ListQueryParser.Parse(context.Request, TargetSpec);
        var sort = request.Sort[0];
        if (request.Sort.Count > 1 || sort.Property != "createdAt" || !sort.Descending)
        {
            throw new EolentValidationException([ValidationItem.InvalidParameter("sort")]);
        }

        PagePosition? after = null;
        if (request.Cursor is not null)
        {
            var position = codec.Decode(CursorPurpose, request, request.Cursor);
            if (position is null || position.Count != 2 || !Guid.TryParse(position[1], out var id)
                || !DateTimeOffset.TryParse(position[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var created))
            {
                throw new EolentValidationException([ValidationItem.InvalidParameter("cursor")]);
            }

            after = new PagePosition(created, id);
        }

        var page = await service.ListAsync(request.Limit, after, context.RequestAborted).ConfigureAwait(false);
        string? next = null;
        if (page.HasMore)
        {
            var last = page.Items[^1];
            next = codec.Encode(CursorPurpose, request, [last.CreatedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture), last.Id.ToString()]);
        }

        return Results.Json(new ReviewTargetListResponse([.. page.Items.Select(Show)], next));
    }

    private static async Task<IResult> CreateTargetAsync(HttpContext context, ReviewTargetService service)
    {
        var request = await context.Request.ReadFromJsonAsync<CreateReviewTarget>(context.RequestAborted).ConfigureAwait(false) ?? throw Malformed();
        var target = await service.CreateAsync(request, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(target);
        return Results.Created($"/api/v1/review-targets/{target.Id}", Show(target));
    }

    private static async Task<IResult> GetTargetAsync(string targetId, HttpContext context, ReviewTargetService service)
    {
        var target = await service.GetRequiredAsync(ParseId(targetId), context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(target);
        return Results.Ok(Show(target));
    }

    private static async Task<IResult> UpdateTargetAsync(string targetId, HttpContext context, ReviewTargetService service)
    {
        var target = await service.GetRequiredAsync(ParseId(targetId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(target);
        var patch = await ReadPatchAsync(context).ConfigureAwait(false);
        var change = new UpdateReviewTarget
        {
            IsEnabled = Flag(patch, "isEnabled"),
            AutomaticReviews = Flag(patch, "automaticReviews"),
            ReviewForksAutomatically = Flag(patch, "reviewForksAutomatically"),
            WaitForChecks = Flag(patch, "waitForChecks"),
            IgnoredChecks = Text(patch, "ignoredChecks", out var clearChecks),
            ClearIgnoredChecks = clearChecks,
            Model = Text(patch, "model", out var clearModel),
            ClearModel = clearModel,
        };
        await service.UpdateAsync(target, change, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(target);
        return Results.Ok(Show(target));
    }

    private static async Task<IResult> ListRunsAsync(HttpContext context, ReviewRunService service)
    {
        if (!Guid.TryParse(context.Request.Query["pullRequestId"].ToString(), out var pullRequestId))
        {
            throw new EolentValidationException([ValidationItem.InvalidParameter("pullRequestId")]);
        }

        var page = await service.ListForPullRequestAsync(pullRequestId, context.RequestAborted).ConfigureAwait(false);
        return Results.Json(new ReviewRunListResponse([.. page.Items.Select(Show)], page.HasMore));
    }

    private static async Task<IResult> RequestRunAsync(HttpContext context, ReviewRunService service)
    {
        var request = await context.Request.ReadFromJsonAsync<RequestReviewRun>(context.RequestAborted).ConfigureAwait(false) ?? throw Malformed();
        if (request.PullRequestId == Guid.Empty)
        {
            throw new EolentValidationException([new ValidationItem("Eolent.Validation.Required", "pullRequestId")]);
        }

        var run = await service.RequestAsync(request.PullRequestId, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(run);
        return Results.Created($"/api/v1/review-runs/{run.Id}", Show(run));
    }

    private static async Task<IResult> GetRunAsync(string runId, HttpContext context, ReviewRunService service)
    {
        var run = await service.GetRequiredAsync(ParseId(runId), context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(run);
        return Results.Ok(Show(run));
    }

    private static async Task<IResult> CancelRunAsync(string runId, HttpContext context, ReviewRunService service)
    {
        var run = await service.GetRequiredAsync(ParseId(runId), context.RequestAborted).ConfigureAwait(false);
        await service.CancelAsync(run, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(run);
        return Results.Ok(Show(run));
    }

    private static async Task<IResult> ListFindingsAsync(string runId, HttpContext context, FindingService service)
    {
        var query = context.Request.Query;
        var unresolved = query["unresolved"].ToString() switch
        {
            "" or "false" => false,
            "true" => true,
            _ => throw new EolentValidationException([ValidationItem.InvalidParameter("unresolved")]),
        };
        Severity? severity = null;
        var text = query["severity"].ToString();
        if (text.Length > 0)
        {
            severity = Enum.GetValues<Severity>().Where(s => Codes.Of(s) == text).Select(static s => (Severity?)s).FirstOrDefault()
                ?? throw new EolentValidationException([ValidationItem.InvalidParameter("severity")]);
        }

        var findings = await service.ListAsync(ParseId(runId), unresolved, severity, context.RequestAborted).ConfigureAwait(false);
        return Results.Json(new FindingListResponse([.. findings.Select(Show)]));
    }

    private static async Task<IResult> ResolveFindingAsync(string findingId, HttpContext context, FindingService service)
    {
        var finding = await service.GetRequiredAsync(ParseId(findingId), context.RequestAborted).ConfigureAwait(false);
        context.Request.CheckIfMatch(finding);
        var patch = await ReadPatchAsync(context).ConfigureAwait(false);
        var resolved = Flag(patch, "isResolved") ?? throw new EolentValidationException([new ValidationItem("Eolent.Validation.Required", "isResolved")]);
        await service.ResolveAsync(finding, resolved, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(finding);
        return Results.Ok(Show(finding));
    }

    private static async Task<JsonElement> ReadPatchAsync(HttpContext context)
    {
        var patch = await JsonSerializer.DeserializeAsync<JsonElement>(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
        return patch.ValueKind == JsonValueKind.Object ? patch : throw Malformed();
    }

    // A flag that is absent is left alone; null or another type is invalid, because a flag cannot be removed.
    private static bool? Flag(JsonElement patch, string name)
    {
        if (!patch.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new EolentValidationException([new ValidationItem("Eolent.Validation.Invalid", name)]),
        };
    }

    // A text that is absent is left alone; null removes it (JSON Merge Patch); another type is invalid.
    private static string? Text(JsonElement patch, string name, out bool clear)
    {
        clear = false;
        if (!patch.TryGetProperty(name, out var value))
        {
            return null;
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
                clear = true;
                return null;
            case JsonValueKind.String:
                return value.GetString();
            default:
                throw new EolentValidationException([new ValidationItem("Eolent.Validation.Invalid", name)]);
        }
    }

    private static EolentValidationException Malformed() => new([new ValidationItem("Eolent.Validation.Malformed")]);

    // An id that is not a UUID names nothing, like an id of another tenant: the same 404.
    private static Guid ParseId(string text) => Guid.TryParse(text, out var id) ? id : throw EolentException.NotFound();
}

/// <summary>The permissions of the module (PRD section 6), the names <c>module.json</c> declares.</summary>
public static class ReviewPermissions
{
    /// <summary>Read targets.</summary>
    public const string TargetsRead = "Reviews.Targets.Read";

    /// <summary>Make a project a target, change its options, disable and enable it.</summary>
    public const string TargetsManage = "Reviews.Targets.Manage";

    /// <summary>Runs and outcomes.</summary>
    public const string RunsRead = "Reviews.Runs.Read";

    /// <summary>Another round (R2).</summary>
    public const string RunsRequest = "Reviews.Runs.Request";

    /// <summary>Cancel a run (R7).</summary>
    public const string RunsCancel = "Reviews.Runs.Cancel";

    /// <summary>The findings of a run.</summary>
    public const string FindingsRead = "Reviews.Findings.Read";

    /// <summary>Resolve a finding (F3).</summary>
    public const string FindingsResolve = "Reviews.Findings.Resolve";
}
