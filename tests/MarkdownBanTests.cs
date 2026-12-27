using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xunit;

namespace PersistentCity.Tests;

public sealed class MarkdownBanTests : IDisposable
{
    readonly string repo = Path.Combine(Path.GetTempPath(), "pc-md-ban-" + Guid.NewGuid().ToString("N"));

    public MarkdownBanTests()
    {
        Directory.CreateDirectory(repo);
        Git("init", "-q", "-b", "main");
        Git("config", "user.email", "t@example.com");
        Git("config", "user.name", "t");
        Write("docs/old.md", "# Old\n\nGrandfathered text that is long enough to be found as a rename.\n");
        Write("notes.txt", "Plain text that is long enough to be found as a rename source.\n");
        Git("add", "-A");
        Git("commit", "-q", "-m", "base");
        Git("branch", "base");
    }

    public void Dispose()
    {
        try { Directory.Delete(repo, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void TheBranchAddsNoMarkdown()
    {
        string? pr = Environment.GetEnvironmentVariable("PC_MD_BAN_PR");
        var (code, output) = string.IsNullOrEmpty(pr)
            ? Run(Root(), "origin/main")
            : Run(Root(), "origin/main", "--pr", pr);
        Assert.True(code == 0, output);
    }

    [Theory]
    [InlineData("new.md")]
    [InlineData("docs/Page.MDX")]
    public void ANewMarkdownFileFails(string path)
    {
        Write(path, "x\n");
        Commit();
        AssertFails(path);
    }

    void AssertFails(string path)
    {
        var (code, output) = Run(repo, "base");
        Assert.Equal(1, code);
        Assert.StartsWith("markdown ban:", output);
        Assert.Contains(path, output);
    }

    void Write(string path, string text)
    {
        string full = Path.Combine(repo, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    void Commit()
    {
        Git("add", "-A");
        Git("commit", "-q", "-m", "change");
    }

    void Git(params string[] args)
    {
        var (code, output) = Exec("git", repo, null, args);
        Assert.True(code == 0, output);
    }

    static (int, string) Run(string root, string @base, string? pr = null, string? number = null, string? gh = null)
    {
        string script = Path.Combine(Root(), "tools", "md-ban.py");
        var args = pr == null
            ? new[] { script, "--root", root, "--base", @base }
            : new[] { script, "--root", root, "--base", @base, pr, number! };
        var python = PythonInterpreter.Command;
        return Exec(python[0], root, gh, python.Skip(1).Concat(args).ToArray());
    }

    static (int, string) Exec(string file, string cwd, string? gh, string[] args)
    {
        var start = new ProcessStartInfo(file)
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args) start.ArgumentList.Add(a);
        if (gh != null) start.Environment["PC_MD_BAN_GH"] = gh;
        using var process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "comment-excuses.txt"))) root = root.Parent;
        Assert.NotNull(root);
        return root!.FullName;
    }
}
