using System;
using System.Collections.Generic;
using System.Globalization;
using Localizor;
using System.Linq;
using System.Text;
using PersistentCity.Core;
using UnityEngine;

namespace PersistentCity.Runtime
{
    public sealed partial class PopulationRuntime
    {
        private bool showEconomy;
        private readonly FoodPanelRefresh economyRefresh = new FoodPanelRefresh();
        private Func<string>? economyBuilder;
        private int economyShopPage;
        private Vector2 economyScroll;
        private GUIStyle? economyLabel;
        private Rect economyRect;
        private IReadOnlyList<StandbyToggleEntry> cachedStandbyEntries = Array.Empty<StandbyToggleEntry>();
        public object InspectorTiming => inspector.Timing;
        public object InspectorDiagnostics => inspector.Timing;
        public void ResetInspectorTiming() => inspector.ResetTiming();
        private static string LocalizedName(string id) => string.IsNullOrWhiteSpace(id) ? "Unspecified"
            : LocalizorManager.Localize(id, (object?)null).ToString();
        public object EconomyOverview => simulation == null || simulation.View.Food == null
            ? new { active = false } : CityViewReports.EconomyOverview(simulation.View);
        public object NativeEconomyAccounts => foodMarket?.ReadAccounts() ?? Array.Empty<NativeFoodAccount>();
        public object FoodFeedbackOverview
        {
            get
            {
                var money = simulation?.FoodMoney; var city = simulation?.View; var food = city?.Food;
                if (money == null || city == null || food == null) return new { active = false };
                long requests = money.Requests, rebuilds = money.Rebuilds;
                var current = money.Snapshot(); var rescan = CityViewReports.RescanFoodMoney(city);
                int day = (int)(city.Minute / 1440); var history = CityViewReports.FoodHistory(city);
                int recordingSince = CityViewReports.FoodRecordingSince(city); int v2RecordingSince = CityViewReports.FoodRecordingSinceV2(city);
                return new { active = true, day, panelBuilds = economyRefresh.Builds, requestsBefore = requests, rebuildsBefore = rebuilds, countersMatchRescan = current.Equals(rescan),
                    counters = current.ToString(), rescan = rescan.ToString(), moneyText = current.Text(), rivalLabel = FoodFeedback.RivalEstimateLabel,
                    shops = food.ScopeList.Select(s => new { s.PlaceId, s.BusinessId, weeks = history.WeeksText(s.PlaceId, s.BusinessId, day, recordingSince),
                        feedbackV2 = FeedbackV2Text(history, s.PlaceId, s.BusinessId, foodMarket?.JournalFor(s.BusinessId), day, v2RecordingSince),
                        evicted = foodMarket?.JournalFor(s.BusinessId)?.Evicted ?? 0 }).ToArray() };
            }
        }
        private static string FeedbackV2Text(FoodHistoryReport history, string placeId, string businessId, ShopObservation? journal, int day, int recordingSince)
        {
            var text = new StringBuilder(); history.AppendPeriods(text, placeId, businessId, day, recordingSince);
            history.AppendJournal(text, journal, placeId, businessId, day, recordingSince, LocalizedName); return text.ToString();
        }
        private static string Amount(Money amount) => Amount(amount.Units);
        private static string Amount(System.Numerics.BigInteger units)
            => ((decimal)units / Money.UnitsPerDollar).ToString("C0", CultureInfo.GetCultureInfo("en-US"));
        private static string Dollars(float amount) => amount.ToString("C0", CultureInfo.GetCultureInfo("en-US"));
        private GUIStyle? statusLine, statusBox;
        private float measuredLineInner = -1, measuredLineHeight;
        private readonly GUIContent statusContent = new GUIContent(), lineContent = new GUIContent();
        private string? measuredLine;
        private float measuredLineWidth;
        private string? measuredStatus, pausedFor, pausedText;
        private float measuredWidth, measuredHeight;
        private void OnGUI()
        {
            var input = Event.current;
            if (input.type == EventType.KeyDown && input.control && input.keyCode == KeyCode.F9)
            { bugReportWindow.Toggle(); input.Use(); }
            bool preparing = HudPreparing();
            double waiting = NativeCityClock.WaitingSeconds;
            var hud = HudStatusNow(preparing, waiting);
            if (failed || preparing)
            {
                if (hud == HudStatus.Held) { DrawStatusLine(HeldLine(waiting)); DrawBugReportWindow(); return; }
                if (failed && !ReferenceEquals(pausedFor, status)) { pausedFor = status; pausedText = "Persistent City is paused. " + status; }
                string message = failed ? pausedText!
                    : HudCityOurs() || NativeCityClock.Active ? PreparingAccountingText
                    : "Persistent City: " + (status.Length == 0 ? "Preparing the city." : status);
                DrawStatusBox(message);
                DrawBugReportWindow();
                return;
            }
            if (!HudCityOurs()) { DrawBugReportWindow(); return; }
            GUI.depth = -10000;
            if (hud == HudStatus.Refused) DrawStatusBox(RefusedAccountingText);
            else if (hud == HudStatus.Held) DrawStatusLine(HeldLine(waiting));
            if (input.type == EventType.MouseUp && input.button == 0) inspector.GuiReleased();
            if (input.type == EventType.KeyDown && input.control && input.keyCode == KeyCode.F8)
            { showEconomy = !showEconomy; economyRefresh.Invalidate(); input.Use(); }
            if (showEconomy) DrawEconomy(); else economyRect = default;
            inspector.PanelDrawn(economyRect);
            if (researchWindow.Open) researchWindow.Draw(ResearchLedgerNow, researchNames ??= ResearchBusinessName);
            DrawBugReportWindow();
            if (!inspectorFailed) inspector.Draw();
        }
        private void DrawBugReportWindow()
        {
            if (bugReportWindow.Open) bugReportWindow.Draw(CreateBugReport, BugReportDirectory);
        }
        private static Rect ToRect(HudRect r) => new Rect(r.X, r.Y, r.Width, r.Height);
        private void DrawStatusBox(string message)
        {
            economyLabel ??= new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 16 };
            statusBox ??= new GUIStyle(economyLabel) { clipping = TextClipping.Overflow };
            float width = HudLayout.StatusBoxWidth(Screen.width, Screen.height), inner = width - 2 * HudLayout.BoxPadding;
            if (!string.Equals(measuredStatus, message, StringComparison.Ordinal) || measuredWidth != inner)
            {
                statusContent.text = message; measuredStatus = message; measuredWidth = inner;
                measuredHeight = statusBox.CalcHeight(statusContent, inner);
            }
            var statusRect = ToRect(HudLayout.StatusBox(Screen.width, Screen.height, width, measuredHeight));
            DrawPanelBackground(statusRect);
            GUI.Label(new Rect(statusRect.x + HudLayout.BoxPadding, statusRect.y + HudLayout.BoxPadding, inner, measuredHeight), message, statusBox);
        }
        private void DrawStatusLine(string message)
        {
            statusLine ??= new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 14, clipping = TextClipping.Overflow };
            if (!string.Equals(measuredLine, message, StringComparison.Ordinal))
            {
                lineContent.text = message; measuredLine = message;
                statusLine.wordWrap = false; measuredLineWidth = statusLine.CalcSize(lineContent).x; statusLine.wordWrap = true;
                measuredLineInner = -1;
            }
            float width = HudLayout.StripWidth(Screen.width, Screen.height, measuredLineWidth), inner = width - 2 * HudLayout.StripPadding;
            if (inner != measuredLineInner) { measuredLineInner = inner; measuredLineHeight = statusLine.CalcHeight(lineContent, inner); }
            var statusRect = ToRect(HudLayout.Strip(Screen.width, Screen.height, width, measuredLineHeight));
            DrawPanelBackground(statusRect);
            GUI.Label(new Rect(statusRect.x + HudLayout.StripPadding, statusRect.y + HudLayout.StripPadding, inner, measuredLineHeight), message, statusLine);
        }
        private static void DrawPanelBackground(Rect area)
        {
            var previousColor = GUI.color;
            GUI.color = new Color(.075f, .085f, .105f, .92f);
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = previousColor;
        }
        private readonly GUIContent economyContent = new GUIContent();
        private string? economyMeasuredText;
        private float economyMeasuredWidth = -1, economyMeasuredHeight;
        private float fullTitleWidth = -1, shortTitleWidth;
        private void DrawEconomy()
        {
            var layout = HudLayout.EconomyPanel(Screen.width, Screen.height);
            var panel = ToRect(layout);
            if (fullTitleWidth < 0)
            {
                fullTitleWidth = GUI.skin.label.CalcSize(new GUIContent(HudLayout.FullTitle)).x;
                shortTitleWidth = GUI.skin.label.CalcSize(new GUIContent(HudLayout.ShortTitle)).x;
            }
            var heading = HudLayout.Header(layout, fullTitleWidth, shortTitleWidth);
            var close = ToRect(heading.Close); var research = ToRect(heading.Research);
            economyRect = panel;
            var input = Event.current;
            if (input.type == EventType.MouseDown && input.button == 0)
            {
                if (close.Contains(input.mousePosition) && inspector.AcceptsPanelPress()) { inspector.PanelClosed(panel); showEconomy = false; economyRect = default; input.Use(); return; }
                if (research.Contains(input.mousePosition)) { researchWindow.Toggle(); input.Use(); }
            }
            var previousColor = GUI.color;
            GUI.color = new Color(.075f, .085f, .105f, 1);
            GUI.DrawTexture(panel, Texture2D.whiteTexture);
            GUI.color = previousColor;
            GUI.Label(ToRect(heading.TitleArea), heading.Title);
            GUI.Button(research, "Research reports");
            GUI.Button(close, "Close · Ctrl+F8");
            float header = heading.Height;
            GUILayout.BeginArea(new Rect(panel.x, panel.y + header, panel.width, panel.height - header), GUI.skin.box);
            economyLabel ??= new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 16 };
            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Report bug · Ctrl+F9", GUILayout.Width(170))) bugReportWindow.Toggle();
            GUILayout.EndHorizontal();
            var food = simulation!.View.Food;
            if (food == null)
            {
                GUILayout.Label("Preparing resident food demand. Eligible player businesses are managed automatically once the city is ready.", economyLabel);
                GUILayout.EndArea(); ConsumePanelPointer(input, panel); return;
            }
            int pages = Math.Max(1, (food.ScopeList.Count + FoodFeedbackV2.ShopsPerPage - 1) / FoodFeedbackV2.ShopsPerPage);
            economyShopPage = Math.Min(economyShopPage, pages - 1);
            if (pages > 1)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Previous shops")) { economyShopPage = (economyShopPage + pages - 1) % pages; economyRefresh.Invalidate(); }
                GUILayout.Label("Shops · page " + (economyShopPage + 1) + " / " + pages);
                if (GUILayout.Button("Next shops")) { economyShopPage = (economyShopPage + 1) % pages; economyRefresh.Invalidate(); }
                GUILayout.EndHorizontal();
            }
            economyBuilder ??= BuildEconomyText;
            economyRefresh.Update(showEconomy, Time.unscaledTime, economyBuilder);
            string text = economyRefresh.Text;
            float textWidth = Math.Max(40, panel.width - 40);
            if (!ReferenceEquals(economyMeasuredText, text) || economyMeasuredWidth != textWidth)
            {
                economyContent.text = text; economyMeasuredText = text; economyMeasuredWidth = textWidth;
                economyMeasuredHeight = economyLabel.CalcHeight(economyContent, textWidth);
            }
            economyScroll = GUILayout.BeginScrollView(economyScroll);
            var textRect = GUILayoutUtility.GetRect(textWidth, economyMeasuredHeight, GUILayout.Width(textWidth), GUILayout.Height(economyMeasuredHeight));
            GUI.Label(textRect, text, economyLabel);
            DrawStandbyControls();
            GUILayout.EndScrollView(); GUILayout.EndArea();
            ConsumePanelPointer(input, panel);
        }
        private void DrawStandbyControls()
        {
            if (!NativeStandbyWorkers.Active || simulation == null || cachedStandbyEntries.Count == 0) return;
            GUILayout.Space(8);
            GUILayout.Label("Standby roster toggles", economyLabel);
            for (int i = 0; i < cachedStandbyEntries.Count; i++)
            {
                var entry = cachedStandbyEntries[i];
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(entry.ButtonLabel, GUILayout.Width(120)))
                {
                    NativeStandbyWorkers.ToggleStandby(simulation.State, entry.EmployeeId);
                    cachedStandbyEntries = NativeStandbyWorkers.GetStandbyToggleEntries(simulation.State);
                    economyRefresh.Invalidate();
                }
                GUILayout.Label(entry.RowLabel, economyLabel);
                GUILayout.EndHorizontal();
            }
        }
        private void ConsumePanelPointer(Event input, Rect panel)
        {
            if (!researchWindow.Open && !bugReportWindow.Open && (input.type == EventType.MouseDown || input.type == EventType.MouseUp || input.type == EventType.MouseDrag
                || input.type == EventType.ScrollWheel) && panel.Contains(input.mousePosition)) input.Use();
        }
        private string ShopName(string placeId, IPlaceView? place)
            => foodMarket?.NameOf(placeId) ?? (place != null && place.Name.Length > 0 ? place.Name : placeId);
        private const string NoMarketShopStatus = "Waiting for business ownership";
        public object EconomyPanelDiagnostics
        {
            get
            {
                var food = simulation?.View.Food;
                if (simulation == null || food == null) return new { active = false, panelOpen = showEconomy };
                var rival = EconomyPanelLines.Rival(simulation.FreeRivalOutflow());
                var scopes = food.ScopeList;
                var places = new Dictionary<string, IPlaceView>(StringComparer.Ordinal);
                if (scopes.Count > 0) foreach (var p in simulation.View.PlaceList) if (!places.ContainsKey(p.Id)) places.Add(p.Id, p);
                int pages = Math.Max(1, (scopes.Count + FoodFeedbackV2.ShopsPerPage - 1) / FoodFeedbackV2.ShopsPerPage);
                return new {
                    active = true, panelOpen = showEconomy, shopPage = Math.Min(economyShopPage, pages - 1) + 1, shopPages = pages,
                    rivalSummary = rival.Summary, rivalDays = rival.Days,
                    unmanagedShops = foodMarket?.QuietUnmanagedShopStatuses() ?? Array.Empty<string>(),
                    noManagedShops = scopes.Count == 0 ? EconomyPanelLines.NoManagedShops : "",
                    shops = scopes.Select(s => new { s.PlaceId, name = ShopName(s.PlaceId, places.TryGetValue(s.PlaceId, out var p) ? p : null),
                        status = EconomyPanelLines.ShopPaused(foodMarket?.QuietScopeStatus(s.PlaceId) ?? NoMarketShopStatus) }).ToArray()
                };
            }
        }
        private string BuildEconomyText()
        {
            var city = simulation!.View; var food = city.Food!;
            var text = new StringBuilder(); int day = (int)(city.Minute / 1440);
            var counters = simulation.FoodMoney;
            if (counters == null) return "Preparing resident food demand. The food market is not attached yet.";
            var money = counters.Snapshot();
            text.AppendLine(PopulationWords.Headline(day, city.ResidentList.Count, city.VisitorCount, food.ConsumerCount));
            text.AppendLine("Accounting lag " + NativeCityClock.LagMinutes.ToString("F2", CultureInfo.InvariantCulture)
                + " game minutes (longest " + NativeCityClock.MaximumLagMinutes.ToString("F2", CultureInfo.InvariantCulture) + "); calendar holds "
                + NativeCityClock.HeldOrdinaryTicks + " ordinary / " + NativeCityClock.HeldEconomySkipTicks
                + " skip ticks. Configured calendar factor " + NativeCityClock.Factor.ToString("F2", CultureInfo.InvariantCulture) + ".");
            text.AppendLine("Calendar boundary caps " + NativeCityClock.BoundaryClips + "; requested game minutes withheld "
                + NativeCityClock.WithheldMinutes.ToString("F1", CultureInfo.InvariantCulture) + ". Holds and boundary caps extend wall time; they are not repaid by speeding up.");
            string detail = AccountingDetailLine(fresh: false);
            if (detail.Length > 0) text.AppendLine(detail);
            if (food.MealRhythmVersion != 0) text.AppendLine("Breakfast, lunch and dinner follow each resident's waking hours and preferences. On some days people also go out for a morning coffee or an afternoon break. All meals share one wallet; eating at home remains an option.");
            text.AppendLine(PopulationWords.Lines(city.VisitorCount, city.PortalCount));
            text.AppendLine("Workplaces and travel patterns shape nearby demand.");
            string rain = simulation.Rain.Text();
            if (rain.Length > 0) text.AppendLine(rain);
            int uncertain = money.Uncertain;
            if (uncertain > 0) text.AppendLine(uncertain + " purchases await confirmation. Their funds remain held; other consumers continue normally.");
            int blockedReturns = money.BlockedReturns;
            if (blockedReturns > 0) text.AppendLine(blockedReturns + " consumers are waiting for a safe return route. They cannot start another meal trip.");
            var scopes = food.ScopeList;
            if (scopes.Count == 0) text.AppendLine(EconomyPanelLines.NoManagedShops);
            if (foodMarket != null)
                foreach (string explanation in foodMarket.UnmanagedShopStatuses()) text.AppendLine(explanation);
            EconomyPanelLines.AppendRivalBlock(text, simulation.FreeRivalOutflow());
            text.AppendLine();
            var nativeAccounts = foodMarket?.ReadAccounts() ?? Array.Empty<NativeFoodAccount>();
            var regulars = simulation.ProjectRegulars(ObservedOwnShop);
            var history = CityViewReports.FoodHistory(city); int recordingSince = CityViewReports.FoodRecordingSince(city); int v2RecordingSince = CityViewReports.FoodRecordingSinceV2(city);
            var shopPlaces = new Dictionary<string, IPlaceView?>(scopes.Count, StringComparer.Ordinal);
            for (int i = 0; i < scopes.Count; i++) shopPlaces[scopes[i].PlaceId] = null;
            var places = city.PlaceList;
            for (int i = 0; i < places.Count; i++) { var p = places[i]; if (shopPlaces.TryGetValue(p.Id, out var found) && found == null) shopPlaces[p.Id] = p; }
            var accountsByPlace = new Dictionary<string, List<NativeFoodAccount>>(StringComparer.Ordinal);
            foreach (var a in nativeAccounts)
            {
                if (!accountsByPlace.TryGetValue(a.PlaceId, out var list)) accountsByPlace.Add(a.PlaceId, list = new List<NativeFoodAccount>());
                list.Add(a);
            }
            int firstShop = economyShopPage * FoodFeedbackV2.ShopsPerPage;
            for (int shopIndex = firstShop; shopIndex < Math.Min(scopes.Count, firstShop + FoodFeedbackV2.ShopsPerPage); shopIndex++)
            {
                var scope = scopes[shopIndex];
                string? regularText = regulars?.OwnShopText(scope.BusinessId);
                var place = shopPlaces[scope.PlaceId] ?? throw new InvalidOperationException("Managed shop place is missing.");
                text.AppendLine(ShopName(scope.PlaceId, place));
                if (regularText != null) text.AppendLine(regularText);
                EconomyPanelLines.AppendShopPaused(text, foodMarket?.ScopeStatus(scope.PlaceId) ?? NoMarketShopStatus);
                history.AppendShopDays(text, scope.PlaceId, scope.BusinessId, day, recordingSince, Amount, LocalizedName);
                history.AppendPeriods(text, scope.PlaceId, scope.BusinessId, day, v2RecordingSince);
                history.AppendJournal(text, foodMarket?.JournalFor(scope.BusinessId),
                    scope.PlaceId, scope.BusinessId, day, v2RecordingSince, LocalizedName);
                var accounts = accountsByPlace.TryGetValue(scope.PlaceId, out var placeAccounts)
                    ? placeAccounts.OrderByDescending(a => a.Day).Take(3).ToArray() : Array.Empty<NativeFoodAccount>();
                foreach (var a in accounts)
                    text.AppendLine("Address accounts, day " + a.Day + ": " + Dollars(a.Revenue) + " sales − " + Dollars(a.Resources) + " goods − "
                        + Dollars(a.Wages + a.Rent + a.OtherOperatingCosts) + " operating = " + Dollars(a.OperatingProfit) + " operating result");
                if (accounts.Length == 0) text.AppendLine("Native daily cost statement pending settlement.");
                text.AppendLine();
            }
            var purchases = simulation.Purchases;
            if (purchases != null && purchases.Venues.Count > 0)
            {
                text.AppendLine(ModWords.Text(VenueWords.PanelHeading, VenueWords.English(VenueWords.PanelHeading)));
                foreach (var row in VenueFeedbackPanel.Build(simulation.VenueFeedback, purchases.Venues, day))
                    text.AppendLine(VenueFeedbackPanel.Text(row, simulation.PlaceLabel(row.VenueId), ModWords.Text));
                text.AppendLine();
            }
            if (NativeHolidays.Next(day) is string holiday) text.AppendLine(holiday);
            if (money.Budgets > 0) text.Append(money.Text());
            CityViewReports.AppendCityEconomy(text, money, city, day);
            if (NativeLabourMarket.Active || NativeStandbyWorkers.Active)
            {
                text.AppendLine();
                var rating = NativeLabourMarket.GetEmployerRatingSummary(day);
                foreach (string line in NativeStandbyWorkers.BuildPanelLines(simulation.State, day, rating))
                    text.AppendLine(line);
            }
            cachedStandbyEntries = NativeStandbyWorkers.Active
                ? NativeStandbyWorkers.GetStandbyToggleEntries(simulation.State)
                : Array.Empty<StandbyToggleEntry>();
            text.AppendLine();
            text.AppendLine("Offer counts describe evaluated choices, not unique people or all district demand. Native operating results exclude initial investment, loans and personal taxes. Consumer income is modeled outside income/support; native business accounts remain authoritative.");
            return text.ToString();
        }
    }
}
