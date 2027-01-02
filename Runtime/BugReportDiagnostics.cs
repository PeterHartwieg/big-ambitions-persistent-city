using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using PersistentCity.Core;
using UnityEngine;

namespace PersistentCity.Runtime
{
    public sealed partial class PopulationRuntime
    {
        private readonly BugReportWindow bugReportWindow = new BugReportWindow();
        private string modRootPath = "";

        private string BugReportDirectory() => Path.Combine(Application.persistentDataPath, "BugReports");

        private void BugReportCommand(string action, string detail)
        {
            if (action.Length == 0 || action == "open")
            {
                bugReportWindow.Show();
                Debug.Log("[Persistent City] Bug report window opened (Ctrl+F9).");
                return;
            }
            if (action == "save")
            {
                try
                {
                    var result = CreateBugReport(detail);
                    Debug.Log("[Persistent City] Bug report saved: " + result.ZipPath + " (entries: " + string.Join(", ", result.IncludedEntries) + ")");
                }
                catch (Exception error)
                {
                    Debug.LogWarning("[Persistent City] Bug report failed: " + error.Message);
                }
                return;
            }
            Debug.LogWarning("[Persistent City] Unknown command. Use: pc bugreport | pc bugreport open | pc bugreport save [note]");
        }

        internal BugReportResult CreateBugReport(string? note)
        {
            var nowUtc = DateTime.UtcNow;
            var metadata = CollectBugReportMetadata(nowUtc);
            string diagnostics = CollectBugReportDiagnostics();
            var attachments = CollectBugReportAttachments();
            var result = BugReportArchive.WriteToDirectory(BugReportDirectory(), nowUtc, metadata, note, diagnostics, attachments);
            log?.Info("Bug report saved: " + result.ZipPath + " (included: " + string.Join(", ", result.IncludedEntries) + ")");
            return result;
        }

        private BugReportMetadata CollectBugReportMetadata(DateTime nowUtc)
        {
            var save = SaveGameManager.Current;
            var city = simulation?.View;
            bool active = !failed && simulation != null && save != null && ReferenceEquals(saveIdentity, save);
            int minute = city != null ? (int)(city.Minute % 1440) : 0;
            return new BugReportMetadata
            {
                CreatedUtc = nowUtc,
                ModVersion = ReadModVersion(),
                GameVersion = Application.version,
                OperatingSystem = SystemInfo.operatingSystem,
                SaveName = save?.SaveGameName ?? "",
                GameDay = city != null ? (int)(city.Minute / 1440) : 0,
                GameTime = city != null ? (minute / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (minute % 60).ToString("00", CultureInfo.InvariantCulture) : "",
                CityStatus = status,
                Residents = city?.ResidentList.Count ?? 0,
                Visitors = city?.VisitorCount ?? 0,
                Active = active,
                Failed = failed,
                FailureStatus = failed ? status : ""
            };
        }

        private static string ReadModVersion()
        {
            var assembly = typeof(PersistentCityMod).Assembly;
            var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            if (info != null && !string.IsNullOrWhiteSpace(info.InformationalVersion)) return info.InformationalVersion;
            return assembly.GetName().Version?.ToString() ?? "unknown";
        }

        private IReadOnlyList<BugReportAttachment> CollectBugReportAttachments()
        {
            var list = new List<BugReportAttachment>();
            string consoleLog = Application.consoleLogPath;
            string playerLog = !string.IsNullOrWhiteSpace(consoleLog) ? consoleLog : Path.Combine(Application.persistentDataPath, "Player.log");
            string logDir = Path.GetDirectoryName(playerLog) ?? Application.persistentDataPath;
            string prevLog = Path.Combine(logDir, "Player-prev.log");
            list.Add(new BugReportAttachment("Player.log", playerLog, BugReportArchive.MaxLogBytes));
            list.Add(new BugReportAttachment("Player-prev.log", prevLog, BugReportArchive.MaxLogBytes));
            if (modRootPath.Length > 0)
                list.Add(new BugReportAttachment("persistent-city.json", Path.Combine(modRootPath, "persistent-city.json")));
            return list;
        }

        private string CollectBugReportDiagnostics()
        {
            var text = new StringBuilder();
            AppendSection(text, "Capabilities", () =>
            {
                var inputs = ReadCapabilityInputs();
                return capabilityReport.Status(CapabilitySnapshot.Build(inputs), Application.version, CapabilitySnapshot.Context(inputs))
                    + "\n" + RloOverruleLine().TrimEnd('\n')
                    + "\n" + settings.ConfigInEffectLine();
            });
            AppendSection(text, "Hook Conflicts", () =>
            {
                var market = foodMarket;
                return HookConflicts.Scan().Text(market != null && market.CheckoutSettled, market?.CheckoutRefusal);
            });
            AppendSection(text, "Clock & Accounting", () =>
                "Active=" + NativeCityClock.Active + ", Factor=" + NativeCityClock.Factor.ToString("F3", CultureInfo.InvariantCulture)
                + ", LagMinutes=" + NativeCityClock.LagMinutes.ToString("F2", CultureInfo.InvariantCulture)
                + ", MaxLagMinutes=" + NativeCityClock.MaximumLagMinutes.ToString("F2", CultureInfo.InvariantCulture)
                + ", HeldOrdinary=" + NativeCityClock.HeldOrdinaryTicks
                + ", HeldSkip=" + NativeCityClock.HeldEconomySkipTicks
                + ", WaitingSeconds=" + NativeCityClock.WaitingSeconds.ToString("F2", CultureInfo.InvariantCulture)
                + ", BoundaryClips=" + NativeCityClock.BoundaryClips
                + "\n" + AccountingDetailLine(fresh: false));
            if (!failed && simulation != null && ReferenceEquals(saveIdentity, SaveGameManager.Current))
            {
                AppendSection(text, "Economy Summary", BuildEconomyText);
                AppendSection(text, "Food Decisions (recent)", () =>
                {
                    string joined = string.Join("\n", foodDecisions.Lines);
                    return joined.Length > 0 ? joined : "(not recording)";
                });
            }
            return text.ToString();
        }

        private static void AppendSection(StringBuilder text, string heading, Func<string> body)
        {
            text.AppendLine("=== " + heading + " ===");
            try
            {
                string content = body();
                text.AppendLine(string.IsNullOrWhiteSpace(content) ? "(empty)" : content.TrimEnd());
            }
            catch (Exception error)
            {
                text.AppendLine("(unavailable: " + error.GetType().Name + ": " + error.Message + ")");
            }
            text.AppendLine();
        }
    }
}
