using System;
using Branchyard.Reviews.Application;
using Branchyard.Reviews.Contracts;
using Branchyard.Reviews.Infrastructure;
using Eolent.Kernel.Data;
using Eolent.Kernel.Jobs;
using Eolent.Kernel.Modules;
using Eolent.Kernel.Outbox;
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
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IModuleModel, ReviewsModel>());
        services.TryAddScoped<IReviewTargetStore, EfReviewTargetStore>();
        services.TryAddScoped<IReviewRunStore, EfReviewRunStore>();
        services.TryAddScoped<IFindingStore, EfFindingStore>();
        services.TryAddScoped<IReviewOutcomeStore, EfReviewOutcomeStore>();
        services.TryAddScoped<ReviewTargetService>();
        services.TryAddScoped<ReviewRunService>();
        services.TryAddScoped<FindingService>();
        services.TryAddScoped<RunResults>();
        services.TryAddScoped<RunStarter>();
        services.TryAddScoped<IReviewLookup, ReviewLookup>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IEventSubscriber, PullRequestEvents>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IEventSubscriber, ResultSinks>());
        services.TryAddScoped<RunHandoff>();
        services.TryAddScoped<Reaper>();
        services.TryAddScoped<IReviewsConfiguration, SettingsReviewsConfiguration>();
        services.AddEolentJob<ReapStalledJob>(ReapStalledJob.Name);
        services.AddEolentJob<DispatchJob>(DispatchJob.Name);
        // The sources module (or a fake of it in tests) registers IProjectLookup and IPullRequestLookup; other add-ons register their IReviewStartRule and IReviewResultSink.
    }
}
