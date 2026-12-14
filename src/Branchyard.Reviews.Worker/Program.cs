using System;
using System.Net.Http;
using Branchyard.Reviews.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

// The review worker process. Its environment: REVIEWS_WORKER_DATABASE (the application's PostgreSQL), REVIEWS_WORKER_API (the API's internal address) and REVIEWS_WORKER_KEY (the credential
// the API's Reviews:Worker:Key expects). It holds nothing else: no key ring, no LLM key in this build (the fake reviewer), no clone credential.
var builder = Host.CreateApplicationBuilder(args);
string Required(string name) => builder.Configuration[name] is { Length: > 0 } value ? value : throw new InvalidOperationException($"Set {name}.");

var database = Required("REVIEWS_WORKER_DATABASE");
var api = new Uri(Required("REVIEWS_WORKER_API"), UriKind.Absolute);
var key = Required("REVIEWS_WORKER_KEY");

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new WorkerOptions());
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(database));
builder.Services.AddSingleton<RunClaims>();
builder.Services.AddSingleton<IReviewer>(new FakeReviewer());
builder.Services.AddHttpClient(nameof(ApiClient), client => client.BaseAddress = api);
builder.Services.AddSingleton(sp => new ApiClient(sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(ApiClient)), key));
builder.Services.AddSingleton<ReviewWorker>();
builder.Services.AddHostedService<WorkerService>();
builder.Logging.AddSimpleConsole(static o => o.SingleLine = true);

await builder.Build().RunAsync().ConfigureAwait(false);
