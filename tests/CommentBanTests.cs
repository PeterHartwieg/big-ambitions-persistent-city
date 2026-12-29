using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xunit;

namespace PersistentCity.Tests;

public sealed class CommentBanTests
{
    [Fact]
    public void TheTreeHasOnlyListedExcusesAndDirectives()
    {
        string root = Root();
        var files = TrackedFiles(root)
            .Where(CommentBanScanner.Scanned)
            .Where(p => File.Exists(Path.Combine(root, p)))
            .Select(p => (p, File.ReadAllText(Path.Combine(root, p))));
        var failures = CommentBanScanner.Check(files, File.ReadAllLines(Path.Combine(root, "comment-excuses.txt")));
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void TheAllowlistOnlyShrinks()
    {
        var failures = CommentBanScanner.CheckCeiling(File.ReadAllLines(Path.Combine(Root(), "comment-excuses.txt")), CommentBanScanner.Ceiling);
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    static IEnumerable<string> TrackedFiles(string root)
    {
        var start = new ProcessStartInfo("git", "ls-files -z")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        using var git = Process.Start(start)!;
        string output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "comment-excuses.txt"))) root = root.Parent;
        Assert.NotNull(root);
        return root!.FullName;
    }
}
