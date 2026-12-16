using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Branchyard.Reviews.Worker;

namespace Branchyard.Reviews.Tests;

/// <summary>The reviewer's read-only tools (X3): they read inside the repository and nowhere else, and cap what they return.</summary>
public sealed class RepositoryToolsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("repo-tools-").FullName;
    private readonly string _outside = Directory.CreateTempSubdirectory("outside-").FullName;
    private readonly RepositoryTools _tools;

    public RepositoryToolsTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src", "App"));
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        Directory.CreateDirectory(Path.Combine(_root, ".github"));
        File.WriteAllText(Path.Combine(_root, "src", "App", "Program.cs"), "using System;\nclass Program\n{\n    static void Main() => Console.WriteLine(\"hi​\");\n}\n");
        File.WriteAllText(Path.Combine(_root, "src", "App", "Big.cs"), string.Join('\n', Enumerable.Range(1, 1000).Select(static i => $"// line {i}")));
        File.WriteAllText(Path.Combine(_root, ".git", "config"), "secret");
        File.WriteAllText(Path.Combine(_root, ".github", "ci.yml"), "on: push");
        File.WriteAllBytes(Path.Combine(_root, "logo.png"), [0x89, 0x50, 0x00, 0x01]);
        File.WriteAllText(Path.Combine(_outside, "passwd"), "outside-content");
        File.CreateSymbolicLink(Path.Combine(_root, "link.txt"), Path.Combine(_outside, "passwd"));
        Directory.CreateSymbolicLink(Path.Combine(_root, "linked"), _outside);
        _tools = new RepositoryTools(_root);
    }

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        Directory.Delete(_outside, recursive: true);
    }

    [Fact]
    public void Read_file_numbers_the_lines_and_strips_invisible_characters()
    {
        var text = _tools.ReadFile("./src/App/Program.cs");

        Assert.StartsWith("src/App/Program.cs (lines 1-5 of 5)", text, StringComparison.Ordinal);
        Assert.Contains("    4      static void Main() => Console.WriteLine(\"hi\");", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_file_returns_at_most_400_lines_and_reads_on_from_a_start_line()
    {
        Assert.Contains("(lines 1-400 of 1000)", _tools.ReadFile("src/App/Big.cs", 1, 1000), StringComparison.Ordinal);
        Assert.Contains("(lines 990-1000 of 1000)", _tools.ReadFile("src/App/Big.cs", 990), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../outside/passwd")]
    [InlineData("src/../../passwd")]
    [InlineData("/etc/passwd")]
    [InlineData(".git/config")]
    [InlineData("link.txt")]
    [InlineData("linked/passwd")]
    [InlineData("logo.png")]
    [InlineData("missing.cs")]
    [InlineData("src/App\0.cs")]
    [InlineData("src/\u0007.cs")]
    [InlineData("src/App")]
    public void Read_file_refuses_what_is_outside_or_not_a_readable_file(string path)
    {
        var (text, isError) = _tools.Run("read_file", Input(("path", path)));

        Assert.True(isError, text);
        Assert.DoesNotContain("outside-content", text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
    }

    [Fact]
    public void List_files_skips_git_and_links_but_keeps_dot_folders()
    {
        var text = _tools.ListFiles();

        Assert.Equal([".github/ci.yml", "logo.png", "src/App/Big.cs", "src/App/Program.cs"], text.Split('\n'));
    }

    [Fact]
    public void Grep_finds_lines_in_text_files_only_and_caps_the_matches()
    {
        Assert.Equal("src/App/Program.cs:4: static void Main() => Console.WriteLine(\"hi\");", _tools.Grep("WriteLine"));
        Assert.Equal("No matches.", _tools.Grep("secret|root"));
        Assert.EndsWith("(more than 100 matches; narrow the pattern or the path)", _tools.Grep("line", "src/App"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_bad_call_comes_back_as_an_error_the_model_can_correct()
    {
        Assert.True(_tools.Run("grep", Input(("pattern", "("))).IsError);
        Assert.True(_tools.Run("grep", Input()).IsError);
        Assert.True(_tools.Run("read_file", Input(("path", "src/App/Big.cs"), ("start_line", "x"))).IsError);
        Assert.True(_tools.Run("read_file", Input(("path", "src/App/Big.cs"), ("start_line", 20), ("end_line", 10))).IsError);
        Assert.True(_tools.Run("delete_file", Input(("path", "src/App/Big.cs"))).IsError);
        Assert.True(File.Exists(Path.Combine(_root, "src", "App", "Big.cs")));
    }

    [Fact]
    public void A_file_the_process_cannot_read_is_an_error_answer_without_the_path_on_this_machine()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return;
        }

        var file = Path.Combine(_root, "src", "App", "Big.cs");
        File.SetUnixFileMode(file, UnixFileMode.None);

        foreach (var (text, isError) in new[] { _tools.Run("read_file", Input(("path", "src/App/Big.cs"))), _tools.Run("grep", Input(("pattern", "line"))) })
        {
            Assert.True(isError);
            Assert.DoesNotContain(_root, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_tools_the_model_sees_are_the_three_read_only_ones()
    {
        Assert.Equal(["read_file", "grep", "list_files"], RepositoryTools.Definitions.Select(static d => d.Name));
    }

    private static Dictionary<string, JsonElement> Input(params (string Key, object Value)[] values) =>
        values.ToDictionary(static v => v.Key, static v => JsonSerializer.SerializeToElement(v.Value));

    [Fact]
    public void A_folder_that_cannot_be_read_does_not_end_the_search_for_a_quote_and_is_not_shown_as_empty()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Directory.CreateTempSubdirectory("unreadable-").FullName;
        var closed = Directory.CreateDirectory(Path.Combine(root, "closed")).FullName;
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, "open")).FullName, "a.txt"), "An empty export is left to the caller.");
        try
        {
            File.SetUnixFileMode(closed, UnixFileMode.None);

            Assert.True(new RepositoryTools(root).HasQuote("an empty export is left to the caller"));
            Assert.False(new RepositoryTools(root).HasQuote("this sentence is in no file of it"));
            Assert.Equal("open/a.txt\n(1 folder could not be read: closed)", new RepositoryTools(root).ListFiles());
            Assert.Equal("No matches.\n(1 folder could not be read: closed)", new RepositoryTools(root).Grep("nothing"));
        }
        finally
        {
            File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(root, recursive: true);
        }
    }
}
