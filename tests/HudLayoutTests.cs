using System.Collections.Generic;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class HudLayoutTests
{
    public static IEnumerable<object[]> Screens()
    {
        yield return new object[] { 1024f, 768f };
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
        var header = HudLayout.Header(panel, FullTitleWidth, ShortTitleWidth);
        var close = header.Close;
        var research = header.Research;
        Assert.True(panel.Inside(new HudRect(0, 0, width, height)));
        Assert.False(panel.Intersects(HudLayout.DialogColumn(width, height)), "panel covers native confirmations at " + width + "x" + height);
        Assert.False(panel.Intersects(HudLayout.ReservedBottomLeft(width, height)));
        Assert.True(panel.Right <= HudLayout.DialogColumn(width, height).X, "panel reaches the reserved dialog column at " + width + "x" + height);
        Assert.True(close.Inside(panel)); Assert.True(research.Inside(panel));
        Assert.False(close.Intersects(research));
        Assert.True(close.Width > 0 && research.Width > 0);
        Assert.True(close.Bottom <= panel.Y + header.Height);
        Assert.True(research.Bottom <= panel.Y + header.Height);
        Assert.True(header.Height < panel.Height);
        Assert.True(header.TitleArea.Inside(panel));
        Assert.False(header.TitleArea.Intersects(close), "title overlaps Close at " + width + "x" + height);
        Assert.False(header.TitleArea.Intersects(research), "title overlaps Research at " + width + "x" + height);
        float needed = header.Title == HudLayout.FullTitle ? FullTitleWidth : ShortTitleWidth;
        Assert.True(needed <= header.TitleArea.Width, header.Title + " needs " + needed + " px but gets " + header.TitleArea.Width + " at " + width + "x" + height);
    }

    private const float FullTitleWidth = 236, ShortTitleWidth = 106;

    [Theory]
    [InlineData(1024f, 768f, true, HudLayout.ShortTitle)]
    [InlineData(1280f, 720f, false, HudLayout.FullTitle)]
    public void ATitleThatDoesNotFitBesideTheButtonsGetsItsOwnRow(float width, float height, bool stacked, string title)
    {
        var panel = HudLayout.EconomyPanel(width, height);
        Assert.Equal(stacked, HudLayout.StackedHeader(panel));
        var header = HudLayout.Header(panel, FullTitleWidth, ShortTitleWidth);
        Assert.Equal(title, header.Title);
        Assert.True(header.TitleArea.Bottom <= header.Close.Y, "the title row sits above the buttons");
        Assert.True(header.TitleArea.Width >= (title == HudLayout.FullTitle ? FullTitleWidth : ShortTitleWidth));
        Assert.Equal(HudLayout.LeftColumnWidth(width, height), panel.Width, 3);
    }

    [Fact]
    public void AWideWindowKeepsTheFullTitleBesideTheButtons()
    {
        var panel = HudLayout.EconomyPanel(1920, 1080);
        var header = HudLayout.Header(panel, FullTitleWidth, ShortTitleWidth);
        Assert.Equal(HudLayout.FullTitle, header.Title);
        Assert.Equal(header.Close.Y, header.TitleArea.Y);
        Assert.Equal(HudLayout.CloseHeight + 2 * HudLayout.ClosePadding, header.Height, 3);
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
    public void AFallbackOpenClaimsThePressWhenTheNativeMouseRunsLaterInTheFrame()
    {
        var press = new InspectorPressClaim();
        Assert.True(press.OpensOnPress(frame: 5, guardInstalled: true, normalView: true, nativeUiUnderPointer: false));
        Assert.True(press.AlreadyDecided(5, out bool suppress));
        Assert.True(suppress, "the native mouse must not act on the press that opened the record");
        Assert.True(press.Owned);
        Assert.Equal(NativeMouseAction.Suppress, press.Decide(6, pressed: false, released: false, anyButtonDown: true, nativeHoldActive: false, pointerOnInspector: false));
        Assert.Equal(NativeMouseAction.SuppressAndReleaseHolds, press.Decide(7, false, released: true, anyButtonDown: false, false, false));
        Assert.Equal(NativeMouseAction.Allow, press.Decide(8, pressed: true, released: false, anyButtonDown: true, nativeHoldActive: false, pointerOnInspector: false));
    }

    [Fact]
    public void ANativeMouseDecisionEarlierInTheFrameDecidesWhetherTheRecordOpens()
    {
        var press = new InspectorPressClaim();
        Assert.Equal(NativeMouseAction.Suppress, press.Decide(5, pressed: true, released: false, anyButtonDown: true, nativeHoldActive: false, pointerOnInspector: true));
        Assert.True(press.OpensOnPress(5, guardInstalled: true, normalView: false, nativeUiUnderPointer: true));
        press.Reset();
        Assert.Equal(NativeMouseAction.Allow, press.Decide(9, pressed: true, released: false, anyButtonDown: true, nativeHoldActive: true, pointerOnInspector: true));
        Assert.False(press.OpensOnPress(9, guardInstalled: true, normalView: true, nativeUiUnderPointer: false));
        Assert.True(press.AlreadyDecided(9, out bool suppress));
        Assert.False(suppress);
    }

    [Fact]
    public void AFallbackPressIsRefusedOutsideTheNormalViewAndUnclaimedWithoutAGuard()
    {
        var press = new InspectorPressClaim();
        Assert.False(press.OpensOnPress(3, guardInstalled: true, normalView: true, nativeUiUnderPointer: true));
        Assert.False(press.OpensOnPress(3, guardInstalled: true, normalView: false, nativeUiUnderPointer: false));
        Assert.False(press.AlreadyDecided(3, out _));
        Assert.True(press.OpensOnPress(4, guardInstalled: false, normalView: true, nativeUiUnderPointer: false));
        Assert.False(press.Owned);
    }

    [Fact]
    public void ThePanelOwnsPressesWhileOnGuiDrawsItWhateverTheInspectorDoes()
    {
        var guard = new InspectorPanelGuard();
        Assert.False(guard.Contains(50, 50, 1));
        guard.Drawn(new HudRect(20, 20, 600, 400), frame: 10);
        Assert.True(guard.Contains(50, 50, 10));
        Assert.True(guard.Contains(50, 50, 11), "the next frame's native mouse still sees the panel drawn last frame");
        Assert.False(guard.Contains(700, 50, 11));
        Assert.False(guard.Contains(50, 50, 12), "a panel no longer drawn stops owning presses");
        guard.Drawn(new HudRect(20, 20, 600, 400), 12);
        guard.Drawn(default, 12);
        Assert.False(guard.Contains(50, 50, 13), "a closed panel stops owning presses");
        var gesture = new InspectorPointerGesture();
        Assert.Equal(NativeMouseAction.Suppress, gesture.Decide(pressed: true, released: false, anyButtonDown: true, nativeHoldActive: false, pointerOnInspector: true));
        Assert.Equal(NativeMouseAction.SuppressAndReleaseHolds, gesture.Decide(false, released: true, anyButtonDown: false, false, false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClosingThePanelStillShieldsTheClosePressFromTheGameWhicheverCallbackRunsFirst(bool nativeFirst)
    {
        var area = new HudRect(20, 20, 600, 400);
        var guard = new InspectorPanelGuard();
        var press = new InspectorPressClaim();
        guard.Drawn(area, 9);
        if (nativeFirst)
        {
            Assert.Equal(NativeMouseAction.Suppress, press.Decide(10, true, false, true, false, guard.Contains(580, 30, 10)));
            guard.Drawn(area, 10); guard.Drawn(default, 10); guard.Drawn(default, 10);
        }
        else
        {
            guard.Drawn(area, 10); guard.Drawn(default, 10); guard.Drawn(default, 10);
            Assert.True(guard.Contains(580, 30, 10), "the native mouse later in the press frame must still see the closed panel");
            Assert.Equal(NativeMouseAction.Suppress, press.Decide(10, true, false, true, false, guard.Contains(580, 30, 10)));
        }
        guard.Drawn(default, 11);
        Assert.False(guard.Contains(580, 30, 11));
        Assert.Equal(NativeMouseAction.SuppressAndReleaseHolds, press.Decide(11, false, true, false, false, false));
        guard.Drawn(default, 12);
        Assert.Equal(NativeMouseAction.Allow, press.Decide(13, true, false, true, false, guard.Contains(580, 30, 13)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheClosePressOnGuiAcceptsStaysWithThePanelAfterTheCursorLeavesIt(bool nextFrame)
    {
        var previous = new HudRect(20, 20, 300, 400);
        var resized = new HudRect(20, 20, 600, 400);
        var guard = new InspectorPanelGuard();
        var press = new InspectorPressClaim();
        guard.Drawn(previous, 9);
        Assert.False(guard.Contains(580, 30, 10), "after a resize the Close button lies outside the previous bounds");
        guard.Closed(resized, 10); press.ClaimPanelClose(10, guardInstalled: true, inputPressedThisFrame: !nextFrame);
        guard.Drawn(default, 10);
        Assert.True(guard.Contains(580, 30, 10), "raycasts in the close frame still see the panel OnGUI drew");
        int nativeFrame = nextFrame ? 11 : 10;
        Assert.Equal(!nextFrame, press.AlreadyDecided(nativeFrame, out bool decided));
        if (nextFrame)
        {
            press.ExpireStale(nativeFrame, pressed: true);
            Assert.True(press.Owned, "a press first polled the frame after Close is still the Close press");
            Assert.Equal(NativeMouseAction.Suppress, press.Decide(nativeFrame, true, false, true, false, guard.Contains(900, 700, nativeFrame)));
        }
        else Assert.True(decided, "the native poll later in the close frame suppresses the press");
        Assert.Equal(NativeMouseAction.SuppressAndReleaseHolds, press.Decide(12, false, true, false, false, false));
        Assert.Equal(NativeMouseAction.Allow, press.Decide(13, true, false, true, false, guard.Contains(900, 700, 13)));
        var unguarded = new InspectorPressClaim();
        unguarded.ClaimPanelClose(10, guardInstalled: false, inputPressedThisFrame: true);
        Assert.False(unguarded.Owned);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APressClaimedWhilePausedExpiresWhenTheNextPressArrives(bool nextOnInspector)
    {
        var press = new InspectorPressClaim();
        Assert.True(press.OpensOnPress(5, guardInstalled: true, normalView: true, nativeUiUnderPointer: false));
        press.ExpireStale(5, pressed: true);
        Assert.True(press.Owned, "the claiming frame keeps its own press");
        press.ExpireStale(40, pressed: false);
        Assert.True(press.Owned);
        press.ExpireStale(41, pressed: true);
        Assert.False(press.Owned, "a new button-down proves the paused press was released");
        Assert.Equal(nextOnInspector ? NativeMouseAction.Suppress : NativeMouseAction.Allow,
            press.Decide(41, pressed: true, released: false, anyButtonDown: true, nativeHoldActive: false, pointerOnInspector: nextOnInspector));
        Assert.Equal(nextOnInspector ? NativeMouseAction.SuppressAndReleaseHolds : NativeMouseAction.Allow,
            press.Decide(42, pressed: false, released: true, anyButtonDown: false, nativeHoldActive: false, pointerOnInspector: false));
        var direct = new InspectorPressClaim();
        Assert.True(direct.OpensOnPress(5, true, true, false));
        Assert.Equal(NativeMouseAction.Allow, direct.Decide(30, pressed: true, released: false, anyButtonDown: true, nativeHoldActive: false, pointerOnInspector: false));
    }

    [Fact]
    public void AfterAResizeTheNativePollFirstInTheFrameSeesTheCurrentPanelAndOnGuiOnlyClosesASuppressedPress()
    {
        var previous = new HudRect(20, 20, 300, 400);
        var current = new HudRect(20, 20, 600, 400);
        var guard = new InspectorPanelGuard();
        var press = new InspectorPressClaim();
        guard.Drawn(previous, 9);
        Assert.False(guard.Contains(580, 30, 10));
        Assert.True(guard.Contains(580, 30, 10, current), "the native hit test uses the panel's current bounds");
        Assert.Equal(NativeMouseAction.Suppress, press.Decide(10, true, false, true, false, guard.Contains(580, 30, 10, current)));
        Assert.True(press.AcceptsPanelPress(10, guardInstalled: true));
        press.ClaimPanelClose(10, guardInstalled: true, inputPressedThisFrame: true);
        Assert.True(press.AlreadyDecided(10, out bool suppressed));
        Assert.True(suppressed);
        Assert.False(guard.Contains(580, 30, 30, current), "a panel no longer drawn does not own presses at its current bounds");

        var allowed = new InspectorPressClaim();
        Assert.Equal(NativeMouseAction.Allow, allowed.Decide(10, true, false, true, false, pointerOnInspector: false));
        Assert.False(allowed.AcceptsPanelPress(10, guardInstalled: true), "OnGUI must not close on a press the game already acted on");
        Assert.True(allowed.AcceptsPanelPress(10, guardInstalled: false));
        Assert.True(allowed.AcceptsPanelPress(11, guardInstalled: true));
        var idle = new InspectorPressClaim();
        Assert.Equal(NativeMouseAction.Allow, idle.Decide(10, false, false, false, false, false));
        Assert.True(idle.AcceptsPanelPress(10, guardInstalled: true), "a poll that saw no press yet does not veto a Close OnGUI receives first");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheFrameAfterCloseAFreshClickReachesTheGameAndTheHeldCloseButtonStaysOwned(bool freshClick)
    {
        var press = new InspectorPressClaim();
        press.ClaimPanelClose(10, guardInstalled: true, inputPressedThisFrame: true);
        Assert.True(press.AlreadyDecided(10, out bool suppressed));
        Assert.True(suppressed);
        if (freshClick)
        {
            Assert.Equal(NativeMouseAction.SuppressAndReleaseHolds, press.Decide(10, false, released: true, anyButtonDown: false, false, false));
            Assert.Equal(NativeMouseAction.Allow, press.Decide(11, pressed: true, released: false, anyButtonDown: true, nativeHoldActive: false, pointerOnInspector: false));
        }
        else
        {
            Assert.Equal(NativeMouseAction.Suppress, press.Decide(11, pressed: false, released: false, anyButtonDown: true, nativeHoldActive: false, pointerOnInspector: false));
            Assert.Equal(NativeMouseAction.SuppressAndReleaseHolds, press.Decide(12, false, released: true, anyButtonDown: false, false, false));
        }
        var skipped = new InspectorPressClaim();
        skipped.ClaimPanelClose(10, guardInstalled: true, inputPressedThisFrame: true);
        Assert.Equal(NativeMouseAction.Allow, skipped.Decide(11, pressed: true, released: false, anyButtonDown: true, nativeHoldActive: false, pointerOnInspector: false));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AfterAGuiFirstCloseTheGuiReleaseLetsTheNextFreshClickReachTheGame(int nextFrameCase)
    {
        var press = new InspectorPressClaim();
        Assert.Equal(NativeMouseAction.Allow, press.Decide(10, false, false, false, false, false));
        press.ClaimPanelClose(10, guardInstalled: true, inputPressedThisFrame: false);
        if (nextFrameCase == 0)
        {
            press.ExpireStale(11, pressed: true, released: false);
            Assert.True(press.Owned, "without a GUI release the button-down polled next frame is still the Close press");
            Assert.Equal(NativeMouseAction.Suppress, press.Decide(11, true, false, true, false, false));
            Assert.Equal(NativeMouseAction.SuppressAndReleaseHolds, press.Decide(12, false, true, false, false, false));
            return;
        }
        press.GuiReleased(10);
        if (nextFrameCase == 1)
        {
            Assert.Equal(NativeMouseAction.Allow, press.Decide(11, pressed: true, released: false, anyButtonDown: true, nativeHoldActive: false, pointerOnInspector: false));
            Assert.False(press.Owned, "a fresh street click after the Close release goes to the game");
        }
        else if (nextFrameCase == 2)
        {
            Assert.Equal(NativeMouseAction.SuppressAndReleaseHolds, press.Decide(11, pressed: true, released: true, anyButtonDown: false, nativeHoldActive: false, pointerOnInspector: false));
        }
        else
        {
            Assert.Equal(NativeMouseAction.Allow, press.Decide(11, pressed: true, released: true, anyButtonDown: true, nativeHoldActive: false, pointerOnInspector: false));
            Assert.False(press.Owned, "a held street press batched with the Close release goes to the game");
            Assert.Equal(NativeMouseAction.Allow, press.Decide(12, pressed: false, released: true, anyButtonDown: false, nativeHoldActive: false, pointerOnInspector: false));
        }
        Assert.Equal(NativeMouseAction.Allow, press.Decide(13, true, false, true, false, false));
    }
}
