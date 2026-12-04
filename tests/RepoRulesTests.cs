using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace PersistentCity.Tests;

public sealed class RepoRulesTests
{
    static readonly string[] Libraries = { "Core", "Persistence", "Compatibility" };

    static readonly Dictionary<string, string[]> AllowedReferences = new()
    {
        ["Core"] = Array.Empty<string>(),
        ["Persistence"] = new[] { "ProjectReference ../Core/PersistentCity.Core.csproj", "PackageReference Newtonsoft.Json" },
        ["Compatibility"] = new[] { "ProjectReference ../Core/PersistentCity.Core.csproj" },
    };

    static readonly Regex RloTypeName = new(@"""RealLifeOverhaul\.|\busing\s+RealLifeOverhaul\b|\bRealLifeOverhaul\.[A-Z]\w*\.", RegexOptions.Compiled);
    static readonly Regex VersionConstant = new(@"\bconst\s+(?:int|long|short|byte)\s+(\w+)\s*=\s*(\d+)\s*;", RegexOptions.Compiled);
    static readonly Regex WallClockLimit = new(@"\bAssert\.(?:True|False|InRange)\(.*\.(?:Elapsed\.Total\w+|ElapsedMilliseconds|ElapsedTicks)\b(?:\s*(?:<|<=)|.*,)", RegexOptions.Compiled);
    static readonly string[] BinaryExtensions = { ".dll", ".pdb", ".exe", ".so", ".dylib", ".hsg", ".sav", ".save" };

    [Fact]
    public void TheLibrariesTargetNetstandardAndReferenceNoGameOrUnityAssembly()
    {
        var failures = new List<string>();
        foreach (string library in Libraries)
            failures.AddRange(ProjectFailures(library, File.ReadAllText(Path.Combine(Root(), library, "PersistentCity." + library + ".csproj"))));
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void AnExtraReferenceOrFrameworkFails()
    {
        string core = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>netstandard2.1</TargetFramework></PropertyGroup></Project>";
        Assert.Empty(ProjectFailures("Core", core));
        Assert.Single(ProjectFailures("Core", core.Replace("netstandard2.1", "net10.0")));
        Assert.Single(ProjectFailures("Core", core.Replace("</Project>", "<ItemGroup><Reference Include=\"UnityEngine\" /></ItemGroup></Project>")));
    }

    [Fact]
    public void RloTypeNamesStayInCompatibility()
    {
        var failures = Scan(p => p.EndsWith(".cs", StringComparison.Ordinal) && !p.StartsWith("Compatibility/", StringComparison.Ordinal)
                && (p.StartsWith("Core/", StringComparison.Ordinal) || p.StartsWith("Persistence/", StringComparison.Ordinal) || p.StartsWith("Runtime/", StringComparison.Ordinal)),
            RloLines, "RLO types are read only in Compatibility/; pass the assembly to a Compatibility bridge");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void AnRloTypeNameOutsideCompatibilityIsFound()
    {
        Assert.Single(RloLines("var t = a.GetType(\"RealLifeOverhaul.ModApi.CityApi\");\nvar n = \"Real Life Overhaul (RealLifeOverhaul)\";\n"));
        Assert.Single(RloLines("using RealLifeOverhaul;\n"));
        Assert.Empty(RloLines("if (assembly.GetName().Name == \"RealLifeOverhaul\") { }\n"));
    }

    [Fact]
    public void EverySaveSchemaAndPersistenceVersionNumberIsOne()
    {
        var failures = Scan(p => p.EndsWith(".cs", StringComparison.Ordinal) && (p.StartsWith("Core/", StringComparison.Ordinal) || p.StartsWith("Persistence/", StringComparison.Ordinal)),
            (path, text) => VersionLines(path, text), "save schema and own-state versions are held at 1 until release; change the format in place");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void ABumpedVersionIsFound()
    {
        Assert.Single(VersionLines("Persistence/W.cs", "private const int VendorVersion30 = 2;\n"));
        Assert.Single(VersionLines("Core/M.cs", "public const int CurrentSchema = 2;\n"));
        Assert.Empty(VersionLines("Core/M.cs", "public const int PolicyVersion = 3;\npublic const int CurrentSchema = 1;\n"));
        Assert.Empty(VersionLines("Persistence/W.cs", "const int MaximumRows = 16;\n"));
    }

    [Fact]
    public void NoGameBinaryOrSaveFileIsTracked()
    {
        var found = TrackedFiles(Root()).Where(p => BinaryExtensions.Any(e => p.EndsWith(e, StringComparison.OrdinalIgnoreCase))).ToList();
        Assert.True(found.Count == 0, "Game DLLs, builds and raw saves stay out of Git; reference local assemblies in place: " + string.Join(", ", found));
    }

    [Fact]
    public void WallClockLimitsInTestsGoThroughPerfGate()
    {
        var failures = Scan(p => p.StartsWith("tests/", StringComparison.Ordinal) && p.EndsWith(".cs", StringComparison.Ordinal) && p != "tests/PerfGate.cs" && p != "tests/RepoRulesTests.cs",
            WallClockLines, "a wall-clock limit goes through PerfGate.Under (checked only with PC_PERF_ASSERTS=1), never a plain Assert");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void APlainWallClockLimitIsFound()
    {
        Assert.Single(WallClockLines("Assert.True(watch.Elapsed.TotalMilliseconds < 5);\n"));
        Assert.Single(WallClockLines("Assert.True(watch.ElapsedMilliseconds <= 5, \"slow\");\n"));
        Assert.Single(WallClockLines("Assert.InRange(watch.Elapsed.TotalMilliseconds, 0, 5);\n"));
        Assert.Empty(WallClockLines("Assert.True(wall.Elapsed.TotalMilliseconds >= 55);\nAssert.Equal(1, end.ElapsedMinutes);\n"));
    }

    static IEnumerable<string> ProjectFailures(string library, string xml)
    {
        var project = XDocument.Parse(xml).Root!;
        string framework = project.Descendants("TargetFramework").Select(e => e.Value.Trim()).FirstOrDefault() ?? "";
        if (framework != "netstandard2.1") yield return library + ": TargetFramework must be netstandard2.1 (pure C#, no Unity), not " + framework;
        foreach (var item in project.Descendants().Where(e => e.Name.LocalName is "Reference" or "PackageReference" or "ProjectReference" or "HintPath"))
        {
            string entry = item.Name.LocalName + " " + ((string?)item.Attribute("Include") ?? item.Value);
            if (!AllowedReferences[library].Contains(entry))
                yield return library + ": " + entry + " is not allowed; Unity and game calls stay in Runtime, RLO behind Compatibility reflection";
        }
    }

    static IEnumerable<int> RloLines(string text) => Lines(text).Where(l => RloTypeName.IsMatch(l.Text)).Select(l => l.Number);

    static IEnumerable<int> RloLines(string path, string text) => RloLines(text);

    static IEnumerable<int> VersionLines(string path, string text) =>
        Lines(text).Where(l => VersionConstant.Matches(l.Text).Any(m => m.Groups[2].Value != "1"
            && (m.Groups[1].Value.Contains("Schema") || (path.StartsWith("Persistence/", StringComparison.Ordinal) && m.Groups[1].Value.Contains("Version")))))
            .Select(l => l.Number);

    static IEnumerable<int> WallClockLines(string text) => Lines(text).Where(l => WallClockLimit.IsMatch(l.Text) && !Regex.IsMatch(l.Text, @"\.(?:Elapsed\.Total\w+|ElapsedMilliseconds|ElapsedTicks)\s*>=?")).Select(l => l.Number);

    static IEnumerable<int> WallClockLines(string path, string text) => WallClockLines(text);

    static IEnumerable<(int Number, string Text)> Lines(string text) => text.Replace("\r\n", "\n").Split('\n').Select((t, i) => (i + 1, t));

    static List<string> Scan(Func<string, bool> include, Func<string, string, IEnumerable<int>> lines, string message)
    {
        string root = Root();
        var failures = new List<string>();
        foreach (string path in TrackedFiles(root).Where(include).Where(p => File.Exists(Path.Combine(root, p))))
            foreach (int line in lines(path, File.ReadAllText(Path.Combine(root, path))))
                failures.Add(path + ":" + line + ": " + message);
        return failures;
    }

    static IEnumerable<string> TrackedFiles(string root)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string a in new[] { "ls-files", "-z", "--cached", "--others", "--exclude-standard" }) start.ArgumentList.Add(a);
        using var git = Process.Start(start)!;
        string output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct();
    }

    static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "comment-excuses.txt"))) root = root.Parent;
        Assert.NotNull(root);
        return root!.FullName;
    }
}
