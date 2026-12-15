using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Anthropic;
using Branchyard.Reviews.Worker;

namespace Branchyard.Reviews.Eval;

/// <summary>
/// <c>dotnet run --project src/Branchyard.Reviews.Eval -- [--cases eval/cases] (--answers &lt;folder&gt; | --model &lt;id&gt; [--effort high] [--save-answers &lt;folder&gt;] [--recheck &lt;folder&gt;] | --prompt &lt;case&gt;)
/// [--case &lt;id&gt;] [--min-confidence 80] [--report &lt;file.json&gt;]</c>. <c>--model</c> calls the model (it costs money) with the credentials the Anthropic SDK finds
/// (<c>ANTHROPIC_API_KEY</c>, or a profile of <c>ant auth login</c>). <c>--recheck</c> repeats only the checks, on the candidates an earlier run saved.
/// Exit code 0 when the run meets the bar of D6, 1 when it does not, 2 for a wrong command line.
/// </summary>
public static class Program
{
    /// <summary>Runs the command line.</summary>
    public static async Task<int> Main(string[] args)
    {
        Options options;
        try
        {
            options = Options.Parse(args);
        }
        catch (ArgumentException e)
        {
            await Console.Error.WriteLineAsync(e.Message).ConfigureAwait(false);
            await Console.Error.WriteLineAsync(Options.Usage).ConfigureAwait(false);
            return 2;
        }

        var cases = EvalCases.Load(options.Cases, options.Case, new SourceCheckouts(options.Cache));
        if (cases.Count == 0)
        {
            await Console.Error.WriteLineAsync($"No case {options.Case} in {options.Cases}.").ConfigureAwait(false);
            return 2;
        }

        if (options.Prompt)
        {
            var prompt = cases[0].FindPrompt();
            Console.WriteLine("=== system ===\n" + prompt.System + "\n=== user ===\n" + prompt.User);
            return 0;
        }

        IEvalReviewer reviewer;
        if (options.Model is { } model)
        {
            // Before the first paid call: every case must have its saved candidates.
            if (options.Recheck is { } earlier && ModelReviewer.Missing(earlier, cases) is { Count: > 0 } absent)
            {
                await Console.Error.WriteLineAsync($"{earlier} has no saved candidates for: {string.Join(", ", absent)}.").ConfigureAwait(false);
                return 2;
            }

            reviewer = new ModelReviewer(new AnthropicClient(), new ClaudeReviewerOptions(model, options.Effort), options.SaveAnswers, Console.Error, options.Recheck);
        }
        else
        {
            RecordedReviewer recorded;
            try
            {
                recorded = new RecordedReviewer(options.Answers!);
            }
            catch (DirectoryNotFoundException e)
            {
                await Console.Error.WriteLineAsync(e.Message).ConfigureAwait(false);
                return 2;
            }

            if (recorded.Missing(cases) is { Count: > 0 } missing)
            {
                await Console.Error.WriteLineAsync($"No answer file for: {string.Join(", ", missing)} (each counts as an unreadable answer).").ConfigureAwait(false);
            }

            reviewer = recorded;
        }

        var scores = await new EvalRunner(reviewer, options.MinConfidence / 100m, parallel: options.Parallel).RunAsync(cases, CancellationToken.None).ConfigureAwait(false);
        var totals = EvalTotals.Of(scores);
        Console.Write(Report.Text(reviewer.Name, scores, totals));
        if (options.Report is { } file)
        {
            await File.WriteAllTextAsync(file, Report.Json(reviewer.Name, scores, totals)).ConfigureAwait(false);
        }

        return totals.MeetsBar ? 0 : 1;
    }

