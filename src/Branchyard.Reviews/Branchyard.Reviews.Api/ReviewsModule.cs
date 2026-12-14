using System;
using Branchyard.Reviews.Application;
using Branchyard.Reviews.Contracts;
using Branchyard.Reviews.Infrastructure;
using Eolent.Kernel.Data;
using Eolent.Kernel.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Branchyard.Reviews.Api;

/// <summary>
/// The Reviews module. Add it with <c>builder.AddModule(new ReviewsModule())</c>; the application's context must be given the module's model (<c>IModuleModel</c>), which this registers.
/// Map the operations with <c>endpoints.MapEolentReviews()</c> and call <c>AddEolentListQueries()</c> for their cursors.
/// </summary>
public sealed class ReviewsModule : EolentModule
{
    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IModuleModel, ReviewTargetModel>());
        services.TryAddScoped<IReviewTargetStore, EfReviewTargetStore>();
        services.TryAddScoped<ReviewTargetService>();

        // Other modules use this one only through its Contracts project (ADR 0009).
        services.TryAddScoped<IReviewTargetLookup>(static provider => provider.GetRequiredService<ReviewTargetService>());
    }
}
