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

        public static HudRect CloseButton(HudRect panel)
        {
            float width = ButtonWidth(panel);
            return new HudRect(panel.Right - ClosePadding - width, panel.Y + ClosePadding, width, CloseHeight);
        }

        public static HudRect ResearchButton(HudRect panel)
        {
            float width = ButtonWidth(panel);
            return StackedHeader(panel)
                ? new HudRect(panel.Right - ClosePadding - width, panel.Y + 2 * ClosePadding + CloseHeight, width, CloseHeight)
                : new HudRect(panel.Right - 2 * (ClosePadding + CloseWidth), panel.Y + ClosePadding, CloseWidth, CloseHeight);
        }

        public const string FullTitle = "PERSISTENT CITY · FOOD BUSINESSES", ShortTitle = "PERSISTENT CITY";

        public static string Title(HudRect panel) => StackedHeader(panel) ? ShortTitle : FullTitle;

        public static float TitleWidth(HudRect panel)
            => Math.Max(0, (StackedHeader(panel) ? CloseButton(panel).X : ResearchButton(panel).X) - panel.X - 12);

        public static float HeaderHeight(HudRect panel) => (StackedHeader(panel) ? 2 : 1) * (CloseHeight + ClosePadding) + ClosePadding;
    }
}
