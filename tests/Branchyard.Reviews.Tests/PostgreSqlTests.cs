using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Domain;
using Branchyard.Reviews.Infrastructure;
using Eolent.Kernel.Data;
using Eolent.Kernel.Data.PostgreSql;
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
        using var context = new DataContext(builder.Options, [new ReviewTargetModel()]);
        context.Database.EnsureCreated();
    });
}

[CollectionDefinition("postgresql")]
public sealed class PostgreSqlGroup : ICollectionFixture<PostgreSqlFixture>
{
}

/// <summary>The module's model on a real PostgreSQL. The constraints of the ERD come with the model; this proves the schema is created and a row goes in and out.</summary>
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
        using (AmbientTenantContext.Use(TenantA))
        {
            await using (var context = new DataContext(builder.Options, [new ReviewTargetModel()]))
            {
                context.Add(new ReviewTarget { Id = id, Name = "main", CreatedAt = now, UpdatedAt = now });
                await context.SaveChangesAsync();
            }

            await using (var context = new DataContext(builder.Options, [new ReviewTargetModel()]))
            {
                var row = await context.Set<ReviewTarget>().SingleAsync(r => r.Id == id);
                Assert.Equal("main", row.Name);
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
            await using (var context = new DataContext(builder.Options, [new ReviewTargetModel()]))
            {
                context.AddRange(ids.Select(id => new ReviewTarget { Id = id, Name = "t", CreatedAt = now, UpdatedAt = now }));
                await context.SaveChangesAsync();
            }

            var seen = new List<Guid>();
            Branchyard.Reviews.Application.ReviewTargetPosition? after = null;
            while (true)
            {
                await using var context = new DataContext(builder.Options, [new ReviewTargetModel()]);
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
}
