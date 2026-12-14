using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Domain;
using Branchyard.Reviews.Infrastructure;
using Eolent.Kernel.Data;
using Eolent.Kernel.Data.PostgreSql;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Tenants;
using Eolent.Kernel.Testing.Data.PostgreSql;
using Microsoft.EntityFrameworkCore;

namespace Branchyard.Reviews.Tests;

/// <summary>The context of the module's model on its own: the host owns the migrations, the tests build the schema from the model.</summary>
public sealed class DataContext(DbContextOptions<DataContext> options, IEnumerable<IModuleModel> models)
    : EolentDbContext(options, new AmbientTenantContext(), null, models);

/// <summary>One PostgreSQL server in Docker for all tests of the collection and a database of its own per test.</summary>
public sealed class PostgreSqlFixture : IAsyncLifetime, IAsyncDisposable
{
    private readonly PostgreSqlTestServer _server = new();

    public Task InitializeAsync() => _server.StartAsync();

    public async Task DisposeAsync() => await _server.DisposeAsync();

    ValueTask IAsyncDisposable.DisposeAsync() => _server.DisposeAsync();

    public string ConnectionString(string name) => _server.Database(name, static connectionString =>
    {
        var builder = new DbContextOptionsBuilder<DataContext>();
        builder.UseEolentPostgreSql(connectionString);
        using var context = new DataContext(builder.Options, [new ReviewsModel()]);
        context.Database.EnsureCreated();
    });
}

[CollectionDefinition("postgresql")]
public sealed class PostgreSqlGroup : ICollectionFixture<PostgreSqlFixture>
{
}

/// <summary>The module's model on a real PostgreSQL: the schema is created, rows go in and out, and the constraints and unique indexes of the ERD hold where the in-memory provider checks nothing.</summary>
[Collection("postgresql")]
[Trait("Category", "Database")]
public sealed class PostgreSqlTests(PostgreSqlFixture fixture)
{
    private static readonly Guid TenantA = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");

    [Fact]
    public async Task The_schema_is_created_from_the_model_and_a_row_round_trips()
    {
        var builder = new DbContextOptionsBuilder<DataContext>();
        builder.UseEolentPostgreSql(fixture.ConnectionString(nameof(The_schema_is_created_from_the_model_and_a_row_round_trips)));
        var now = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
        var id = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        using (AmbientTenantContext.Use(TenantA))
        {
            await using (var context = new DataContext(builder.Options, [new ReviewsModel()]))
            {
                context.Add(new ReviewTarget { Id = id, ProjectId = project, IgnoredChecks = "lint*", CreatedAt = now, UpdatedAt = now });
                await context.SaveChangesAsync();
            }

            await using (var context = new DataContext(builder.Options, [new ReviewsModel()]))
            {
                var row = await context.Set<ReviewTarget>().SingleAsync(r => r.Id == id);
                Assert.Equal(project, row.ProjectId);
                Assert.Equal("lint*", row.IgnoredChecks);
                Assert.True(row.IsEnabled);
                Assert.False(row.ReviewForksAutomatically);
                Assert.Equal(TenantA, row.TenantId);
            }
        }
    }

