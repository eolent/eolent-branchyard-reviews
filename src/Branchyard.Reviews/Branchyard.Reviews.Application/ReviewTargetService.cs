using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Contracts;
using Branchyard.Reviews.Domain;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Validation;

namespace Branchyard.Reviews.Application;

/// <summary>The use cases of the entity. A use case validates, changes the entity and commits through the unit of work; the Api layer only translates HTTP.</summary>
public sealed class ReviewTargetService : IReviewTargetLookup
{
    private readonly IReviewTargetStore _store;
    private readonly IUnitOfWork _unit;
    private readonly IIdGenerator _ids;
    private readonly TimeProvider _time;

    /// <summary>Creates the service.</summary>
    public ReviewTargetService(IReviewTargetStore store, IUnitOfWork unit, IIdGenerator ids, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(time);
        _store = store;
        _unit = unit;
        _ids = ids;
        _time = time;
    }

    /// <summary>Creates an entity.</summary>
    public async Task<ReviewTarget> CreateAsync(CreateReviewTarget request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        new CreateReviewTargetValidator().Validate(request).ThrowIfInvalid();
        var now = _time.GetUtcNow();
        var entity = new ReviewTarget { Id = _ids.NewId(), Name = request.Name, CreatedAt = now, UpdatedAt = now };
        _store.Add(entity);
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return entity;
    }

    /// <summary>One entity of the current tenant; <see cref="EolentException.NotFound"/> when there is none (an id of another tenant is the same 404).</summary>
    public async Task<ReviewTarget> GetRequiredAsync(Guid id, CancellationToken cancellationToken)
        => await _store.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();

    /// <summary>Applies a change to a loaded entity and saves it. The caller has already checked the precondition of the version.</summary>
    public async Task UpdateAsync(ReviewTarget entity, UpdateReviewTarget change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(change);
        new UpdateReviewTargetValidator().Validate(change).ThrowIfInvalid();
        if (change.Name is not null)
        {
            entity.Name = change.Name;
            entity.UpdatedAt = _time.GetUtcNow();
        }

        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>How many entities the current tenant has.</summary>
    public Task<int> CountAsync(CancellationToken cancellationToken) => _store.CountAsync(cancellationToken);

    /// <summary>A page of the list.</summary>
    public Task<ReviewTargetPage> ListAsync(int limit, ReviewTargetPosition? after, CancellationToken cancellationToken)
        => _store.ListAsync(limit, after, cancellationToken);

    /// <inheritdoc />
    public async Task<ReviewTargetInfo?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var entity = await _store.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return entity is null ? null : Info(entity);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviewTargetInfo>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ids.Count, IReviewTargetLookup.MaxItems);
        var found = await _store.GetManyAsync(ids, cancellationToken).ConfigureAwait(false);
        return [.. found.Select(Info)];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviewTargetInfo>> SearchAsync(string text, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, IReviewTargetLookup.MaxItems);
        var found = await _store.SearchAsync(text, limit, cancellationToken).ConfigureAwait(false);
        return [.. found.Select(Info)];
    }

    private static ReviewTargetInfo Info(ReviewTarget entity) => new(entity.Id, entity.Name);
}
