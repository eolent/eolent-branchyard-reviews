using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Api;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Authorization;
using Eolent.Kernel.Data;
using Eolent.Kernel.Data.PostgreSql;
using Eolent.Kernel.Modules;
using Eolent.Kernel.Settings;
using Eolent.Kernel.Tenants;
using Eolent.Kernel.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Branchyard.Reviews.Tests;

/// <summary>
/// The reviews module in a real pipeline (tenancy, authentication, permissions, errors, the data layer on the in-memory provider), as Branchyard's host runs it: what the endpoints do over HTTP.
/// The in-memory provider enforces no unique index, so the rules the database enforces are tested on PostgreSQL.
/// </summary>
public sealed class ReviewsApiHost : IAsyncDisposable
{
    public static readonly Guid Admin = Guid.Parse("a0000000-0000-4000-8000-0000000000aa");

    public static readonly Guid Nobody = Guid.Parse("a0000000-0000-4000-8000-0000000000bb");

    private readonly WebApplication _app;
    private readonly TestTokenIssuer _issuer = new();

    private sealed class Context(DbContextOptions<Context> options, ITenantContext tenant, IModuleCatalog catalog, IEnumerable<IModuleModel> models)
        : EolentDbContext(options, tenant, catalog, models);

    private sealed class Tenants : ITenantDirectory
    {
        private static readonly TenantInfo[] All = [new(ConformanceFixture.TenantA, "alpha", TenantStatus.Active)];

        public Task<TenantInfo?> FindByIdAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(All.FirstOrDefault(t => t.Id == id));

        public Task<TenantInfo?> FindBySlugAsync(string slug, CancellationToken cancellationToken) => Task.FromResult(All.FirstOrDefault(t => t.Slug == slug));
    }

    /// <summary>Starts the host on the in-memory provider, or on PostgreSQL when <paramref name="connectionString"/> is given (a database whose schema the fixture created).</summary>
    public ReviewsApiHost(string? connectionString = null, Action<IServiceCollection>? services = null, IReadOnlyDictionary<string, string?>? configuration = null)
    {
        var builder = WebApplication.CreateBuilder();
        if (configuration is not null)
        {
            builder.Configuration.AddInMemoryCollection(configuration);
        }

        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddEolent(modules => modules.AddModule(new FakeSourcesModule(Projects, PullRequests)).AddModule(new ReviewsModule()));
        builder.Services.AddEolentTenancy();
        builder.Services.AddSingleton<ITenantDirectory, Tenants>();
        builder.Services.AddEolentAuthorization();
        var grants = new InMemoryGrantStore();
        grants.Set(Admin, ConformanceFixture.TenantA, true);
        grants.Set(Nobody, ConformanceFixture.TenantA, false);
        builder.Services.AddSingleton<IGrantStore>(grants);
        builder.Services.AddSingleton<IFeatureOverrideStore, InMemoryFeatureOverrideStore>();
        builder.Services.AddSingleton<ISettingStore, InMemorySettingStore>();
        builder.Services.AddEolentSettings();
        builder.Services.AddEolentListQueries();
        var database = Guid.NewGuid().ToString();
        builder.Services.AddEolentData<Context>((_, options) =>
        {
            if (connectionString is null)
            {
                options.UseInMemoryDatabase(database);
            }
            else
            {
                options.UseEolentPostgreSql(connectionString);
            }
        });
        services?.Invoke(builder.Services);
        builder.Services.AddEolentOutbox();
        builder.Services.AddEolentTestAuthentication(_issuer);
        _app = builder.Build();
        _app.UseEolentProblemDetails();
        _app.UseRouting();
        _app.UseAuthentication();
        _app.UseEolentAuthenticationCheck();
        _app.UseEolentTenancy();
        _app.UseEolentAuthorization();
        _app.MapEolentReviews();
        _app.MapEolentReviewsWorker();
        // Only the operations of this module are described (the fake sources module is hosted for its services); the worker's internal endpoint is excluded from the description.
        _app.MapEolentOpenApi(options =>
        {
            options.Title = "Branchyard Reviews";
            options.CheckManifests = false;
        });
        _app.StartAsync().GetAwaiter().GetResult();
    }

    public FakeProjectLookup Projects { get; } = new();

    public FakePullRequestLookup PullRequests { get; } = new();

    public IServiceProvider Services => _app.Services;

    public HttpClient Anonymous() => _app.GetTestClient();

    public HttpClient Client(Guid subject)
    {
        var client = _app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _issuer.Issue(new TestPrincipal("test", subject, ConformanceFixture.TenantA)));
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _issuer.Dispose();
    }
}
