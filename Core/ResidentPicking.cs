using System;

namespace PersistentCity.Core
{
    public sealed class ResidentPickThrottle
    {
        public const double DefaultIntervalSeconds = 0.05;
        public const float DefaultMovePixels = 1f;
        private readonly double interval;
        private readonly float movePixels;
        private float lastX = float.NaN, lastY = float.NaN;
        private double nextAt = double.NegativeInfinity;
        private bool pending;

        public ResidentPickThrottle(double intervalSeconds = DefaultIntervalSeconds, float movePixels = DefaultMovePixels)
        {
            if (!(intervalSeconds >= 0) || double.IsInfinity(intervalSeconds)) throw new ArgumentOutOfRangeException(nameof(intervalSeconds));
            if (!(movePixels > 0) || float.IsInfinity(movePixels)) throw new ArgumentOutOfRangeException(nameof(movePixels));
            interval = intervalSeconds; this.movePixels = movePixels;
        }

        public long Picks { get; private set; }

        public void ResetPicks() => Picks = 0;

        public bool ShouldPick(double now, float x, float y)
        {
            if (float.IsNaN(x) || float.IsNaN(y)) return false;
            if (float.IsNaN(lastX) || Math.Abs(x - lastX) >= movePixels || Math.Abs(y - lastY) >= movePixels) pending = true;
            if (!pending || now < nextAt) return false;
            pending = false; lastX = x; lastY = y; nextAt = now + interval; Picks++;
            return true;
        }

        public void Invalidate() { lastX = lastY = float.NaN; }
    }

    public struct ResidentPickAccumulator
    {
        public string? Id { get; private set; }
        public long Generation { get; private set; }
        public float Score { get; private set; }
        public float Depth { get; private set; }
        public bool Found => Id != null;

        public static bool Hit(float mouseX, float mouseY, float footX, float footY, float headX, float headY, float minimumHalfWidth, out float score)
        {
            score = float.PositiveInfinity;
            float height = footY - headY;
            if (!(height > 0) || float.IsInfinity(height) || float.IsNaN(footX) || float.IsNaN(headX)) return false;
            float pad = height * 0.1f;
            if (mouseY < headY - pad || mouseY > footY + pad) return false;
            float t = Math.Max(0, Math.Min(1, (mouseY - headY) / height));
            float axis = headX + (footX - headX) * t;
            float halfWidth = Math.Max(minimumHalfWidth, height * 0.3f);
            float dx = Math.Abs(mouseX - axis);
            if (dx > halfWidth) return false;
            score = dx / halfWidth + Math.Abs(mouseY - (headY + footY) * 0.5f) / height * 0.5f;
            return true;
        }

        public void Consider(string id, long generation, float score, float depth)
        {
            if (id == null || float.IsNaN(score) || float.IsNaN(depth)) return;
            if (Id != null)
            {
                if (score > Score) return;
                if (score == Score)
                {
                    if (depth > Depth) return;
                    if (depth == Depth && string.CompareOrdinal(id, Id) >= 0) return;
                }
            }
            Id = id; Generation = generation; Score = score; Depth = depth;
        }

        public void Clear() { Id = null; Generation = 0; Score = Depth = 0; }
    }

    public enum NativeMouseAction { Allow, Suppress, SuppressAndReleaseHolds }

    public static class InspectorPointerGate
    {
        public static bool DrawsHover(bool visible, bool fresh, bool hovered, bool hoveredIsSelected)
            => visible && fresh && hovered && !hoveredIsSelected;
    }

    public sealed class InspectorPanelGuard
    {
        private HudRect panel, closing;
        private int drawnFrame = -10, closingFrame = -10;

        public void Drawn(HudRect area, int frame)
        {
            if (area.Width <= 0 && panel.Width > 0 && frame - drawnFrame <= 1 && frame >= drawnFrame && closingFrame != frame) { closing = panel; closingFrame = frame; }
            panel = area; drawnFrame = frame;
        }

