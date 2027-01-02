using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace PersistentCity.Core
{
    public sealed class BugReportMetadata
    {
        public DateTime CreatedUtc { get; set; }
        public string ModVersion { get; set; } = "";
        public string GameVersion { get; set; } = "";
        public string OperatingSystem { get; set; } = "";
        public string SaveName { get; set; } = "";
        public int GameDay { get; set; }
        public string GameTime { get; set; } = "";
        public string CityStatus { get; set; } = "";
        public int Residents { get; set; }
        public int Visitors { get; set; }
        public bool Active { get; set; }
        public bool Failed { get; set; }
        public string FailureStatus { get; set; } = "";
    }

    public sealed class BugReportAttachment
    {
        public BugReportAttachment(string entryName, string sourcePath, long maxBytes = 0)
        {
            EntryName = entryName;
            SourcePath = sourcePath;
            MaxBytes = maxBytes;
        }

        public string EntryName { get; }
        public string SourcePath { get; }
        public long MaxBytes { get; }
    }

    public sealed class BugReportResult
    {
        public BugReportResult(string zipPath, IReadOnlyList<string> includedEntries, IReadOnlyList<string> skippedFiles)
        {
            ZipPath = zipPath;
            IncludedEntries = includedEntries;
            SkippedFiles = skippedFiles;
        }

        public string ZipPath { get; }
        public IReadOnlyList<string> IncludedEntries { get; }
        public IReadOnlyList<string> SkippedFiles { get; }
    }

    public static class BugReportArchive
    {
        public const long MaxLogBytes = 16L * 1024L * 1024L;
        public const int MaxNoteCharacters = 16384;
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static string NormalizeNote(string? note)
        {
            if (string.IsNullOrEmpty(note)) return "";
            string normalized = note!.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            return normalized.Length > MaxNoteCharacters ? normalized.Substring(0, MaxNoteCharacters) : normalized;
        }

        public static string NextZipPath(string directory, DateTime utcNow, Func<string, bool> exists)
        {
            string stamp = utcNow.ToUniversalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string baseName = "PersistentCity-bugreport-" + stamp;
            string candidate = Path.Combine(directory, baseName + ".zip");
            if (!exists(candidate)) return candidate;
            for (int suffix = 2; suffix < 1000; suffix++)
            {
                candidate = Path.Combine(directory, baseName + "-" + suffix.ToString(CultureInfo.InvariantCulture) + ".zip");
                if (!exists(candidate)) return candidate;
            }
            return Path.Combine(directory, baseName + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".zip");
        }

        public static string FormatReportText(BugReportMetadata metadata, string? note, IReadOnlyList<string> skippedFiles)
        {
            var culture = CultureInfo.InvariantCulture;
            var text = new StringBuilder();
            text.AppendLine("Persistent City Bug Report");
            text.AppendLine("==========================");
            text.AppendLine("Created (UTC): " + metadata.CreatedUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", culture) + "Z");
            text.AppendLine("Mod version:   " + ValueOrNone(metadata.ModVersion));
            text.AppendLine("Game version:  " + ValueOrNone(metadata.GameVersion));
            text.AppendLine("OS:            " + ValueOrNone(metadata.OperatingSystem));
            text.AppendLine("Save:          " + ValueOrNone(metadata.SaveName));
            text.AppendLine("City active:   " + (metadata.Active ? "yes" : "no") + (metadata.Failed ? " (paused/failed)" : ""));
            if (metadata.Active)
            {
                text.AppendLine("Game clock:    Day " + metadata.GameDay.ToString(culture) + (metadata.GameTime.Length > 0 ? " " + metadata.GameTime : ""));
                text.AppendLine("Population:    " + metadata.Residents.ToString(culture) + " residents, " + metadata.Visitors.ToString(culture) + " visitors");
            }
            if (metadata.CityStatus.Length > 0) text.AppendLine("Status:        " + metadata.CityStatus);
            if (metadata.Failed && metadata.FailureStatus.Length > 0) text.AppendLine("Failure:       " + metadata.FailureStatus);
            text.AppendLine();
            text.AppendLine("Player Description");
            text.AppendLine("------------------");
            string cleanNote = NormalizeNote(note);
            text.AppendLine(cleanNote.Length > 0 ? cleanNote : "(No description provided.)");
            if (skippedFiles.Count > 0)
            {
                text.AppendLine();
                text.AppendLine("Skipped Files");
                text.AppendLine("-------------");
                for (int i = 0; i < skippedFiles.Count; i++) text.AppendLine("- " + skippedFiles[i]);
            }
            return text.ToString();
        }

        public static BugReportResult WriteToDirectory(
            string directory,
            DateTime utcNow,
            BugReportMetadata metadata,
            string? note,
            string diagnostics,
            IReadOnlyList<BugReportAttachment> attachments)
        {
            Directory.CreateDirectory(directory);
            string zipPath = NextZipPath(directory, utcNow, File.Exists);
            using (var output = new FileStream(zipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                var result = WriteToStream(output, zipPath, metadata, note, diagnostics, attachments, OpenSharedRead);
                return result;
            }
        }

        public static BugReportResult WriteToStream(
            Stream destination,
            string zipPath,
            BugReportMetadata metadata,
            string? note,
            string diagnostics,
            IReadOnlyList<BugReportAttachment> attachments,
            Func<string, Stream?> openRead)
        {
            var included = new List<string>();
            var skipped = new List<string>();
            using (var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true))
            {
                WriteTextEntry(archive, "diagnostics.txt", diagnostics ?? "");
                included.Add("diagnostics.txt");
                for (int i = 0; i < attachments.Count; i++)
                {
                    var attachment = attachments[i];
                    if (string.IsNullOrWhiteSpace(attachment.EntryName) || string.IsNullOrWhiteSpace(attachment.SourcePath)) continue;
                    try
                    {
                        using (var source = openRead(attachment.SourcePath))
                        {
                            if (source == null)
                            {
                                skipped.Add(attachment.EntryName + " (not found)");
                                continue;
                            }
                            WriteAttachment(archive, attachment.EntryName, source, attachment.MaxBytes);
                            included.Add(attachment.EntryName);
                        }
                    }
                    catch (Exception error)
                    {
                        skipped.Add(attachment.EntryName + " (" + error.GetType().Name + ": " + error.Message + ")");
                    }
                }
                WriteTextEntry(archive, "report.txt", FormatReportText(metadata, note, skipped));
                included.Insert(0, "report.txt");
            }
            return new BugReportResult(zipPath, included, skipped);
        }

        public static Stream? OpenSharedRead(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        private static void WriteTextEntry(ZipArchive archive, string entryName, string content)
        {
            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using (var writer = new StreamWriter(entry.Open(), Utf8NoBom)) writer.Write(content);
        }

        private static void WriteAttachment(ZipArchive archive, string entryName, Stream source, long maxBytes)
        {
            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using (var target = entry.Open())
            {
                if (maxBytes > 0 && source.CanSeek && source.Length > maxBytes)
                {
                    long total = source.Length;
                    string marker = "[Truncated by Persistent City bug reporter: kept last "
                        + maxBytes.ToString(CultureInfo.InvariantCulture) + " bytes of "
                        + total.ToString(CultureInfo.InvariantCulture) + " bytes]\n";
                    byte[] header = Utf8NoBom.GetBytes(marker);
                    target.Write(header, 0, header.Length);
                    source.Seek(total - maxBytes, SeekOrigin.Begin);
                    CopyExact(source, target, maxBytes);
                }
                else source.CopyTo(target);
            }
        }

        private static void CopyExact(Stream source, Stream target, long remaining)
        {
            byte[] buffer = new byte[65536];
            while (remaining > 0)
            {
                int want = remaining < buffer.Length ? (int)remaining : buffer.Length;
                int read = source.Read(buffer, 0, want);
                if (read <= 0) break;
                target.Write(buffer, 0, read);
                remaining -= read;
            }
        }

        private static string ValueOrNone(string? value) => string.IsNullOrWhiteSpace(value) ? "(unknown)" : value!;
    }
}
