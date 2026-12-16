using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Branchyard.Reviews.Worker;

/// <summary>
/// The read-only tools the reviewer gets over a checked-out repository (X3: nothing in it runs): <c>read_file</c>, <c>grep</c> and <c>list_files</c>. They see only files inside the folder:
/// an absolute path, a <c>..</c> part, a symbolic link and the <c>.git</c> folder are refused, and every answer is capped so one call cannot fill the model's context.
/// </summary>
public sealed class RepositoryTools
{
    /// <summary>The most lines <c>read_file</c> returns in one call.</summary>
    public const int MaxReadLines = 400;

    /// <summary>The most matches <c>grep</c> returns.</summary>
    public const int MaxMatches = 100;

    /// <summary>The most entries <c>list_files</c> returns.</summary>
    public const int MaxEntries = 500;

    /// <summary>The longest answer of any tool, in characters.</summary>
    public const int MaxAnswerLength = 40_000;

    /// <summary>The fewest letters and digits a quote needs to count.</summary>
    public const int MinQuoteLength = 20;

    private const long MaxFileBytes = 2_000_000;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
    private readonly string _root;

    /// <summary>Tools over the repository in <paramref name="root"/>.</summary>
    public RepositoryTools(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        if (!Directory.Exists(_root))
        {
            throw new DirectoryNotFoundException($"No repository at {root}.");
        }
    }

    /// <summary>The tools as the model sees them: name, description and the JSON schema of the input.</summary>
    public static IReadOnlyList<(string Name, string Description, IReadOnlyDictionary<string, object> Properties, IReadOnlyList<string> Required)> Definitions { get; } =
    [
        ("read_file", $"Read a file of the repository at the head of the change, with line numbers. At most {MaxReadLines} lines per call; give start_line and end_line to read further.",
            new Dictionary<string, object>
            {
                ["path"] = new { type = "string", description = "Path from the repository root, for example src/App/Program.cs." },
                ["start_line"] = new { type = "integer", description = "First line to read, from 1. Default 1." },
                ["end_line"] = new { type = "integer", description = "Last line to read. Default start_line + 399." },
            },
            ["path"]),
        ("grep", $"Search the repository's files for a regular expression (.NET syntax, case-sensitive). Returns path:line: text, at most {MaxMatches} matches.",
            new Dictionary<string, object>
            {
                ["pattern"] = new { type = "string", description = "The regular expression." },
                ["path"] = new { type = "string", description = "A folder or file to search in, from the repository root. Default: the whole repository." },
            },
            ["pattern"]),
        ("list_files", $"List the files under a folder of the repository, recursively, at most {MaxEntries}.",
            new Dictionary<string, object>
            {
                ["path"] = new { type = "string", description = "The folder, from the repository root. Default: the root." },
            },
            []),
    ];

