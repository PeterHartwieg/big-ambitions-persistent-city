using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests
{
    public sealed class BugReportTests
    {
        private static BugReportMetadata SampleMetadata() => new BugReportMetadata
        {
            CreatedUtc = new DateTime(2027, 1, 2, 12, 30, 45, DateTimeKind.Utc),
            ModVersion = "0.10.0-persistent-city-candidate",
            GameVersion = "0.10.3682",
            OperatingSystem = "Windows 11",
            SaveName = "FT-Standalone-1",
            GameDay = 4,
            GameTime = "09:15",
            CityStatus = "Active",
            Residents = 15000,
            Visitors = 5000,
            Active = true
        };

        [Fact]
        public void NextZipPath_AvoidsCollisionsWithIncrementingSuffixes()
        {
            var utc = new DateTime(2027, 1, 2, 12, 30, 45, DateTimeKind.Utc);
            string basePath = BugReportArchive.NextZipPath("/tmp/bugs", utc, _ => false);
            Assert.EndsWith("PersistentCity-bugreport-20270102-123045.zip", basePath);

            string second = BugReportArchive.NextZipPath("/tmp/bugs", utc, p => p == basePath);
            Assert.EndsWith("PersistentCity-bugreport-20270102-123045-2.zip", second);

            string third = BugReportArchive.NextZipPath("/tmp/bugs", utc, p => p == basePath || p == second);
            Assert.EndsWith("PersistentCity-bugreport-20270102-123045-3.zip", third);
        }

        [Fact]
        public void WriteToStream_BundlesNoteDiagnosticsAndAttachmentsAndRecordsSkipped()
        {
            using var output = new MemoryStream();
            var attachments = new[]
            {
                new BugReportAttachment("Player.log", "fake/Player.log", BugReportArchive.MaxLogBytes),
                new BugReportAttachment("Player-prev.log", "fake/missing.log", BugReportArchive.MaxLogBytes),
                new BugReportAttachment("persistent-city.json", "fake/config.json")
            };
            var result = BugReportArchive.WriteToStream(
                output,
                "out.zip",
                SampleMetadata(),
                "Customers stuck at register\r\nSteps: open shop",
                "=== Capabilities ===\nall good",
                attachments,
                path => path switch
                {
                    "fake/Player.log" => new MemoryStream(Encoding.UTF8.GetBytes("line1\nline2\n")),
                    "fake/config.json" => new MemoryStream(Encoding.UTF8.GetBytes("{\"Enabled\":true}")),
                    _ => null
                });

            Assert.Contains("report.txt", result.IncludedEntries);
            Assert.Contains("diagnostics.txt", result.IncludedEntries);
            Assert.Contains("Player.log", result.IncludedEntries);
            Assert.Contains("persistent-city.json", result.IncludedEntries);
            Assert.Single(result.SkippedFiles);
            Assert.Contains("Player-prev.log", result.SkippedFiles[0]);

            output.Position = 0;
            using var zip = new ZipArchive(output, ZipArchiveMode.Read);
            Assert.Equal("line1\nline2\n", ReadEntry(zip, "Player.log"));
            Assert.Equal("{\"Enabled\":true}", ReadEntry(zip, "persistent-city.json"));
            Assert.Contains("all good", ReadEntry(zip, "diagnostics.txt"));
            string report = ReadEntry(zip, "report.txt");
            Assert.Contains("Customers stuck at register\nSteps: open shop", report);
            Assert.Contains("FT-Standalone-1", report);
            Assert.Contains("15000 residents, 5000 visitors", report);
            Assert.Contains("Player-prev.log (not found)", report);
        }

        [Fact]
        public void WriteToStream_TailTruncatesOversizedLogWithMarker()
        {
            using var output = new MemoryStream();
            string payload = new string('A', 200) + "TAIL_END_MARKER";
            var attachments = new[] { new BugReportAttachment("Player.log", "big.log", maxBytes: 40) };

            BugReportArchive.WriteToStream(
                output,
                "out.zip",
                SampleMetadata(),
                "",
                "",
                attachments,
                _ => new MemoryStream(Encoding.UTF8.GetBytes(payload)));

            output.Position = 0;
            using var zip = new ZipArchive(output, ZipArchiveMode.Read);
            string logged = ReadEntry(zip, "Player.log");
            Assert.StartsWith("[Truncated by Persistent City bug reporter: kept last 40 bytes", logged);
            Assert.EndsWith("TAIL_END_MARKER", logged);
        }

        [Fact]
        public void WriteToDirectory_ReadsFileHeldOpenForWriting()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "pc-bugreport-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string logPath = Path.Combine(tempDir, "Player.log");
                using (var writer = new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    byte[] bytes = Encoding.UTF8.GetBytes("live unity log line\n");
                    writer.Write(bytes, 0, bytes.Length);
                    writer.Flush();

                    var result = BugReportArchive.WriteToDirectory(
                        Path.Combine(tempDir, "BugReports"),
                        SampleMetadata().CreatedUtc,
                        SampleMetadata(),
                        "Live log test",
                        "diag",
                        new[] { new BugReportAttachment("Player.log", logPath, BugReportArchive.MaxLogBytes) });

                    Assert.True(File.Exists(result.ZipPath));
                    using var zip = ZipFile.OpenRead(result.ZipPath);
                    Assert.Equal("live unity log line\n", ReadEntry(zip, "Player.log"));
                    Assert.Contains("Live log test", ReadEntry(zip, "report.txt"));
                }
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        private static string ReadEntry(ZipArchive zip, string name)
        {
            var entry = zip.GetEntry(name);
            Assert.NotNull(entry);
            using var reader = new StreamReader(entry!.Open(), Encoding.UTF8);
            return reader.ReadToEnd();
        }
    }
}
