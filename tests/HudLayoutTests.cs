using System.Collections.Generic;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class HudLayoutTests
{
    public static IEnumerable<object[]> Screens()
    {
        yield return new object[] { 1280f, 720f };
        yield return new object[] { 1366f, 768f };
        yield return new object[] { 1600f, 900f };
        yield return new object[] { 1920f, 1080f };
        yield return new object[] { 1920f, 1200f };
        yield return new object[] { 2560f, 1440f };
        yield return new object[] { 3440f, 1440f };
        yield return new object[] { 3840f, 2160f };
    }

    private const float LineHeight = 19, LongLine = 620;

    [Theory]
    [MemberData(nameof(Screens))]
    public void CompactStripKeepsItsWholeTextAndClearsTheMinimapNeedsBarsAndDialogColumn(float width, float height)
    {
        var screen = new HudRect(0, 0, width, height);
        var reserved = HudLayout.ReservedBottomLeft(width, height);
        var dialog = HudLayout.DialogColumn(width, height);
        foreach (float textWidth in new[] { 200f, LongLine, 2000f })
        {
            float strip = HudLayout.StripWidth(width, height, textWidth);
            int lines = textWidth + 2 * HudLayout.StripPadding <= strip ? 1 : (int)System.Math.Ceiling(textWidth / (strip - 2 * HudLayout.StripPadding));
            float textHeight = lines * LineHeight;
            var rect = HudLayout.Strip(width, height, strip, textHeight);
            Assert.True(rect.Height >= textHeight + 2 * HudLayout.StripPadding, "text area is at least the measured text");
            Assert.True(rect.Inside(screen), width + "x" + height);
            Assert.False(rect.Intersects(reserved), "strip overlaps minimap/needs bars at " + width + "x" + height);
            Assert.False(rect.Intersects(dialog), "strip overlaps the dialog column at " + width + "x" + height);
            Assert.True(rect.Bottom <= reserved.Y - HudLayout.Gap + .001f);
        }
    }

    [Theory]
    [MemberData(nameof(Screens))]
    public void StatusBoxIsSizedToItsTextAndSitsAboveTheReservedCorner(float width, float height)
    {
        float boxWidth = HudLayout.StatusBoxWidth(width, height);
        var rect = HudLayout.StatusBox(width, height, boxWidth, 4 * LineHeight);
        Assert.Equal(4 * LineHeight + 2 * HudLayout.BoxPadding, rect.Height, 3);
        Assert.False(rect.Intersects(HudLayout.ReservedBottomLeft(width, height)));
        Assert.False(rect.Intersects(HudLayout.DialogColumn(width, height)));
    }

    [Theory]
    [MemberData(nameof(Screens))]
    public void ExpandedPanelLeavesNativeDialoguesMinimapAndNeedsBarsClear(float width, float height)
    {
        var panel = HudLayout.EconomyPanel(width, height);
        var close = HudLayout.CloseButton(panel);
        var research = HudLayout.ResearchButton(panel);
        Assert.True(panel.Inside(new HudRect(0, 0, width, height)));
        Assert.False(panel.Intersects(HudLayout.DialogColumn(width, height)), "panel covers native confirmations at " + width + "x" + height);
        Assert.False(panel.Intersects(HudLayout.ReservedBottomLeft(width, height)));
        Assert.True(panel.Width >= HudLayout.PanelMinimumWidth);
        Assert.True(close.Inside(panel)); Assert.True(research.Inside(panel));
        Assert.False(close.Intersects(research));
        Assert.True(close.Contains(close.X + close.Width / 2, close.Y + close.Height / 2));
        Assert.True(close.Bottom <= panel.Y + HudLayout.HeaderHeight);
    }

    [Fact]
    public void ReservedCornerScalesWithTheScreen()
    {
        var windowed = HudLayout.ReservedBottomLeft(1280, 720);
        var maximized = HudLayout.ReservedBottomLeft(2560, 1440);
        Assert.Equal(windowed.Width * 2, maximized.Width, 3);
        Assert.Equal(720, windowed.Bottom); Assert.Equal(1440, maximized.Bottom);
    }
}

public sealed class InspectorPointerGateTests
{
    [Fact]
    public void StaleHoverIsNotDrawn()
    {
        Assert.True(InspectorPointerGate.DrawsHover(visible: true, fresh: true, hovered: true, hoveredIsSelected: false));
        Assert.False(InspectorPointerGate.DrawsHover(visible: true, fresh: false, hovered: true, hoveredIsSelected: false));
        Assert.False(InspectorPointerGate.DrawsHover(visible: false, fresh: true, hovered: true, hoveredIsSelected: false));
        Assert.False(InspectorPointerGate.DrawsHover(visible: true, fresh: true, hovered: true, hoveredIsSelected: true));
    }

    [Fact]
    public void APausedClickOpensTheRecordWhenTheNativeMouseDidNotRunThisFrame()
    {
        Assert.True(InspectorPointerGate.OpensOnPress(guardInstalled: true, guardDecidedThisFrame: false, guardOwnedThisPress: false, normalView: true, nativeUiUnderPointer: false));
        Assert.False(InspectorPointerGate.OpensOnPress(true, false, false, normalView: true, nativeUiUnderPointer: true));
        Assert.False(InspectorPointerGate.OpensOnPress(true, false, false, normalView: false, nativeUiUnderPointer: false));
        Assert.True(InspectorPointerGate.OpensOnPress(true, true, guardOwnedThisPress: true, normalView: false, nativeUiUnderPointer: true));
        Assert.False(InspectorPointerGate.OpensOnPress(true, true, guardOwnedThisPress: false, normalView: true, nativeUiUnderPointer: false));
        Assert.True(InspectorPointerGate.OpensOnPress(false, false, false, true, false));
    }

    [Fact]
    public void ThePanelOwnsPressesOnlyWhileItIsOpenAndFresh()
    {
        Assert.True(InspectorPointerGate.OnPanel(fresh: true, panelWidth: 600, panelContainsPointer: true));
        Assert.False(InspectorPointerGate.OnPanel(fresh: true, panelWidth: 0, panelContainsPointer: true));
        Assert.False(InspectorPointerGate.OnPanel(fresh: false, panelWidth: 600, panelContainsPointer: true));
        Assert.False(InspectorPointerGate.OnPanel(fresh: true, panelWidth: 600, panelContainsPointer: false));
        var gesture = new InspectorPointerGesture();
        Assert.Equal(NativeMouseAction.Suppress, gesture.Decide(pressed: true, released: false, anyButtonDown: true, nativeHoldActive: false, pointerOnInspector: true));
        Assert.Equal(NativeMouseAction.SuppressAndReleaseHolds, gesture.Decide(false, released: true, anyButtonDown: false, false, false));
    }
}
