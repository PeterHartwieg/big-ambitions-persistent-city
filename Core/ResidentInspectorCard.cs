using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PersistentCity.Core
{
    public sealed class ResidentInspectorCard
    {
        public const int MaxTraits = 5;
        public const int MaxRecentVisits = 4;

        public const string ResidentBadgeColor = "#6EC6E6";
        public const string VisitorBadgeColor = "#F0C674";
        public const string PersonaBadgeColor = "#B8C7DC";
        public const string SectionColor = "#8EA4C2";
        public const string BodyColor = "#E6ECF5";
        public const string MutedColor = "#9AA8BC";
        public const string PositiveColor = "#7BD88F";
        public const string ActiveColor = "#F5C96B";
        public const string WarningColor = "#F0A45D";
        public const string NegativeColor = "#F07178";

        private static readonly char[] RichTextSpecials = { '<', '>' };

        public string Header { get; private set; } = "";
        public string RoleBadgeRich { get; private set; } = "";
        public string RoleBadgePlain { get; private set; } = "";
        public string HomeLabel { get; private set; } = "";
        public string WorkTitle { get; private set; } = "Work";
        public string WorkLabel { get; private set; } = "";
        public string WorkStatus { get; private set; } = "";
        public string RichBody { get; private set; } = "";
        public string PlainBody { get; private set; } = "";

        public static ResidentInspectorCard Build(ResidentInsight insight, IReadOnlyList<ResidentVisitLine>? visits = null)
        {
            if (insight == null) throw new ArgumentNullException(nameof(insight));
            string name = string.IsNullOrEmpty(insight.Name) ? "Resident" : insight.Name;
            var card = new ResidentInspectorCard
            {
                Header = name + (insight.Age > 0 ? ", " + insight.Age.ToString(CultureInfo.InvariantCulture) : ""),
                HomeLabel = insight.Home == null ? "" : insight.Home.Label + (insight.Home.CanNavigate ? "  ↗" : ""),
                WorkLabel = insight.Work == null ? "" : insight.Work.Label + (insight.Work.CanNavigate ? "  ↗" : ""),
                WorkTitle = insight.Work != null && insight.WorkRole == "Studies at" ? "Studies" : "Work",
                WorkStatus = insight.Work != null ? "" : ShortWorkStatus(insight.WorkRole)
            };

            BuildRoleBadge(insight, out string badgeRich, out string badgePlain);
            card.RoleBadgeRich = badgeRich;
            card.RoleBadgePlain = badgePlain;

            var rich = new StringBuilder(512);
            var plain = new StringBuilder(512);

            AppendActivity(rich, plain, insight);
            AppendTraits(rich, plain, insight.Personality);
            AppendLabour(rich, plain, insight.LabourWords);
            AppendBudget(rich, plain, insight.BudgetTier, insight.BudgetWords);
            AppendMeals(rich, plain, insight.Meals);
            AppendVisitsAndOpinions(rich, plain, insight.MemoryWords, visits);

            card.RichBody = rich.ToString().TrimEnd('\n');
            card.PlainBody = plain.ToString().TrimEnd('\n');
            return card;
        }

        public static string PersonaLabel(Persona persona)
        {
            switch (persona)
            {
                case Persona.Commuter: return "Commuter";
                case Persona.Foodie: return "Foodie";
                case Persona.Parent: return "Parent";
                case Persona.Student: return "Student";
                case Persona.Retiree: return "Retiree";
                case Persona.Sporty: return "Sporty";
                case Persona.Grumpy: return "Grumpy";
                default: return "Night Owl";
            }
        }

        public static string BudgetTierLabel(WalletTier tier)
        {
            switch (tier)
            {
                case WalletTier.Working: return "Modest budget";
                case WalletTier.Middle: return "Moderate budget";
                default: return "Comfortable budget";
            }
        }

        public static string Escape(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOfAny(RichTextSpecials) < 0) return text ?? "";
            return text.Replace('<', '‹').Replace('>', '›');
        }

        private static string ShortWorkStatus(string workRole)
        {
            if (workRole == "Retired") return "Retired";
            if (workRole == "No regular workplace") return "None";
            return workRole.Length == 0 ? "—" : "Unknown";
        }

        private static void BuildRoleBadge(ResidentInsight insight, out string rich, out string plain)
        {
            string kindText = insight.Kind == PersonKind.Visitor ? "Visitor" : "Resident";
            string kindColor = insight.Kind == PersonKind.Visitor ? VisitorBadgeColor : ResidentBadgeColor;
            string personaText = PersonaLabel(insight.Persona);
            string household = insight.HouseholdSize == 1 ? "Lives alone"
                : insight.HouseholdSize > 1 ? "Household of " + insight.HouseholdSize.ToString(CultureInfo.InvariantCulture) : "";

            var r = new StringBuilder(128);
            var p = new StringBuilder(64);

            AppendColored(r, kindColor, kindText, bold: true);
            p.Append(kindText);

            AppendColored(r, MutedColor, "  ·  ");
            AppendColored(r, PersonaBadgeColor, personaText, bold: true);
            p.Append(" · ").Append(personaText);

            if (household.Length > 0)
            {
                AppendColored(r, MutedColor, "  ·  " + household);
                p.Append(" · ").Append(household);
            }

            rich = r.ToString();
            plain = p.ToString();
        }

        private static void AppendActivity(StringBuilder rich, StringBuilder plain, ResidentInsight insight)
        {
            if (string.IsNullOrEmpty(insight.Heading)) return;
            AppendSection(rich, plain, "NOW");

            bool travelling = insight.Heading.StartsWith("Heading to ", StringComparison.Ordinal);
            string activityText;
            if (travelling)
            {
                activityText = "→ " + insight.Heading;
                AppendColored(rich, ActiveColor, activityText);
            }
            else if (insight.Heading.StartsWith("Not travelling: ", StringComparison.Ordinal))
            {
                activityText = Capitalize(insight.Heading.Substring("Not travelling: ".Length));
                AppendColored(rich, BodyColor, activityText);
            }
            else
            {
                activityText = insight.Heading;
                AppendColored(rich, BodyColor, activityText);
            }
            rich.Append('\n');
            plain.Append(activityText).Append('\n');

            if (insight.HeadingReason.Length > 0)
            {
                string reason = Capitalize(insight.HeadingReason);
                AppendColored(rich, MutedColor, reason);
                rich.Append('\n');
                plain.Append(reason).Append('\n');
            }
        }

        private static void AppendTraits(StringBuilder rich, StringBuilder plain, IReadOnlyList<string> traits)
        {
            if (traits.Count == 0) return;
            AppendSection(rich, plain, "TRAITS");

            int shown = Math.Min(traits.Count, MaxTraits);
            for (int i = 0; i < shown; i++)
            {
                if (i > 0)
                {
                    AppendColored(rich, MutedColor, " · ");
                    plain.Append(" · ");
                }
                AppendColored(rich, BodyColor, traits[i]);
                plain.Append(traits[i]);
            }
            if (traits.Count > shown)
            {
                string extra = " · +" + (traits.Count - shown).ToString(CultureInfo.InvariantCulture) + " more";
                AppendColored(rich, MutedColor, extra);
                plain.Append(extra);
            }
            rich.Append('\n');
            plain.Append('\n');
        }

        private static void AppendLabour(StringBuilder rich, StringBuilder plain, IReadOnlyList<string> labourWords)
        {
            if (labourWords.Count == 0) return;
            AppendSection(rich, plain, "WORK & SKILLS");
            for (int i = 0; i < labourWords.Count; i++)
            {
                string line = labourWords[i];
                string color = line.StartsWith("Employed by your business", StringComparison.Ordinal) ? PositiveColor : BodyColor;
                AppendColored(rich, color, line);
                rich.Append('\n');
                plain.Append(line).Append('\n');
            }
        }

        private static void AppendBudget(StringBuilder rich, StringBuilder plain, WalletTier? tier, IReadOnlyList<string> budgetWords)
        {
            bool hasWarnings = budgetWords.Count > 0;
            if (!tier.HasValue && !hasWarnings) return;
            AppendSection(rich, plain, "BUDGET");

            if (tier.HasValue)
            {
                string label = BudgetTierLabel(tier.Value);
                string color = tier.Value == WalletTier.Upper ? PositiveColor : BodyColor;
                AppendColored(rich, color, label);
                rich.Append('\n');
                plain.Append(label).Append('\n');
            }
            if (hasWarnings)
            {
                for (int i = 0; i < budgetWords.Count; i++)
                {
                    string word = Capitalize(budgetWords[i]);
                    string color = string.Equals(budgetWords[i], ResidentBudgetWords.BehindOnBills, StringComparison.Ordinal)
                        ? NegativeColor : WarningColor;
                    AppendColored(rich, color, word);
                    rich.Append('\n');
                    plain.Append(word).Append('\n');
                }
            }
        }

        private static void AppendMeals(StringBuilder rich, StringBuilder plain, IReadOnlyList<ResidentMealInsight> meals)
        {
            if (meals.Count == 0) return;
            bool headingWritten = false;
            for (int i = 0; i < meals.Count; i++)
            {
                var meal = meals[i];
                if (meal.State == ResidentMealState.Unknown || meal.State == ResidentMealState.NotRecorded) continue;
                if (!headingWritten) { AppendSection(rich, plain, "TODAY'S MEALS"); headingWritten = true; }
                string kind = ResidentInsight.KindName(meal.Kind);
                string color = MealStateColor(meal.State);
                string mealText = PlayerMealText(meal);
                AppendColored(rich, MutedColor, kind + ": ");
                AppendColored(rich, color, mealText);
                rich.Append('\n');
                plain.Append(kind).Append(": ").Append(mealText).Append('\n');
            }
        }

        private static string PlayerMealText(ResidentMealInsight meal)
        {
            if (meal.State != ResidentMealState.Skipped) return meal.Text;
            if (meal.Text.IndexOf("decision limit", StringComparison.OrdinalIgnoreCase) >= 0
                || meal.Text.IndexOf("already considered", StringComparison.OrdinalIgnoreCase) >= 0
                || meal.Text.IndexOf("game clock passed", StringComparison.OrdinalIgnoreCase) >= 0
                || meal.Text.IndexOf("route information", StringComparison.OrdinalIgnoreCase) >= 0
                || meal.Text.IndexOf("money range", StringComparison.OrdinalIgnoreCase) >= 0
                || meal.Text.IndexOf("no reason recorded", StringComparison.OrdinalIgnoreCase) >= 0)
                return "skipped";
            return meal.Text;
        }

        private static void AppendVisitsAndOpinions(StringBuilder rich, StringBuilder plain, IReadOnlyList<string> memoryWords,
            IReadOnlyList<ResidentVisitLine>? visits)
        {
            bool headingWritten = false;
            for (int i = 0; i < memoryWords.Count; i++)
            {
                string word = memoryWords[i];
                if (IsInternalMemoryLine(word)) continue;
                if (!headingWritten) { AppendSection(rich, plain, "RECENT VISITS & OPINIONS"); headingWritten = true; }
                string text = Capitalize(word);
                string color = MemorySentimentColor(word);
                AppendColored(rich, color, "• " + text);
                rich.Append('\n');
                plain.Append("• ").Append(text).Append('\n');
            }

            if (visits != null && visits.Count > 0)
            {
                int start = Math.Max(0, visits.Count - MaxRecentVisits);
                for (int i = start; i < visits.Count; i++)
                {
                    var visit = visits[i];
                    if (!headingWritten) { AppendSection(rich, plain, "RECENT VISITS & OPINIONS"); headingWritten = true; }
                    string color = VisitSentimentColor(visit.Kind);
                    string prefix = visit.Kind == VenueEventKind.Bought ? "+ "
                        : visit.Kind == VenueEventKind.Refused || visit.Kind == VenueEventKind.Missed ? "! " : "· ";
                    AppendColored(rich, color, prefix + visit.Text);
                    rich.Append('\n');
                    plain.Append(prefix).Append(visit.Text).Append('\n');
                }
            }
        }

        private static bool IsInternalMemoryLine(string word)
            => word.IndexOf("modeled rival", StringComparison.OrdinalIgnoreCase) >= 0
                || word.IndexOf("native service unobserved", StringComparison.OrdinalIgnoreCase) >= 0;

        private static string MealStateColor(ResidentMealState state)
        {
            switch (state)
            {
                case ResidentMealState.Bought: return PositiveColor;
                case ResidentMealState.InProgress: return ActiveColor;
                case ResidentMealState.Skipped: return WarningColor;
                case ResidentMealState.Unconfirmed: return MutedColor;
                default: return BodyColor;
            }
        }

        private static string MemorySentimentColor(string word)
        {
            if (word.StartsWith("a regular at ", StringComparison.Ordinal) || word.StartsWith("usually returns to ", StringComparison.Ordinal))
                return PositiveColor;
            if (word.StartsWith("was let down", StringComparison.Ordinal) || word.StartsWith("found ", StringComparison.Ordinal)
                || word.StartsWith("was not impressed", StringComparison.Ordinal))
                return NegativeColor;
            return MutedColor;
        }

        private static string VisitSentimentColor(VenueEventKind kind)
        {
            switch (kind)
            {
                case VenueEventKind.Bought: return PositiveColor;
                case VenueEventKind.Refused:
                case VenueEventKind.Missed: return NegativeColor;
                default: return MutedColor;
            }
        }

        private static void AppendSection(StringBuilder rich, StringBuilder plain, string title)
        {
            if (rich.Length > 0) { rich.Append('\n'); plain.Append('\n'); }
            AppendColored(rich, SectionColor, title, bold: true);
            rich.Append('\n');
            plain.Append(title).Append('\n');
        }

        private static void AppendColored(StringBuilder target, string hex, string value, bool bold = false)
        {
            target.Append("<color=").Append(hex).Append('>');
            if (bold) target.Append("<b>");
            target.Append(Escape(value));
            if (bold) target.Append("</b>");
            target.Append("</color>");
        }

        private static string Capitalize(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return char.IsLower(text[0]) ? char.ToUpperInvariant(text[0]) + text.Substring(1) : text;
        }
    }
}
