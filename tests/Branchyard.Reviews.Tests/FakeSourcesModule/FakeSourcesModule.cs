using System;
using Branchyard.Sources.Contracts;
using Eolent.Kernel.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Branchyard.Reviews.Tests;

/// <summary>Branchyard's <c>sources</c> module as the reviews module's host sees it: its name in the catalog (the reviews manifest depends on it) and its Contracts, answered by fakes.</summary>
public sealed class FakeSourcesModule(FakeProjectLookup projects, FakePullRequestLookup pullRequests) : EolentModule
{
    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IProjectLookup>(projects);
        services.AddSingleton<IPullRequestLookup>(pullRequests);
    }
}
