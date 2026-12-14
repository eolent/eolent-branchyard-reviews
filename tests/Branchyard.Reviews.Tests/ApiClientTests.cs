using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Reviews.Worker;

namespace Branchyard.Reviews.Tests;

/// <summary>X7: a finished review is not given up on one server error or a lost connection; a refusal is not repeated.</summary>
public sealed class ApiClientTests
{
    private static readonly ClaimedRun Run = new(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), 7, "aaa111", "main", null);

    private static readonly TimeSpan[] NoWaits = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero];

    private sealed class Scripted(params Func<HttpResponseMessage>[] answers) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("the-key-of-the-worker", Assert.Single(request.Headers.GetValues(ApiClient.KeyHeader)));
            var answer = answers[Math.Min(Calls, answers.Length - 1)];
            Calls++;
            return Task.FromResult(answer());
        }
    }

    private static Func<HttpResponseMessage> Status(HttpStatusCode code) => () => new HttpResponseMessage(code);

    private static Func<HttpResponseMessage> Dropped() => () => throw new HttpRequestException("The connection dropped.");

    private static (ApiClient Client, Scripted Handler) Client(params Func<HttpResponseMessage>[] answers)
    {
        var handler = new Scripted(answers);
        return (new ApiClient(new HttpClient(handler) { BaseAddress = new Uri("http://api.test/") }, "the-key-of-the-worker", NoWaits), handler);
    }

    public static TheoryData<string, Func<HttpResponseMessage>[], ReportOutcome, int> Retried() => new()
    {
        { "a server error, then taken", [Status(HttpStatusCode.ServiceUnavailable), Status(HttpStatusCode.NoContent)], ReportOutcome.Taken, 2 },
        { "a dropped connection, then taken", [Dropped(), Status(HttpStatusCode.NoContent)], ReportOutcome.Taken, 2 },
        { "taken before the connection dropped: the repeat finds the run ended", [Dropped(), Status(HttpStatusCode.Conflict)], ReportOutcome.NotClaimed, 2 },
        { "a conflict is not repeated", [Status(HttpStatusCode.Conflict)], ReportOutcome.NotClaimed, 1 },
    };

    [Theory]
    [MemberData(nameof(Retried))]
    public async Task X7_a_report_is_sent_again_after_a_server_error_or_no_answer(string name, Func<HttpResponseMessage>[] answers, ReportOutcome expected, int calls)
    {
        _ = name;
        var (client, handler) = Client(answers);
        Assert.Equal(expected, await client.StoppedAsync(Run, "worker-1", CancellationToken.None));
        Assert.Equal(calls, handler.Calls);
    }

    [Fact]
    public async Task X7_the_client_gives_up_after_three_repeats()
    {
        var (client, handler) = Client(Status(HttpStatusCode.BadGateway));
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => client.StoppedAsync(Run, "worker-1", CancellationToken.None));
        Assert.Equal(HttpStatusCode.BadGateway, e.StatusCode);
        Assert.Equal(4, handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task X4_a_refusal_of_the_worker_is_not_repeated_and_stops_the_worker(HttpStatusCode refusal)
    {
        var (client, handler) = Client(Status(refusal));
        await Assert.ThrowsAsync<WorkerRefusedException>(() => client.StoppedAsync(Run, "worker-1", CancellationToken.None));
        Assert.Equal(1, handler.Calls);
    }
}