        public void Closed(HudRect area, int frame) { closing = area; closingFrame = frame; }

        public bool Contains(float x, float y, int frame) => Contains(x, y, frame, default);

        public bool Contains(float x, float y, int frame, HudRect current)
            => frame - drawnFrame <= 1 && frame >= drawnFrame && panel.Width > 0 && (panel.Contains(x, y) || current.Width > 0 && current.Contains(x, y))
                || frame == closingFrame && closing.Width > 0 && closing.Contains(x, y);
    }

    public sealed class InspectorPressClaim
    {
        private readonly InspectorPointerGesture gesture = new InspectorPointerGesture();
        private int decidedFrame = -1, ownedFrame = -1, claimedFrame = -1, lateCloseFrame = -10;
        private bool suppress, decidedPress, lateCloseReleased;

        public bool Owned => gesture.Owned;

        public void ExpireStale(int frame, bool pressed, bool released = false, bool anyButtonDown = false)
        {
            bool lateClose = frame == lateCloseFrame && (!lateCloseReleased || released && !anyButtonDown);
            if (pressed && gesture.Owned && frame != claimedFrame && !lateClose) gesture.Reset();
        }

        public void GuiReleased(int frame)
        {
            if (frame <= lateCloseFrame) lateCloseReleased = true;
        }

        public bool AlreadyDecided(int frame, out bool suppressNative)
        {
            suppressNative = suppress;
            return frame == decidedFrame;
        }

        public NativeMouseAction Decide(int frame, bool pressed, bool released, bool anyButtonDown, bool nativeHoldActive, bool pointerOnInspector)
        {
            decidedFrame = frame; decidedPress = pressed;
            ExpireStale(frame, pressed, released, anyButtonDown);
            var action = gesture.Decide(pressed, released, anyButtonDown, nativeHoldActive, pointerOnInspector);
            if (pressed && gesture.Owned) claimedFrame = frame;
            if (pointerOnInspector && action != NativeMouseAction.Allow) ownedFrame = frame;
            suppress = action != NativeMouseAction.Allow;
            return action;
        }

        public bool OpensOnPress(int frame, bool guardInstalled, bool normalView, bool nativeUiUnderPointer)
        {
            if (guardInstalled && decidedFrame == frame) return ownedFrame == frame;
            if (!normalView || nativeUiUnderPointer) return false;
            if (guardInstalled) { gesture.Claim(); decidedFrame = ownedFrame = claimedFrame = frame; suppress = decidedPress = true; }
            return true;
        }

        public bool AcceptsPanelPress(int frame, bool guardInstalled)
            => !guardInstalled || decidedFrame != frame || !decidedPress || suppress;

        public void ClaimPanelClose(int frame, bool guardInstalled, bool inputPressedThisFrame)
        {
            if (!guardInstalled) return;
            gesture.Claim(); claimedFrame = frame;
            lateCloseFrame = inputPressedThisFrame ? -10 : frame + 1; lateCloseReleased = false;
            if (decidedFrame != frame) { decidedFrame = frame; suppress = decidedPress = true; }
        }

        public void Reset() { gesture.Reset(); decidedFrame = ownedFrame = claimedFrame = -1; lateCloseFrame = -10; suppress = decidedPress = lateCloseReleased = false; }
    }

    public sealed class InspectorPointerGesture
    {
        public bool Owned { get; private set; }

        public NativeMouseAction Decide(bool pressed, bool released, bool anyButtonDown, bool nativeHoldActive, bool pointerOnInspector)
        {
            if (Owned)
            {
                if (released || !anyButtonDown) { Owned = false; return NativeMouseAction.SuppressAndReleaseHolds; }
                return NativeMouseAction.Suppress;
            }
            if (!pressed || nativeHoldActive || !pointerOnInspector) return NativeMouseAction.Allow;
            Owned = !released && anyButtonDown;
            return NativeMouseAction.Suppress;
        }

        public void Claim() => Owned = true;

        public void Reset() => Owned = false;
    }
}
