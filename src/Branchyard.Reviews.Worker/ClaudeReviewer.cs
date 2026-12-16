using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;

namespace Branchyard.Reviews.Worker;

/// <summary>
/// How the LLM reviewer calls the model. The default model is Claude Sonnet 5.5 (plan decision D8); if its results disappoint on the evaluation or on real pull requests, Claude Opus 5.5 is the
/// one to try (a setting, no release).
/// </summary>
/// <param name="Model">The model id.</param>
/// <param name="Effort">The effort: <c>low</c>, <c>medium</c>, <c>high</c>, <c>xhigh</c> or <c>max</c>.</param>
/// <param name="MaxTokens">The most output tokens (thinking included) of one model turn.</param>
/// <param name="MaxFindTurns">The most model turns of the find pass; the last one must answer.</param>
/// <param name="MaxCheckTurns">The most model turns of one check.</param>
/// <param name="MaxChecks">The most candidates checked in one run (<c>Reviews.MaxChecksPerRun</c>); those the find pass calls critical go first, then the most confident; the others are left out.</param>
/// <param name="CheckParallelism">How many checks run at once.</param>
/// <param name="MaxToolCharacters">The most characters of tool answers in one session, all of which every later turn sends again; after them the model must answer.</param>
/// <param name="SecondLook">Whether a second find session looks for what the first one missed.</param>
public sealed record ClaudeReviewerOptions(
    string Model = ClaudeReviewerOptions.DefaultModel,
    string Effort = "high",
    int MaxTokens = 16_000,
    int MaxFindTurns = 40,
    int MaxCheckTurns = 20,
    int MaxChecks = 20,
    int CheckParallelism = 4,
    int MaxToolCharacters = 400_000,
    bool SecondLook = true)
{
    /// <summary>The default model (D8).</summary>
    public const string DefaultModel = "claude-sonnet-5-5";
}

/// <summary>What one LLM review did besides its answer: how many candidates the find pass reported, how many the checks dropped, how many were left unchecked over the limit.</summary>
public sealed record ClaudeReview(ReviewerReply Reply, int Candidates, int DroppedByCheck, int LeftOut, int ToolCalls)
{
    /// <summary>Every candidate of the find pass and what became of it, for an evaluation to see where a problem was lost. Not sent to the API.</summary>
    public IReadOnlyList<CandidateOutcome> Outcomes { get; init; } = [];
}

/// <summary>
/// What became of one candidate: <c>kept</c> (true, by its check; the API still applies the confidence cut-off), <c>dropped</c> (not confirmed), <c>intended</c> (true and minor, and a text that
/// was found says it is wanted), <c>leftOut</c> (over the limit of checks) or <c>notChecked</c> (a prompt injection).
/// </summary>
/// <param name="Candidate">The finding as the find pass reported it, with that pass's severity and confidence.</param>
/// <param name="Outcome">One of the words above.</param>
/// <param name="Reason">The check's reason; null without a check.</param>
/// <param name="CheckConfidence">The check's confidence; null without one.</param>
public sealed record CandidateOutcome(CandidateFinding Candidate, string Outcome, string? Reason = null, decimal? CheckConfidence = null)
{
    /// <summary>The check's decision: <c>confirmed</c>, <c>intended</c> or <c>notConfirmed</c>.</summary>
    public string? Decision { get; init; }

    /// <summary>The severity of the answer: the check's, one level down when the outcome is wanted.</summary>
    public string? Severity { get; init; }

    /// <summary>The sentence that says the outcome is wanted, as the check quotes it.</summary>
    public string? Quote { get; init; }

    /// <summary>Whether the quote was found in the pull request's text or in a file of the repository; null without a quote to look up.</summary>
    public bool? QuoteFound { get; init; }
}