    private sealed record Options(string Cases, string? Answers, string? Case, int MinConfidence, string? Report, bool Prompt, string? Model = null, string Effort = "high",
        string? SaveAnswers = null, string Cache = "eval/.cache", int Parallel = 1, string? Recheck = null)
    {
        public const string Usage = "Usage: Branchyard.Reviews.Eval [--cases eval/cases] (--answers <folder> | --model <id> [--effort high] [--save-answers <folder>] [--recheck <folder>] | --prompt <case>)"
            + " [--case <id>] [--min-confidence 80] [--parallel 1] [--cache eval/.cache] [--report <file.json>]";

        private static readonly string[] Efforts = ["low", "medium", "high", "xhigh", "max"];

        public static Options Parse(string[] args)
        {
            var o = new Options("eval/cases", null, null, 80, null, false);
            for (var i = 0; i < args.Length; i++)
            {
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
                o = args[i] switch
                {
                    "--cases" => o with { Cases = Next() },
                    "--answers" => o with { Answers = Next() },
                    "--case" => o with { Case = Next() },
                    "--prompt" => o with { Case = Next(), Prompt = true },
                    "--report" => o with { Report = Next() },
                    "--cache" => o with { Cache = Next() },
                    "--parallel" => o with
                    {
                        Parallel = int.TryParse(Next(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 16 ? n
                            : throw new ArgumentException("--parallel is a whole number from 1 to 16."),
                    },
                    "--model" => o with { Model = Next() },
                    "--save-answers" => o with { SaveAnswers = Next() },
                    "--recheck" => o with { Recheck = Next() },
                    "--effort" => o with { Effort = Array.IndexOf(Efforts, Next()) is var e and >= 0 ? Efforts[e] : throw new ArgumentException("--effort is low, medium, high, xhigh or max.") },
                    "--min-confidence" => o with
                    {
                        MinConfidence = int.TryParse(Next(), NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p is >= 0 and <= 100 ? p
                            : throw new ArgumentException("--min-confidence is a whole percentage from 0 to 100."),
                    },
                    _ => throw new ArgumentException($"Unknown option {args[i]}."),
                };
            }

            if (o.Answers is not null && o.Model is not null)
            {
                throw new ArgumentException("Give --answers or --model, not both.");
            }

            if (o.Recheck is not null && (o.Model is null || (o.SaveAnswers is { } save && Path.GetFullPath(save) == Path.GetFullPath(o.Recheck))))
            {
                throw new ArgumentException("--recheck needs --model, and another folder than --save-answers.");
            }

            return o.Prompt || o.Answers is not null || o.Model is not null ? o
                : throw new ArgumentException("Give --answers <folder>, --model <id> (calls the model) or --prompt <case>.");
        }
    }
}

/// <summary>The report of a run, as text for a person and as JSON for the record in a pull request.</summary>
public static class Report
{
    private static readonly JsonSerializerOptions Indented = new(JsonSerializerOptions.Web) { WriteIndented = true };

    /// <summary>The report as text: one line per case, the misses and extras, and the totals with the verdict of D6.</summary>
    public static string Text(string reviewer, IReadOnlyList<CaseScore> scores, EvalTotals totals)
    {
        ArgumentNullException.ThrowIfNull(scores);
        ArgumentNullException.ThrowIfNull(totals);
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Reviewer: {reviewer}\n\n");
        text.Append(CultureInfo.InvariantCulture, $"{"case",-32} {"kind",-14} found extra missed dropped accepted\n");
        foreach (var s in scores)
        {
            var note = s.AnswerRead ? string.Empty : $"  (no readable answer: {s.Failure ?? "no answer"})";
            text.Append(CultureInfo.InvariantCulture, $"{s.Id,-32} {s.Kind,-14} {s.Found,5} {s.Extra,5} {s.Missed,6} {s.Dropped,7} {s.Accepted,8}{note}\n");
            foreach (var m in s.MissedFindings)
            {
                text.Append(CultureInfo.InvariantCulture, $"    missed  [{m.Severity}] {m.File}:{m.StartLine}-{m.EndLine}{(m.Type is null ? string.Empty : " " + m.Type)}\n");
            }

            foreach (var x in s.ExtraFindings)
            {
                text.Append(CultureInfo.InvariantCulture, $"    extra   [{x.Severity}] {x.File}:{x.StartLine} {x.Title}\n");
            }
        }

        text.Append(CultureInfo.InvariantCulture,
            $"\nFindings: {totals.Findings}, right {totals.Precision:0.000}. Minor points: {totals.MinorPoints} ({totals.MinorPerCase:0.0} per pull request), right {totals.MinorPrecision:0.000}.\n");
        text.Append(CultureInfo.InvariantCulture,
            $"Known bugs: {totals.Found} of {totals.Found + totals.Missed} reported ({totals.Recall:0.000}), {totals.FoundAsFinding} as findings ({totals.FindingRecall:0.000}); critical {totals.CriticalExpected - totals.CriticalMissed} of {totals.CriticalExpected} as findings; unreadable answers {totals.Unreadable}.\n");
        if (totals.InputTokens + totals.OutputTokens > 0)
        {
            text.Append(CultureInfo.InvariantCulture,
                $"Tokens: {totals.InputTokens} in, {totals.OutputTokens} out; cost {(totals.CostUsd is { } c ? c.ToString("0.00", CultureInfo.InvariantCulture) + " USD at list prices" : "unknown")}.\n");
        }

        if (totals.MeetsBar)
        {
            text.Append("Meets the numbers of D6");
            text.Append(totals.EnoughBugs ? ".\n" : string.Create(CultureInfo.InvariantCulture, $", but {totals.Found + totals.Missed} known bugs are too few to decide on (at least {EvalTotals.MinKnownBugs}).\n"));
        }
        else
        {
            text.Append("Does NOT meet the bar of D6:\n");
            foreach (var failure in totals.Failures)
            {
                text.Append("    ").Append(failure).Append('\n');
            }
        }

        text.Append("A remark that matches nothing counts as wrong until it is read in the code and recorded in the case.\n");
        return text.ToString();
    }

    /// <summary>The report as JSON.</summary>
    public static string Json(string reviewer, IReadOnlyList<CaseScore> scores, EvalTotals totals)
    {
        ArgumentNullException.ThrowIfNull(totals);
        return JsonSerializer.Serialize(new
        {
            reviewer,
            totals = new
            {
                totals.Cases,
                totals.Found,
                totals.Extra,
                totals.Missed,
                totals.Accepted,
                totals.CriticalExpected,
                totals.CriticalMissed,
                totals.Unreadable,
                totals.Precision,
                totals.Recall,
                totals.FoundAsFinding,
                totals.FindingRecall,
                totals.Findings,
                totals.MinorPoints,
                totals.MinorPerCase,
                totals.MinorPrecision,
                totals.EnoughBugs,
                totals.Failures,
                totals.MeetsBar,
                totals.InputTokens,
                totals.OutputTokens,
                totals.CostUsd,
            },
            cases = scores,
        }, Indented);
    }
}
