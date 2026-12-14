using System;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Contracts;
using Branchyard.Reviews.Domain;
using Branchyard.Sources.Contracts;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Outbox;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Validation;
using FluentValidation;

namespace Branchyard.Reviews.Application;

/// <summary>What a client sends to make a project a target (T1, T2); an option left out takes its default.</summary>
public sealed class CreateReviewTarget
{
    /// <summary>The project of <c>sources</c>.</summary>
    public Guid ProjectId { get; init; }

    /// <summary>Enabled; on unless the request says otherwise.</summary>
    public bool? IsEnabled { get; init; }

    /// <summary>Automatic reviews; on by default.</summary>
    public bool? AutomaticReviews { get; init; }

    /// <summary>Review forks automatically; off by default.</summary>
    public bool? ReviewForksAutomatically { get; init; }

    /// <summary>Wait for checks; on by default.</summary>
    public bool? WaitForChecks { get; init; }

    /// <summary>A pattern of check names to ignore.</summary>
    public string? IgnoredChecks { get; init; }

    /// <summary>The model; empty takes the installation's default.</summary>
    public string? Model { get; init; }
}

/// <summary>A change of a target's options (JSON Merge Patch): null leaves an option alone; <see cref="ClearIgnoredChecks"/> and <see cref="ClearModel"/> say that a JSON null removes the value.</summary>
public sealed class UpdateReviewTarget
{
    /// <summary>Enable or disable (T3).</summary>
    public bool? IsEnabled { get; init; }

    /// <summary>Automatic reviews.</summary>
    public bool? AutomaticReviews { get; init; }

    /// <summary>Review forks automatically.</summary>
    public bool? ReviewForksAutomatically { get; init; }

    /// <summary>Wait for checks.</summary>
    public bool? WaitForChecks { get; init; }

    /// <summary>A new pattern of check names to ignore.</summary>
    public string? IgnoredChecks { get; init; }

    /// <summary>The pattern was set to null: no check is ignored.</summary>
    public bool ClearIgnoredChecks { get; init; }

    /// <summary>A new model.</summary>
    public string? Model { get; init; }

    /// <summary>The model was set to null: the installation's default.</summary>
    public bool ClearModel { get; init; }
}

/// <summary>The rules of a new target.</summary>
public sealed class CreateReviewTargetValidator : AbstractValidator<CreateReviewTarget>
{
    /// <summary>Creates the validator.</summary>
    public CreateReviewTargetValidator()
    {
        RuleFor(static e => e.ProjectId).NotEmpty();
        RuleFor(static e => e.IgnoredChecks).MaximumLength(ReviewTargetLimits.IgnoredChecks);
        RuleFor(static e => e.Model).MaximumLength(ReviewTargetLimits.Model);
    }
}

/// <summary>The rules of a change.</summary>
public sealed class UpdateReviewTargetValidator : AbstractValidator<UpdateReviewTarget>
{
    /// <summary>Creates the validator.</summary>
    public UpdateReviewTargetValidator()
    {
        RuleFor(static e => e.IgnoredChecks).MaximumLength(ReviewTargetLimits.IgnoredChecks);
        RuleFor(static e => e.Model).MaximumLength(ReviewTargetLimits.Model);
    }
}

/// <summary>The use cases of targets (T1 to T4).</summary>
public sealed class ReviewTargetService
{
    private readonly IReviewTargetStore _store;
    private readonly IProjectLookup _projects;
    private readonly IUnitOfWork _unit;
    private readonly IIdGenerator _ids;
    private readonly TimeProvider _time;
    private readonly IOutbox _outbox;

