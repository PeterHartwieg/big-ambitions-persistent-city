using System;

namespace PersistentCity.Core
{
    public readonly struct HudRect
    {
        public HudRect(float x, float y, float width, float height) { X = x; Y = y; Width = width; Height = height; }
        public float X { get; }
        public float Y { get; }
        public float Width { get; }
        public float Height { get; }
        public float Right => X + Width;
        public float Bottom => Y + Height;
        public bool Contains(float x, float y) => x >= X && x < Right && y >= Y && y < Bottom;
        public bool Intersects(HudRect other) => X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;
        public bool Inside(HudRect other) => X >= other.X && Y >= other.Y && Right <= other.Right && Bottom <= other.Bottom;
    }

    public readonly struct HudHeader
    {
        public HudHeader(string title, HudRect titleArea, HudRect close, HudRect research, float height)
        { Title = title; TitleArea = titleArea; Close = close; Research = research; Height = height; }
        public string Title { get; }
        public HudRect TitleArea { get; }
        public HudRect Close { get; }
        public HudRect Research { get; }
        public float Height { get; }
    }

    public static class HudLayout
    {
        public const float ReferenceWidth = 1920, ReferenceHeight = 1080;
        public const float Margin = 20, Gap = 12;
        public const float StripPadding = 8, BoxPadding = 10;
        public const float ReservedBottomLeftWidth = 480, ReservedBottomLeftHeight = 380;
        public const float DialogHalfWidth = 330;
        public const float PanelMaximumWidth = 760, PanelMaximumHeight = 620;
        public const float CloseWidth = 140, CloseHeight = 26, ClosePadding = 6;

        public static float Scale(float screenWidth, float screenHeight)
            => Math.Max(.5f, Math.Max(screenWidth / ReferenceWidth, screenHeight / ReferenceHeight));

        public static HudRect ReservedBottomLeft(float screenWidth, float screenHeight)
        {
            float scale = Scale(screenWidth, screenHeight);
            float width = Math.Min(screenWidth, ReservedBottomLeftWidth * scale), height = Math.Min(screenHeight, ReservedBottomLeftHeight * scale);
            return new HudRect(0, screenHeight - height, width, height);
        }

        public static HudRect DialogColumn(float screenWidth, float screenHeight)
        {
            float half = Math.Min(screenWidth / 2, DialogHalfWidth * Scale(screenWidth, screenHeight));
            return new HudRect(screenWidth / 2 - half, 0, half * 2, screenHeight);
        }

        public static float LeftColumnWidth(float screenWidth, float screenHeight)
            => Math.Max(0, DialogColumn(screenWidth, screenHeight).X - 2 * Margin);

        public static float StripWidth(float screenWidth, float screenHeight, float singleLineTextWidth)
            => Math.Max(0, Math.Min(singleLineTextWidth + 2 * StripPadding, LeftColumnWidth(screenWidth, screenHeight)));

        public static HudRect Strip(float screenWidth, float screenHeight, float width, float textHeight)
            => AboveReserved(screenWidth, screenHeight, width, textHeight + 2 * StripPadding);

        public static HudRect StatusBox(float screenWidth, float screenHeight, float width, float textHeight)
            => AboveReserved(screenWidth, screenHeight, width, textHeight + 2 * BoxPadding);

        public static float StatusBoxWidth(float screenWidth, float screenHeight)
            => Math.Min(680, LeftColumnWidth(screenWidth, screenHeight));

        private static HudRect AboveReserved(float screenWidth, float screenHeight, float width, float height)
        {
            float bottom = ReservedBottomLeft(screenWidth, screenHeight).Y - Gap;
            return new HudRect(Margin, Math.Max(Margin, bottom - height), width, height);
        }

        public static HudRect EconomyPanel(float screenWidth, float screenHeight)
        {
            float width = Math.Min(PanelMaximumWidth, LeftColumnWidth(screenWidth, screenHeight));
            float bottom = ReservedBottomLeft(screenWidth, screenHeight).Y - Gap;
            float height = Math.Min(PanelMaximumHeight, Math.Max(CloseHeight * 4, bottom - Margin));
            return new HudRect(Margin, Margin, width, height);
        }

        public static bool StackedHeader(HudRect panel) => panel.Width < 2 * (CloseWidth + ClosePadding) + ClosePadding;

        private static float ButtonWidth(HudRect panel) => Math.Max(0, Math.Min(CloseWidth, panel.Width - 2 * ClosePadding));

        public const string FullTitle = "PERSISTENT CITY · FOOD BUSINESSES", ShortTitle = "PERSISTENT CITY";
        public const float TitleInset = 8, TitleGap = 4;

        public static HudHeader Header(HudRect panel, float fullTitleWidth, float shortTitleWidth)
        {
            bool stacked = StackedHeader(panel);
            float buttonWidth = ButtonWidth(panel), row = CloseHeight + ClosePadding;
            float closeX = panel.Right - ClosePadding - buttonWidth;
            float researchX = stacked ? closeX : panel.Right - 2 * (ClosePadding + CloseWidth);
            float researchWidth = stacked ? buttonWidth : CloseWidth;
            float beside = Math.Max(0, (stacked ? closeX : researchX) - panel.X - TitleInset - TitleGap);
            float whole = Math.Max(0, panel.Width - 2 * TitleInset);
            string title = fullTitleWidth <= beside || fullTitleWidth <= whole ? FullTitle : ShortTitle;
            float needed = title == FullTitle ? fullTitleWidth : shortTitleWidth;
            bool ownRow = needed > beside;
            float top = panel.Y + ClosePadding + (ownRow ? row : 0);
            var close = new HudRect(closeX, top, buttonWidth, CloseHeight);
            var research = new HudRect(researchX, stacked ? top + row : top, researchWidth, CloseHeight);
            var titleArea = new HudRect(panel.X + TitleInset, ownRow ? panel.Y + ClosePadding : top, ownRow ? whole : beside, CloseHeight);
            float height = ((stacked ? 2 : 1) + (ownRow ? 1 : 0)) * row + ClosePadding;
            return new HudHeader(title, titleArea, close, research, height);
        }
    }
}