    /// <summary>Runs a tool. The answer is text for the model; <c>IsError</c> marks a refused or failed call, which the model can correct.</summary>
    public (string Text, bool IsError) Run(string name, IReadOnlyDictionary<string, JsonElement> input)
    {
        ArgumentNullException.ThrowIfNull(input);
        try
        {
            var text = name switch
            {
                "read_file" => ReadFile(RequiredString(input, "path"), OptionalInt(input, "start_line"), OptionalInt(input, "end_line")),
                "grep" => Grep(RequiredString(input, "pattern"), OptionalString(input, "path")),
                "list_files" => ListFiles(OptionalString(input, "path")),
                _ => throw new ToolException($"There is no tool {name}."),
            };
            return (Cap(text), false);
        }
        catch (ToolException e)
        {
            return (e.Message, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not the exception's message: it holds the path on this machine.
            return ("The tool could not read that path.", true);
        }
    }

    /// <summary><c>read_file</c>.</summary>
    public string ReadFile(string path, int? startLine = null, int? endLine = null)
    {
        var full = Resolve(path, mustBeFile: true);
        path = Relative(full);
        var lines = File.ReadAllLines(full);
        var start = Math.Max(1, startLine ?? 1);
        var end = Math.Min(lines.Length, Math.Min(endLine ?? start + MaxReadLines - 1, start + MaxReadLines - 1));
        if (lines.Length == 0)
        {
            return $"{path} is empty.";
        }

        if (start > lines.Length)
        {
            throw new ToolException($"{path} has {lines.Length} lines.");
        }

        if (end < start)
        {
            throw new ToolException("end_line is before start_line.");
        }

        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{path} (lines {start}-{end} of {lines.Length})\n");
        for (var i = start; i <= end; i++)
        {
            text.Append(CultureInfo.InvariantCulture, $"{i,5}  {ReviewPrompt.Visible(lines[i - 1])}\n");
        }

        return text.ToString();
    }

    /// <summary><c>grep</c>.</summary>
    public string Grep(string pattern, string? path = null)
    {
        Regex regex;
        try
        {
            regex = new Regex(pattern, RegexOptions.CultureInvariant, RegexTimeout);
        }
        catch (ArgumentException e)
        {
            throw new ToolException($"The pattern is not a valid regular expression: {e.Message}");
        }

        var matches = new List<string>();
        var more = false;
        var unread = new List<string>();
        foreach (var file in Files(path, unread))
        {
            var info = new FileInfo(Path.Combine(_root, file));
            if (info.Length > MaxFileBytes || IsBinary(info.FullName))
            {
                continue;
            }

            var lines = File.ReadAllLines(info.FullName);
            for (var i = 0; i < lines.Length; i++)
            {
                bool hit;
                try
                {
                    hit = regex.IsMatch(lines[i]);
                }
                catch (RegexMatchTimeoutException)
                {
                    throw new ToolException("The pattern took too long; make it simpler.");
                }

                if (!hit)
                {
                    continue;
                }

                if (matches.Count == MaxMatches)
                {
                    more = true;
                    break;
                }

                matches.Add($"{file}:{i + 1}: {ReviewPrompt.Visible(lines[i].Trim())}");
            }

            if (more)
            {
                break;
            }
        }

        if (matches.Count == 0)
        {
            return "No matches." + Unread(unread);
        }

        return string.Join('\n', matches) + (more ? $"\n(more than {MaxMatches} matches; narrow the pattern or the path)" : string.Empty) + Unread(unread);
    }

    /// <summary><c>list_files</c>.</summary>
    public string ListFiles(string? path = null)
    {
        var unread = new List<string>();
        var files = Files(path, unread).Order(StringComparer.Ordinal).Take(MaxEntries + 1).ToList();
        if (files.Count == 0)
        {
            return "No files." + Unread(unread);
        }

        return string.Join('\n', files.Take(MaxEntries)) + (files.Count > MaxEntries ? $"\n(more than {MaxEntries} files; list a folder)" : string.Empty) + Unread(unread);
    }

    /// <summary>
    /// Whether a text file of the repository holds this quote. Only letters and digits are compared, without case, so a sentence broken over several lines of a comment is found; a quote with
    /// fewer than <see cref="MinQuoteLength"/> of them proves nothing and is never found.
    /// </summary>
    public bool HasQuote(string quote)
    {
        var words = LettersAndDigits(quote);
        if (words.Length < MinQuoteLength)
        {
            return false;
        }

        foreach (var file in Walk(_root, []))
        {
            try
            {
                var full = Path.Combine(_root, file);
                if (new FileInfo(full).Length <= MaxFileBytes && !IsBinary(full) && LettersAndDigits(File.ReadAllText(full)).Contains(words, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A file that cannot be read does not hold the quote.
            }
        }

        return false;
    }

    /// <summary>Whether a text holds the quote, compared as <see cref="HasQuote"/> does.</summary>
    public static bool TextHasQuote(string? text, string quote) =>
        LettersAndDigits(quote) is { Length: >= MinQuoteLength } words && LettersAndDigits(text ?? string.Empty).Contains(words, StringComparison.Ordinal);

    private static string LettersAndDigits(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    private IEnumerable<string> Files(string? path, List<string> unread)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Trim() is "." or "/")
        {
            return Walk(_root, unread);
        }

        var full = Resolve(path, mustBeFile: false);
        return File.Exists(full) ? [Relative(full)] : Walk(full, unread);
    }

    private IEnumerable<string> Walk(string folder, List<string> unread)
    {
        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var file in Entries(current, Directory.GetFiles, unread).Order(StringComparer.Ordinal))
            {
                if (new FileInfo(file).LinkTarget is null)
                {
                    yield return Relative(file);
                }
            }

            foreach (var sub in Entries(current, Directory.GetDirectories, unread).OrderDescending(StringComparer.Ordinal))
            {
                var info = new DirectoryInfo(sub);
                if (info.LinkTarget is null && info.Name != ".git")
                {
                    pending.Push(sub);
                }
            }
        }
    }