    // The cursor's tie-break (Id) is compared by the database, in the same order it sorts by: rows of one instant are neither skipped nor repeated across pages.
    [Fact]
    public async Task Keyset_pages_of_rows_with_the_same_instant_hold_every_row_once()
    {
        var builder = new DbContextOptionsBuilder<DataContext>();
        builder.UseEolentPostgreSql(fixture.ConnectionString(nameof(Keyset_pages_of_rows_with_the_same_instant_hold_every_row_once)));
        var now = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
        using (AmbientTenantContext.Use(TenantA))
        {
            var ids = Enumerable.Range(0, 7).Select(static _ => Guid.CreateVersion7()).ToList();
            await using (var context = new DataContext(builder.Options, [new ReviewsModel()]))
            {
                context.AddRange(ids.Select(id => new ReviewTarget { Id = id, ProjectId = Guid.CreateVersion7(), CreatedAt = now, UpdatedAt = now }));
                await context.SaveChangesAsync();
            }

            var seen = new List<Guid>();
            Branchyard.Reviews.Application.PagePosition? after = null;
            while (true)
            {
                await using var context = new DataContext(builder.Options, [new ReviewsModel()]);
                var page = await new EfReviewTargetStore(context).ListAsync(3, after, CancellationToken.None);
                seen.AddRange(page.Items.Select(static r => r.Id));
                if (!page.HasMore)
                {
                    break;
                }

                var last = page.Items[^1];
                after = new(last.CreatedAt, last.Id);
            }

            Assert.Equal(ids.Count, seen.Count);
            Assert.Equal(ids.OrderBy(static i => i).ToHashSet(), seen.ToHashSet());
        }
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    private DbContextOptions<DataContext> Options(string name)
    {
        var builder = new DbContextOptionsBuilder<DataContext>();
        builder.UseEolentPostgreSql(fixture.ConnectionString(name));
        return builder.Options;
    }

    private static ReviewRun Run(Guid pullRequest, string head, string? skippedFor = null)
        => ReviewRun.New(Guid.CreateVersion7(), Guid.CreateVersion7(), pullRequest, 7, head, "main", false, RunTrigger.Automatic, RunTriggerSource.Event, null, null, skippedFor, Now);

    private static async Task<bool> SavesAsync(DbContextOptions<DataContext> options, params object[] rows)
    {
        await using var context = new DataContext(options, [new ReviewsModel()]);
        context.AddRange(rows);
        try
        {
            await context.SaveChangesAsync();
            return true;
        }
        catch (Exception e) when (e is DbUpdateException or UniqueViolationException)
        {
            return false;
        }
    }

    // R4, R3 rule 6: the partial unique index is what keeps two decisions at the same moment from both starting a run.
    [Fact]
    public async Task R4_a_pull_request_has_at_most_one_run_in_progress_that_is_not_being_stopped()
    {
        var options = Options(nameof(R4_a_pull_request_has_at_most_one_run_in_progress_that_is_not_being_stopped));
        var pullRequest = Guid.CreateVersion7();
        using (AmbientTenantContext.Use(TenantA))
        {
            var first = Run(pullRequest, "aaa");
            Assert.True(await SavesAsync(options, first));
            Assert.False(await SavesAsync(options, Run(pullRequest, "bbb")));
            Assert.True(await SavesAsync(options, Run(pullRequest, "bbb", ReasonCodes.Draft)));
            Assert.True(await SavesAsync(options, Run(Guid.CreateVersion7(), "aaa")));

            await using (var context = new DataContext(options, [new ReviewsModel()]))
            {
                var row = await context.Set<ReviewRun>().SingleAsync(r => r.Id == first.Id);
                row.Claim("worker-1", Now);
                row.Supersede(Now);
                await context.SaveChangesAsync();
            }

            Assert.True(await SavesAsync(options, Run(pullRequest, "ccc")));
        }
    }

    [Fact]
    public async Task Enums_are_stored_as_codes_and_the_checks_of_the_ERD_hold()
    {
        var options = Options(nameof(Enums_are_stored_as_codes_and_the_checks_of_the_ERD_hold));
        using (AmbientTenantContext.Use(TenantA))
        {
            var run = Run(Guid.CreateVersion7(), "aaa", ReasonCodes.FromFork);
            Assert.True(await SavesAsync(options, run));
            await using (var context = new DataContext(options, [new ReviewsModel()]))
            {
                var stored = await context.Database.SqlQuery<string>($"select \"Status\" as \"Value\" from reviews_runs where \"Id\" = {run.Id}").SingleAsync();
                Assert.Equal("skipped", stored);
            }

            var broken = Run(Guid.CreateVersion7(), "aaa", ReasonCodes.FromFork);
            broken.ReasonCode = null;
            Assert.False(await SavesAsync(options, broken));

            var person = Run(Guid.CreateVersion7(), "aaa");
            person.TriggerSource = RunTriggerSource.Ui;
            Assert.False(await SavesAsync(options, person));

            var project = Guid.CreateVersion7();
            Assert.True(await SavesAsync(options, new ReviewTarget { Id = Guid.CreateVersion7(), ProjectId = project, CreatedAt = Now, UpdatedAt = Now }));
            Assert.False(await SavesAsync(options, new ReviewTarget { Id = Guid.CreateVersion7(), ProjectId = project, CreatedAt = Now, UpdatedAt = Now }));
        }
    }
}
