using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Branchyard.Reviews.Application;
using Branchyard.Reviews.Domain;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Manifests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Branchyard.Reviews.Api;

/// <summary>An entity as the API shows it: <c>id</c>, <c>createdAt</c> and <c>updatedAt</c> are on every persisted resource (spec/api-conventions.md section 4); <c>version</c> is the concurrency token (section 7), also sent as the <c>ETag</c>.</summary>
public sealed record ReviewTargetResponse(Guid Id, string Name, string Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>The envelope of a list (spec/api-conventions.md section 5).</summary>
public sealed record ReviewTargetListResponse(IReadOnlyList<ReviewTargetResponse> Items, string? NextCursor, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TotalCount = null);

/// <summary>
/// The operations of the entity. Each is declared once, with <c>EolentOperation</c>: the OpenAPI description and the manifest <c>operations</c> are generated from these declarations
/// (run the module's tests with <c>EOLENT_UPDATE_MANIFESTS=1</c> to rewrite <c>module.json</c>, then build and run them again to check).
/// </summary>
public static class ReviewTargetEndpoints
{
    private const string Module = ReviewsEndpoints.Module;

    private const string CursorPurpose = "reviews-reviewtargets";

    private static readonly ListQuerySpec Spec = new()
    {
        Sortable = ["createdAt"],
        DefaultSort = new ListSort("createdAt", Descending: true),
    };

    /// <summary>Maps the operations of the entity.</summary>
    public static IEndpointRouteBuilder MapReviewTargetOperations(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapGet("/api/v1/reviewtargets", (Func<HttpContext, ReviewTargetService, ListCursorCodec, Task<IResult>>)ListAsync)
            .RequirePermission("Reviews.ReviewTargets.Read")
            .EolentOperation(Module, "reviewsReviewTargetsList", Tenancy.TenantScoped, "ReviewTarget", "The ReviewTargets of the current tenant.")
            .EolentList(Spec)
            .Produces<ReviewTargetListResponse>(StatusCodes.Status200OK);
        endpoints.MapPost("/api/v1/reviewtargets", (Func<HttpContext, ReviewTargetService, Task<IResult>>)CreateAsync)
            .RequirePermission("Reviews.ReviewTargets.Create")
            .EolentOperation(Module, "reviewsReviewTargetsCreate", Tenancy.TenantScoped, "ReviewTarget", "Create a ReviewTarget.")
            .Idempotent()
            .Accepts<CreateReviewTarget>("application/json")
            .EmitsETag()
            .Produces<ReviewTargetResponse>(StatusCodes.Status201Created);
        endpoints.MapGet("/api/v1/reviewtargets/{reviewtargetId}", (Func<string, HttpContext, ReviewTargetService, Task<IResult>>)GetAsync)
            .RequirePermission("Reviews.ReviewTargets.Read")
            .EolentOperation(Module, "reviewsReviewTargetsGet", Tenancy.TenantScoped, "ReviewTarget", "One ReviewTarget of the current tenant.")
            .EmitsETag()
            .Produces<ReviewTargetResponse>(StatusCodes.Status200OK);
        endpoints.MapPatch("/api/v1/reviewtargets/{reviewtargetId}", (Func<string, HttpContext, ReviewTargetService, Task<IResult>>)UpdateAsync)
            .RequirePermission("Reviews.ReviewTargets.Update")
            .EolentOperation(Module, "reviewsReviewTargetsUpdate", Tenancy.TenantScoped, "ReviewTarget", "Change a ReviewTarget (JSON Merge Patch).")
            .Accepts<UpdateReviewTarget>("application/merge-patch+json", "application/json")
            .RequiresIfMatch()
            .EmitsETag()
            .Produces<ReviewTargetResponse>(StatusCodes.Status200OK);
        return endpoints;
    }

    private static ReviewTargetResponse Show(ReviewTarget entity) => new(entity.Id, entity.Name, entity.Version, entity.CreatedAt, entity.UpdatedAt);

    private static async Task<IResult> CreateAsync(HttpContext context, ReviewTargetService service)
    {
        // A body that is not JSON is a Malformed validation error (the problem-details middleware); a body that is JSON but not valid is the validator's.
        var request = await context.Request.ReadFromJsonAsync<CreateReviewTarget>(context.RequestAborted).ConfigureAwait(false)
            ?? throw new EolentValidationException([new ValidationItem("Eolent.Validation.Malformed")]);
        var entity = await service.CreateAsync(request, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(entity);
        return Results.Created($"/api/v1/reviewtargets/{entity.Id}", Show(entity));
    }

    private static async Task<IResult> GetAsync(string reviewtargetId, HttpContext context, ReviewTargetService service)
    {
        var entity = await service.GetRequiredAsync(ParseId(reviewtargetId), context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(entity);
        return Results.Ok(Show(entity));
    }

    private static async Task<IResult> UpdateAsync(string reviewtargetId, HttpContext context, ReviewTargetService service)
    {
        var entity = await service.GetRequiredAsync(ParseId(reviewtargetId), context.RequestAborted).ConfigureAwait(false);

        // The precondition comes before the body is looked at: a stale or missing If-Match is 412 or 428 whatever the body says.
        context.Request.CheckIfMatch(entity);

        var patch = await JsonSerializer.DeserializeAsync<JsonElement>(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
        if (patch.ValueKind != JsonValueKind.Object)
        {
            throw new EolentValidationException([new ValidationItem("Eolent.Validation.Malformed")]);
        }

        // JSON Merge Patch: a property that is absent is left alone; a name that is not text is invalid.
        string? name = null;
        if (patch.TryGetProperty("name", out var value))
        {
            name = value.ValueKind == JsonValueKind.String ? value.GetString() : string.Empty;
        }

        await service.UpdateAsync(entity, new UpdateReviewTarget { Name = name }, context.RequestAborted).ConfigureAwait(false);
        context.Response.SetETag(entity);
        return Results.Ok(Show(entity));
    }

    private static async Task<IResult> ListAsync(HttpContext context, ReviewTargetService service, ListCursorCodec codec)
    {
        var request = ListQueryParser.Parse(context.Request, Spec);
        var sort = request.Sort[0];
        if (request.Sort.Count > 1 || sort.Property != "createdAt" || !sort.Descending)
        {
            // The template lists newest first only; add the sorts the entity needs here and in Spec.
            throw new EolentValidationException([ValidationItem.InvalidParameter("sort")]);
        }

        ReviewTargetPosition? after = null;
        if (request.Cursor is not null)
        {
            var position = codec.Decode(CursorPurpose, request, request.Cursor);
            if (position is null || position.Count != 2 || !Guid.TryParse(position[1], out var id)
                || !DateTimeOffset.TryParse(position[0], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var created))
            {
                throw new EolentValidationException([ValidationItem.InvalidParameter("cursor")]);
            }

            after = new ReviewTargetPosition(created, id);
        }

        int? total = request.IncludeTotal ? await service.CountAsync(context.RequestAborted).ConfigureAwait(false) : null;
        var page = await service.ListAsync(request.Limit, after, context.RequestAborted).ConfigureAwait(false);
        string? next = null;
        if (page.HasMore)
        {
            var last = page.Items[^1];
            next = codec.Encode(CursorPurpose, request, [last.CreatedAt.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture), last.Id.ToString()]);
        }

        return Results.Json(new ReviewTargetListResponse([.. page.Items.Select(Show)], next, total));
    }

    // An id that is not a UUID names nothing, like an id of another tenant: the same 404.
    private static Guid ParseId(string text) => Guid.TryParse(text, out var id) ? id : throw EolentException.NotFound();
}
