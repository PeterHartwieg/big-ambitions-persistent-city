using System;
using System.Text;

namespace PersistentCity.Core
{
    public sealed class RivalOutflowLines
    {
        internal RivalOutflowLines(string summary, string[] days) { Summary = summary; Days = days; }
        public string Summary { get; }
        public string[] Days { get; }
    }

    public static class EconomyPanelLines
    {
        public const string RivalUnknown = "Rival food outflow: unknown (history not recorded).";
        public const string NoManagedShops = "No supported player food businesses are currently managed. Unsupported menus retain the game's customer demand.";
        private const string Prefix = FoodFeedback.RivalEstimateLabel + " · ";
        private const string PausedSuffix = ". Resident sales are paused for this shop.";

        public static void AppendRivalBlock(StringBuilder text, RivalOutflowView? view)
            => text.Append(Prefix).AppendLine(view?.Text() ?? RivalUnknown);

        public static RivalOutflowLines Rival(RivalOutflowView? view)
            => view == null ? new RivalOutflowLines(Prefix + RivalUnknown, Array.Empty<string>())
                : new RivalOutflowLines(Prefix + view.SummaryLine(), view.DayRows());

        public static string ShopPaused(string status) => status.Length == 0 ? "" : status + PausedSuffix;

        public static void AppendShopPaused(StringBuilder text, string status)
        {
            if (status.Length > 0) text.Append(status).AppendLine(PausedSuffix);
        }
    }
}