    /// <summary>Creates the service.</summary>
    public ReviewTargetService(IReviewTargetStore store, IProjectLookup projects, IUnitOfWork unit, IIdGenerator ids, TimeProvider time, IOutbox outbox)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        _outbox = outbox;
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(time);
        _store = store;
        _projects = projects;
        _unit = unit;
        _ids = ids;
        _time = time;
    }

    /// <summary>Makes a project a target (T1): a project <c>sources</c> does not know is refused, and a project is a target at most once (the unique index stops a race).</summary>
    public async Task<ReviewTarget> CreateAsync(CreateReviewTarget request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        new CreateReviewTargetValidator().Validate(request).ThrowIfInvalid();
        if (await _projects.GetAsync(request.ProjectId, cancellationToken).ConfigureAwait(false) is null)
        {
            throw EolentException.Of(ReviewErrors.ProjectNotFound, 422);
        }

        if (await _store.GetByProjectAsync(request.ProjectId, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw EolentException.Of(ReviewErrors.AlreadyATarget, 409);
        }

        var now = _time.GetUtcNow();
        var target = new ReviewTarget
        {
            Id = _ids.NewId(),
            ProjectId = request.ProjectId,
            IsEnabled = request.IsEnabled ?? true,
            AutomaticReviews = request.AutomaticReviews ?? true,
            ReviewForksAutomatically = request.ReviewForksAutomatically ?? false,
            WaitForChecks = request.WaitForChecks ?? true,
            IgnoredChecks = Blank(request.IgnoredChecks),
            Model = Blank(request.Model),
            CreatedAt = now,
            UpdatedAt = now,
        };
        _store.Add(target);
        Publish(ReviewEventTypes.TargetCreated, target);
        try
        {
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (UniqueViolationException e) when (e.ConstraintName == RunIndexes.TargetOfProject)
        {
            throw EolentException.Of(ReviewErrors.AlreadyATarget, 409);
        }

        return target;
    }

    /// <summary>One target; 404 when there is none.</summary>
    public async Task<ReviewTarget> GetRequiredAsync(Guid id, CancellationToken cancellationToken)
        => await _store.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();

    /// <summary>A page of the targets.</summary>
    public Task<Page<ReviewTarget>> ListAsync(int limit, PagePosition? after, CancellationToken cancellationToken) => _store.ListAsync(limit, after, cancellationToken);

    /// <summary>Changes the options of a loaded target (T2, T3); the caller has checked <c>If-Match</c>.</summary>
    public async Task UpdateAsync(ReviewTarget target, UpdateReviewTarget change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(change);
        new UpdateReviewTargetValidator().Validate(change).ThrowIfInvalid();
        var before = (target.IsEnabled, target.AutomaticReviews, target.ReviewForksAutomatically, target.WaitForChecks, target.IgnoredChecks, target.Model);
        target.IsEnabled = change.IsEnabled ?? target.IsEnabled;
        target.AutomaticReviews = change.AutomaticReviews ?? target.AutomaticReviews;
        target.ReviewForksAutomatically = change.ReviewForksAutomatically ?? target.ReviewForksAutomatically;
        target.WaitForChecks = change.WaitForChecks ?? target.WaitForChecks;
        target.IgnoredChecks = change.ClearIgnoredChecks ? null : change.IgnoredChecks is null ? target.IgnoredChecks : Blank(change.IgnoredChecks);
        target.Model = change.ClearModel ? null : change.Model is null ? target.Model : Blank(change.Model);
        if (before.IsEnabled != target.IsEnabled)
        {
            Publish(target.IsEnabled ? ReviewEventTypes.TargetEnabled : ReviewEventTypes.TargetDisabled, target);
        }

        if ((before.AutomaticReviews, before.ReviewForksAutomatically, before.WaitForChecks, before.IgnoredChecks, before.Model)
            != (target.AutomaticReviews, target.ReviewForksAutomatically, target.WaitForChecks, target.IgnoredChecks, target.Model))
        {
            Publish(ReviewEventTypes.TargetUpdated, target);
        }

        target.UpdatedAt = _time.GetUtcNow();
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private void Publish(string type, ReviewTarget target) => _outbox.Publish(type, new ReviewTargetEventData(target.Id, target.ProjectId), target.Id.ToString());

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
