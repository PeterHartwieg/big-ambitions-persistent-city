using System;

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

        public static string RivalBlock(RivalOutflowView? view) => Prefix + (view?.Text() ?? RivalUnknown);

        public static RivalOutflowLines Rival(RivalOutflowView? view)
            => view == null ? new RivalOutflowLines(Prefix + RivalUnknown, Array.Empty<string>())
                : new RivalOutflowLines(Prefix + view.SummaryLine(), view.DayRows());

        public static string ShopPaused(string status) => status.Length == 0 ? "" : status + ". Resident sales are paused for this shop.";
    }
}