    // A folder that cannot be read, or that disappears during the walk, must not end the review; it is named in `unread`, so that a tool's answer does not pass it off as empty.
    private string[] Entries(string folder, Func<string, string[]> read, List<string> unread)
    {
        try
        {
            return read(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var name = folder == _root ? "." : Relative(folder);
            if (!unread.Contains(name))
            {
                unread.Add(name);
            }

            return [];
        }
    }

    private static string Unread(List<string> folders) => folders.Count == 0 ? string.Empty
        : $"\n({folders.Count} {(folders.Count == 1 ? "folder" : "folders")} could not be read: {string.Join(", ", folders.Take(5))}{(folders.Count > 5 ? ", ..." : string.Empty)})";

    private string Resolve(string path, bool mustBeFile)
    {
        var clean = (path ?? string.Empty).Trim().Replace('\\', '/');
        while (clean.StartsWith("./", StringComparison.Ordinal))
        {
            clean = clean[2..];
        }

        if (clean.Length == 0 || clean.StartsWith('/') || Path.IsPathRooted(clean) || clean.Contains(':', StringComparison.Ordinal) || clean.Any(char.IsControl))
        {
            throw new ToolException("Give a path from the repository root, for example src/App/Program.cs.");
        }

        var parts = clean.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(static p => p is ".." or ".git"))
        {
            throw new ToolException("That path is outside what the tools can read.");
        }

        var current = _root;
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (!info.Exists)
            {
                throw new ToolException($"{clean} does not exist.");
            }

            if (info.LinkTarget is not null)
            {
                throw new ToolException($"{clean} is a symbolic link; the tools do not follow links.");
            }
        }

        if (mustBeFile && !File.Exists(current))
        {
            throw new ToolException($"{clean} is a folder; use list_files.");
        }

        if (mustBeFile && new FileInfo(current).Length > MaxFileBytes)
        {
            throw new ToolException($"{clean} is too large to read.");
        }

        if (mustBeFile && IsBinary(current))
        {
            throw new ToolException($"{clean} is not a text file.");
        }

        return current;
    }

    private string Relative(string full) => Path.GetRelativePath(_root, full).Replace('\\', '/');

    private static bool IsBinary(string file)
    {
        Span<byte> head = stackalloc byte[4096];
        using var stream = File.OpenRead(file);
        var read = stream.Read(head);
        return head[..read].Contains((byte)0);
    }

    private static string Cap(string text) => text.Length <= MaxAnswerLength ? text : text[..MaxAnswerLength] + "\n(cut; ask for less)";

    private static string RequiredString(IReadOnlyDictionary<string, JsonElement> input, string key) =>
        OptionalString(input, key) ?? throw new ToolException($"The input needs {key}.");

    private static string? OptionalString(IReadOnlyDictionary<string, JsonElement> input, string key) =>
        input.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;

    private static int? OptionalInt(IReadOnlyDictionary<string, JsonElement> input, string key)
    {
        if (!input.TryGetValue(key, out var v) || v.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i
            : v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s
            : throw new ToolException($"{key} must be a whole number.");
    }

    private sealed class ToolException(string message) : Exception(message);
}
