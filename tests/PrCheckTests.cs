using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xunit;

namespace PersistentCity.Tests;

public sealed class PrCheckTests : IDisposable
{
    const string GoodChecks = "## In-game checks\n\n1. Setup: FT city, Mac rig. Steps: open Ctrl+F8. Expected: the panel shows the line.\n2. Setup: same city. Steps: reload. Expected: same line.\n";

    readonly string repo = Path.Combine(Path.GetTempPath(), "pc-pr-check-" + Guid.NewGuid().ToString("N"));

    public PrCheckTests()
    {
        Directory.CreateDirectory(repo);
        Git("init", "-q", "-b", "main");
        Git("config", "user.email", "t@example.com");
        Git("config", "user.name", "t");
        Write("Core/A.cs", "class A { }\n");
        Commit("base");
        Git("branch", "base");
    }

    public void Dispose()
    {
        try { Directory.Delete(repo, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void TheBranchCommitsUseRefs()
    {
        var (code, output) = Run(Root(), "origin/codex/persistent-city", null);
        Assert.True(code == 0, output);
    }

    [Theory]
    [InlineData("Fixes #12")] [InlineData("closes #3")] [InlineData("Resolved: #40")]
    public void AClosingKeywordInACommitFails(string words)
    {
        Write("Core/B.cs", "class B { }\n");
        Commit("Add B\n\n" + words);
        var (code, output) = Run(repo, "base", null);
        Assert.Equal(1, code);
        Assert.Contains("write \"Refs #N\"", output);
    }

    [Fact]
    public void ATestOrToolOnlyBranchNeedsNoInGameChecks()
    {
        Write("tests/BTests.cs", "class BTests { }\n");
        Write("tools/b.py", "print(1)\n");
        Commit("Add B tests\n\nRefs #12");
        Assert.Equal(0, Run(repo, "base", "Adds B tests.\n\nRefs #12\n").Code);
        Assert.Equal(1, Run(repo, "base", "Adds B tests.\n\nFixes #12\n").Code);
        Assert.Equal(0, Run(repo, "base", "Adds B tests.\n\n## In-game checks\n\nNone.\n").Code);
        Assert.Equal(0, Run(repo, "base", "Adds B tests.\n\n## In-game checks\n\nNo in-game effect: only tests and a tool script change here.\n").Code);
        Assert.Equal(1, Run(repo, "base", "Adds B tests.\n\n## In-game checks\n\nLater.\n").Code);
    }

    [Theory]
    [InlineData("Core/ResidentDayPlan.cs")]
    [InlineData("Persistence/CitySaveCodec.cs")]
    public void ASimulationOrSaveChangeNeedsChecksOrAConcreteNoEffectReason(string path)
    {
        Write(path, "class S { }\n");
        Commit("Change S\n\nRefs #12");
        var (code, output) = Run(repo, "base", "Changes S.\n");
        Assert.Equal(1, code);
        Assert.Contains("need an \"In-game checks\" section", output);
        Assert.Contains("No in-game effect: <why>", output);
        Assert.Equal(1, Run(repo, "base", "Changes S.\n\n## In-game checks\n\nNone.\n").Code);
        Assert.Equal(1, Run(repo, "base", "Changes S.\n\n## In-game checks\n\nNo in-game effect: rename.\n").Code);
        Assert.Equal(1, Run(repo, "base", "Changes S.\n\n## In-game checks\n\nNo in-game effect: TODO\n\nArtifacts and test results are listed below.\n").Code);
        Assert.Equal(1, Run(repo, "base", "Changes S.\n\n## In-game checks\n\nNo in-game effect: TODO\nArtifacts and test results are listed below.\n").Code);
        (code, output) = Run(repo, "base", "Changes S.\n\n## In-game checks\n\n" +
            "No in-game effect: only renames a private helper, the emitted values are unchanged.\n");
        Assert.True(code == 0, output);
        (code, output) = Run(repo, "base", "Changes S.\n\n" + GoodChecks);
        Assert.True(code == 0, output);
    }

    [Fact]
    public void ARuntimeChangeNeedsNumberedChecksWithSetupStepsAndExpectedResult()
    {
        Write("Runtime/R.cs", "class R { }\n");
        Commit("Add R\n\nRefs #12");
        var (code, output) = Run(repo, "base", "Adds R.\n");
        Assert.Equal(1, code);
        Assert.Contains("need an \"In-game checks\" section", output);
        Assert.Equal(1, Run(repo, "base", "Adds R.\n\n## In-game checks\n\nNone.\n").Code);
        (code, output) = Run(repo, "base", "Adds R.\n\n## In-game checks\n\n1. Open the panel and look.\n\n## Tests\n\n1. Setup steps expected\n");
        Assert.Equal(1, code);
        Assert.Contains("in-game check 1 lacks setup, steps, expected", output);
        (code, output) = Run(repo, "base", "Adds R.\n\n" + GoodChecks + "\n## Tests\n\nfocused run green\n");
        Assert.True(code == 0, output);
    }

    [Fact]
    public void AnUntrackedRuntimeFileCounts()
    {
        Write("Runtime/R.cs", "class R { }\n");
        Assert.Equal(1, Run(repo, "base", "Adds R.\n").Code);
    }

    void Write(string path, string text)
    {
        string full = Path.Combine(repo, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    void Commit(string message)
    {
        Git("add", "-A");
        Git("commit", "-q", "-m", message);
    }

    void Git(params string[] args)
    {
        var (code, output) = Exec("git", repo, null, args);
        Assert.True(code == 0, output);
    }

    static (int Code, string Output) Run(string root, string @base, string? body)
    {
        var args = new[] { Path.Combine(Root(), "tools", "pr-check.py"), "--root", root, "--base", @base };
        if (body != null) args = args.Append("-").ToArray();
        var python = PythonInterpreter.Command;
        return Exec(python[0], root, body, python.Skip(1).Concat(args).ToArray());
    }

    static (int, string) Exec(string file, string directory, string? input, string[] args)
    {
        var start = new ProcessStartInfo(file)
        {
            WorkingDirectory = directory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string a in args) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        process.StandardInput.Write(input ?? "");
        process.StandardInput.Close();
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
