using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Branchyard.Reviews.Tests;

/// <summary>A Messages API that answers each request with what the test says, and keeps the requests.</summary>
internal sealed class FakeMessagesApi(Func<JsonNode, (HttpStatusCode Status, string Body)> answer) : HttpMessageHandler
{
    private readonly ConcurrentQueue<JsonNode> _requests = new();
    private readonly ConcurrentQueue<string> _betas = new();

    public IReadOnlyList<JsonNode> Requests => [.. _requests];

    public IReadOnlyList<string> BetaHeaders => [.. _betas];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
        _requests.Enqueue(body);
        _betas.Enqueue(string.Join(",", request.Headers.TryGetValues("anthropic-beta", out var v) ? v : []));
        var (status, json) = answer(body);
        return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