/// <summary>
/// The LLM reviewer's two passes over one change (docs/plans/review-prompt.md, section 4). The find pass is a session with the read-only tools and a second one that looks for what
/// the first missed; every candidate then gets a fresh check session that says whether it is true and how much it matters, and the true ones are answered, with the check's severity, confidence,
/// verification and fix.
/// A prompt-injection finding is not checked: what it reports is the text itself, which the API replaces with its own (X6). The answer is what <see cref="IReviewer"/> hands to the API,
/// which checks it (X6); nothing is checked here.
/// </summary>
public sealed class ClaudeReviewer(AnthropicClient client, ClaudeReviewerOptions? options = null)
{
    private const string FallbackBeta = "server-side-fallback-2026-07-01";
    private readonly ClaudeReviewerOptions _options = options ?? new ClaudeReviewerOptions();

    /// <summary>Reviews a change whose repository (at the head) is reachable through <paramref name="tools"/>.</summary>
    public async Task<ClaudeReview> ReviewAsync(PromptPullRequest pullRequest, BuiltPrompt findPrompt, RepositoryTools tools, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pullRequest);
        ArgumentNullException.ThrowIfNull(findPrompt);
        ArgumentNullException.ThrowIfNull(tools);
        return await WithUsageAsync(spend => ReviewAsync(pullRequest, findPrompt, tools, spend, cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>The checks alone, on candidates that an earlier find pass reported: what an evaluation runs after a change that does not touch the find pass.</summary>
    public async Task<ClaudeReview> RecheckAsync(PromptPullRequest pullRequest, string? summary, IReadOnlyList<CandidateFinding> candidates, RepositoryTools tools, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pullRequest);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(tools);
        return await WithUsageAsync(spend => CheckAsync(pullRequest, summary, [.. candidates], tools, spend, cancellationToken)).ConfigureAwait(false);
    }

    private async Task<ClaudeReview> WithUsageAsync(Func<Spend, Task<ClaudeReview>> review)
    {
        var spend = new Spend();
        try
        {
            return await review(spend).ConfigureAwait(false);
        }
        catch (ReviewerFailedException e)
        {
            throw new ReviewerFailedException(e.ReasonCode, e.Message) { Usage = UsageOf(spend) };
        }
        catch (AnthropicException e)
        {
            // Any other error of the SDK, such as a response it cannot read (it reads some fields only when they are used, so not only in the call itself).
            throw new ReviewerFailedException(WorkerFailureCodes.ReviewerError, e.Message) { Usage = UsageOf(spend) };
        }
    }

    private Usage UsageOf(Spend spend) => new(_options.Model, spend.InputTokens, spend.OutputTokens, spend.CostUsd, ReviewPrompt.Version);

    private async Task<ClaudeReview> ReviewAsync(PromptPullRequest pullRequest, BuiltPrompt findPrompt, RepositoryTools tools, Spend spend, CancellationToken cancellationToken)
    {
        var find = await SessionAsync(findPrompt, FindSchema, tools, _options.MaxFindTurns, spend, cancellationToken).ConfigureAwait(false);
        var answer = ParseObject(find) ?? throw new ReviewerFailedException("invalidAnswer", "The find pass did not answer with a JSON object.");
        var summary = answer.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        var candidates = Candidates(answer);
        if (_options.SecondLook)
        {
            var second = await SessionAsync(findPrompt, FindSchema, tools, _options.MaxFindTurns, spend, cancellationToken, ReviewPrompt.SecondLook(candidates))
                .ConfigureAwait(false);
            var more = Candidates(ParseObject(second) ?? throw new ReviewerFailedException("invalidAnswer", "The second look did not answer with a JSON object."));

            // The prompt asks for new problems only. One restated under the same title is dropped here; the same lines alone prove nothing, because two problems can share them.
            candidates.AddRange(more.Where(m => !candidates.Any(c => c.File == m.File && string.Equals(c.Title, m.Title, StringComparison.OrdinalIgnoreCase))).ToList());
        }

        return await CheckAsync(pullRequest, summary, candidates, tools, spend, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ClaudeReview> CheckAsync(PromptPullRequest pullRequest, string? summary, List<CandidateFinding> candidates, RepositoryTools tools, Spend spend, CancellationToken cancellationToken)
    {
        var injections = candidates.Where(static c => IsInjection(c)).ToList();

        // The find pass's choice between warning and info is often wrong, so it does not decide what is checked.
        var toCheck = candidates.Where(static c => !IsInjection(c))
            .OrderBy(static c => IsCritical(c.Severity) ? 0 : 1).ThenByDescending(static c => c.Confidence ?? 0m)
            .ToList();
        var leftOut = Math.Max(0, toCheck.Count - _options.MaxChecks);
        List<CandidateOutcome> outcomes =
        [
            .. injections.Select(static c => new CandidateOutcome(c, "notChecked")),
            .. toCheck.Skip(_options.MaxChecks).Select(static c => new CandidateOutcome(c, "leftOut")),
        ];
        toCheck = toCheck.Take(_options.MaxChecks).ToList();

        using var gate = new SemaphoreSlim(Math.Max(1, _options.CheckParallelism));
        var checks = await Task.WhenAll(toCheck.Select(async c =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var text = await SessionAsync(ReviewPrompt.Check(pullRequest, c), CheckSchema, tools, _options.MaxCheckTurns, spend, cancellationToken).ConfigureAwait(false);
                return (c, Verdict: ParseObject(text) ?? throw new ReviewerFailedException("invalidAnswer", "A check did not answer with a JSON object."));
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);

        var findings = new List<object>();
        findings.AddRange(injections.Select(static c => Finding(c, c.Severity, c.Confidence, null, null)));
        var dropped = 0;
        foreach (var (c, verdict) in checks)
        {
            var outcome = Outcome(pullRequest, c, verdict, tools);
            outcomes.Add(outcome);
            if (outcome.Outcome != "kept")
            {
                dropped++;
                continue;
            }

            findings.Add(Finding(c, outcome.Severity!, outcome.CheckConfidence, Text(verdict, "verification"), Text(verdict, "suggestedFix")));
        }

        var reply = new ReviewerReply(
            JsonSerializer.SerializeToElement(new { summary, findings }),
            UsageOf(spend));
        return new ClaudeReview(reply, candidates.Count, dropped, leftOut, spend.ToolCalls) { Outcomes = outcomes };
    }

    /// <summary>
    /// What a check's answer makes of a candidate (section 4 of the plan). A quote that says the outcome is wanted takes a finding one level down, and only when it can be found: the author can
    /// write it in the same change, so it never removes a warning or a critical finding.
    /// </summary>
    private static CandidateOutcome Outcome(PromptPullRequest pullRequest, CandidateFinding candidate, JsonElement verdict, RepositoryTools tools)
    {
        var decision = Text(verdict, "decision");
        if (decision is not ("confirmed" or "intended" or "notConfirmed"))
        {
            // Not a drop: the check did not decide anything, so the answer is as unusable as one that is not JSON.
            throw new ReviewerFailedException("invalidAnswer", "A check did not answer with a known decision.");
        }

        var severity = Text(verdict, "severity")?.ToLowerInvariant() is { } s && s is "critical" or "warning" or "info" ? s : candidate.Severity;
        var outcome = new CandidateOutcome(candidate, "kept", Text(verdict, "reason"), Number(verdict, "confidence")) { Decision = decision, Severity = severity };
        if (decision == "confirmed")
        {
            return outcome;
        }

        if (decision == "notConfirmed")
        {
            return outcome with { Outcome = "dropped" };
        }

        var quote = Text(verdict, "quote");
        var found = quote is not null && (RepositoryTools.TextHasQuote(pullRequest.Title + "\n" + pullRequest.Description, quote) || tools.HasQuote(quote));
        outcome = outcome with { Quote = quote, QuoteFound = found };
        return !found || IsCritical(severity) ? outcome
            : string.Equals(severity, "warning", StringComparison.OrdinalIgnoreCase) ? outcome with { Severity = "info" }
            : outcome with { Outcome = "intended" };
    }

    /// <summary>One session: the prompt, then tool calls until the model answers; returns the text of its answer.</summary>
    private async Task<string> SessionAsync(BuiltPrompt prompt, Dictionary<string, JsonElement> schema, RepositoryTools tools, int maxTurns, Spend spend, CancellationToken cancellationToken,
        string? more = null)
    {
        // The second look repeats the first user message as its own block, so the API reads the change from its cache.
        List<BetaContentBlockParam> first = [new BetaTextBlockParam { Text = prompt.User }];
        if (more is not null)
        {
            first.Add(new BetaTextBlockParam { Text = more });
        }

        List<BetaMessageParam> messages = [new BetaUserMessageParam { Content = first }];
        var lastTurn = false;
        var characters = 0;
        for (var turn = 1; ; turn++)
        {
            var response = await CreateAsync(prompt.System, schema, messages, lastTurn, cancellationToken).ConfigureAwait(false);
            spend.Add(response);
            var stop = response.StopReason?.Raw();
            if (stop == "refusal")
            {
                throw new ReviewerFailedException(WorkerFailureCodes.ReviewerError, "The model declined to review this change.");
            }

            var uses = new List<BetaToolUseBlock>();
            var text = new StringBuilder();
            foreach (var block in response.Content)
            {
                if (block.TryPickToolUse(out var use))
                {
                    uses.Add(use);
                }
                else if (block.TryPickText(out var t))
                {
                    text.Append(t.Text);
                }
            }

            if (stop == "max_tokens")
            {
                throw new ReviewerFailedException("invalidAnswer", "The model's answer was cut at the output limit.");
            }

            if (stop != "tool_use" || uses.Count == 0)
            {
                return text.ToString();
            }

            if (lastTurn)
            {
                throw new ReviewerFailedException("invalidAnswer", "The model kept calling tools after its last turn.");
            }

            messages.Add(new BetaAssistantMessageParam { Content = response.Content.Select(static b => new BetaContentBlockParam(b.Json)).ToList() });
            List<BetaContentBlockParam> results = [];
            foreach (var use in uses)
            {
                spend.ToolCall();
                var (answer, isError) = characters >= _options.MaxToolCharacters
                    ? ("This session has read as much as it may.", true)
                    : tools.Run(use.Name, use.Input);
                characters += answer.Length;
                results.Add(new BetaToolResultBlockParam { ToolUseID = use.ID, Content = answer, IsError = isError });
            }

            lastTurn = turn + 1 >= maxTurns || characters >= _options.MaxToolCharacters;
            if (lastTurn)
            {
                results.Add(new BetaTextBlockParam { Text = "You have used all your tool calls. Answer now, with the JSON only." });
            }

            messages.Add(new BetaUserMessageParam { Content = results });
        }
    }

    private async Task<BetaMessage> CreateAsync(string system, Dictionary<string, JsonElement> schema, List<BetaMessageParam> messages, bool noTools, CancellationToken cancellationToken)
    {
        var request = new MessageCreateParams
        {
            Model = _options.Model,
            MaxTokens = _options.MaxTokens,
            Betas = [FallbackBeta],
            Fallbacks = new Default(),
            System = new List<BetaTextBlockParam> { new() { Text = system, CacheControl = new BetaCacheControlEphemeral() } },
            Messages = messages,
            Tools = Tools,
            ToolChoice = noTools ? new BetaToolChoiceNone() : new BetaToolChoiceAuto(),
            Thinking = new BetaThinkingConfigAdaptive(),
            OutputConfig = new BetaOutputConfig { Effort = _options.Effort, Format = new BetaJsonOutputFormat { Schema = schema } },
            CacheControl = new BetaCacheControlEphemeral(),
        };
        try
        {
            return await client.Beta.Messages.Create(request, cancellationToken).ConfigureAwait(false);
        }
        catch (AnthropicRateLimitException e)
        {
            throw new ReviewerFailedException("rateLimited", e.Message);
        }
        catch (AnthropicUnauthorizedException e)
        {
            throw new ReviewerFailedException("credentialUnavailable", e.Message);
        }
        catch (AnthropicForbiddenException e)
        {
            throw new ReviewerFailedException("credentialUnavailable", e.Message);
        }
        catch (AnthropicIOException e)
        {
            throw new ReviewerFailedException("endpointUnreachable", e.Message);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The SDK reports a timeout so; a run told to stop stays a cancellation.
            throw new ReviewerFailedException("endpointUnreachable", "The model did not answer in time.");
        }
        catch (AnthropicServiceException e)
        {
            throw new ReviewerFailedException(WorkerFailureCodes.ReviewerError, e.Message);
        }
    }

    /// <summary>The shape of the find pass's answer, which the API enforces; verification and suggestedFix are the check's.</summary>
    private static readonly Dictionary<string, JsonElement> FindSchema = Schema("""
        {
          "type": "object", "additionalProperties": false, "required": ["summary", "findings"],
          "properties": {
            "summary": {"type": "string"},
            "findings": {"type": "array", "items": {
              "type": "object", "additionalProperties": false,
              "required": ["file", "startLine", "endLine", "severity", "confidence", "type", "category", "title", "comment", "evidence"],
              "properties": {
                "file": {"type": "string"}, "startLine": {"type": "integer"}, "endLine": {"type": "integer"},
                "severity": {"type": "string", "enum": ["critical", "warning", "info"]}, "confidence": {"type": "number"},
                "type": {"type": "string"}, "category": {"type": "string"}, "title": {"type": "string"}, "comment": {"type": "string"}, "evidence": {"type": "string"}
              }
            }}
          }
        }
        """);

    /// <summary>The shape of a check's answer.</summary>
    private static readonly Dictionary<string, JsonElement> CheckSchema = Schema("""
        {
          "type": "object", "additionalProperties": false, "required": ["decision", "reason", "quote", "severity", "confidence", "verification", "suggestedFix"],
          "properties": {
            "decision": {"type": "string", "enum": ["confirmed", "intended", "notConfirmed"]}, "reason": {"type": "string"}, "quote": {"type": "string"},
            "severity": {"type": "string", "enum": ["critical", "warning", "info"]}, "confidence": {"type": "number"},
            "verification": {"type": "string"}, "suggestedFix": {"type": "string"}
          }
        }
        """);

    private static Dictionary<string, JsonElement> Schema(string json) => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    private static readonly List<BetaToolUnion> Tools = [.. RepositoryTools.Definitions.Select(static d => (BetaToolUnion)new BetaTool
    {
        Name = d.Name,
        Description = d.Description,
        InputSchema = new()
        {
            Properties = d.Properties.ToDictionary(static p => p.Key, static p => JsonSerializer.SerializeToElement(p.Value)),
            Required = [.. d.Required],
        },
    })];

    private static List<CandidateFinding> Candidates(JsonElement answer)
    {
        var result = new List<CandidateFinding>();
        if (!answer.TryGetProperty("findings", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var f in list.EnumerateArray())
        {
            if (f.ValueKind == JsonValueKind.Object && Text(f, "file") is { } file && Text(f, "title") is { } title && Text(f, "comment") is { } comment)
            {
                result.Add(new CandidateFinding(file, Int(f, "startLine"), Int(f, "endLine"), Text(f, "severity") ?? "warning", Number(f, "confidence"), Text(f, "type"),
                    Text(f, "category"), title, comment, Text(f, "evidence")));
            }
        }

        return result;
    }

    private static object Finding(CandidateFinding c, string severity, decimal? confidence, string? verification, string? suggestedFix) => new
    {
        file = c.File,
        startLine = c.StartLine,
        endLine = c.EndLine,
        severity,
        confidence,
        type = c.Type,
        category = c.Category,
        title = c.Title,
        comment = c.Comment,
        evidence = c.Evidence,
        verification,
        suggestedFix,
    };

    private static bool IsInjection(CandidateFinding c) => string.Equals(c.Type?.Trim(), "promptInjection", StringComparison.OrdinalIgnoreCase);

    private static bool IsCritical(string severity) => string.Equals(severity, "critical", StringComparison.OrdinalIgnoreCase);

    /// <summary>The JSON object in a model's answer: the whole text, or the part from the first <c>{</c> to the last <c>}</c> (a model may wrap it in a code fence).</summary>
    public static JsonElement? ParseObject(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var start = text.IndexOf('{', StringComparison.Ordinal);
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text[start..(end + 1)]);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;

    private static int? Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static decimal? Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) ? d : null;

    /// <summary>The tokens and cost of a review, added up over its sessions (which run in parallel).</summary>
    private sealed class Spend
    {
        private readonly Lock _lock = new();
        private bool _unknownPrice;
        private decimal _cost;

        public int InputTokens { get; private set; }

        public int OutputTokens { get; private set; }

        public int ToolCalls { get; private set; }

        public decimal? CostUsd => _unknownPrice ? null : Math.Round(_cost, 4);

        public void ToolCall()
        {
            lock (_lock)
            {
                ToolCalls++;
            }
        }

        public void Add(BetaMessage response)
        {
            var u = response.Usage;
            var input = u.InputTokens;
            var write = u.CacheCreationInputTokens ?? 0;
            var read = u.CacheReadInputTokens ?? 0;
            lock (_lock)
            {
                InputTokens += (int)(input + write + read);
                OutputTokens += (int)u.OutputTokens;
                if (ModelPrices.For(response.Model.Raw()) is { } p)
                {
                    _cost += ((input * p.Input) + (write * p.Input * 1.25m) + (read * p.CacheRead) + (u.OutputTokens * p.Output)) / 1_000_000m;
                }
                else
                {
                    _unknownPrice = true;
                }
            }
        }
    }
}

/// <summary>The list prices per million tokens the reviewer reports its cost with (X8). A model not listed reports no cost.</summary>
public static class ModelPrices
{
    private static readonly Dictionary<string, (decimal Input, decimal Output, decimal CacheRead)> Prices = new(StringComparer.Ordinal)
    {
        ["claude-sonnet-5-5"] = (2m, 10m, 0.10m),
        ["claude-sonnet-5"] = (2m, 10m, 0.20m),
        ["claude-opus-5-5"] = (4m, 20m, 0.20m),
        ["claude-opus-5"] = (5m, 25m, 0.50m),
        ["claude-opus-4-8"] = (5m, 25m, 0.50m),
        ["claude-haiku-5-5"] = (0.10m, 0.50m, 0.01m),
    };

    /// <summary>The prices of a model, or null when not listed.</summary>
    public static (decimal Input, decimal Output, decimal CacheRead)? For(string? model) =>
        model is not null && Prices.TryGetValue(model, out var p) ? p : null;

    /// <summary>The price of the given tokens, in US dollars; null for a model not listed.</summary>
    public static decimal? Cost(string model, long input, long output) =>
        For(model) is { } p ? ((input * p.Input) + (output * p.Output)) / 1_000_000m : null;

    /// <summary>The listed models.</summary>
    public static IEnumerable<string> Models => Prices.Keys.Order(StringComparer.Ordinal);

    /// <summary>A price as text, for reports.</summary>
    public static string Describe(string model) =>
        For(model) is { } p ? string.Create(CultureInfo.InvariantCulture, $"${p.Input}/${p.Output} per million tokens") : "no listed price";
}
