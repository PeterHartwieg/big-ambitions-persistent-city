using UI;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.UI;

namespace PersistentCity.Runtime
{
    internal static class NativeSkipScreen
    {
        private const float FadeSeconds = 0.35f;
        private static float since = -1;
        private static Camera? camera;
        private static HDAdditionalCameraData? drawing;
        private static RenderTexture? still;
        private static GameObject? cover;
        public static bool Frozen { get; private set; }

        public static void Step()
        {
            if (!NativeCityClock.ProcessingEconomySkip) { Release(); return; }
            if (since < 0) { since = Time.unscaledTime; return; }
            if (Frozen || Time.unscaledTime - since < FadeSeconds) return;
            if (still == null) Capture(); else Freeze();
        }

        private static void Capture()
        {
            camera = Camera.main;
            if (camera == null || camera.targetTexture != null || !camera.TryGetComponent(out drawing)) { camera = null; return; }
            var front = InstanceBehavior<UIs>.Instance.timeMachine.canvas.rootCanvas;
            still = new RenderTexture(Screen.width, Screen.height, 24);
            camera.targetTexture = still;
            cover = new GameObject("PersistentCitySkipScreen", typeof(Canvas), typeof(RawImage));
            var canvas = cover.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay; canvas.sortingOrder = front.sortingOrder - 1;
            var image = cover.GetComponent<RawImage>();
            image.texture = still; image.raycastTarget = false;
        }

        private static void Freeze()
        {
            Frozen = true;
            if (camera == null || drawing == null) return;
            camera.targetTexture = null;
            drawing.fullscreenPassthrough = true;
        }

        public static void Release()
        {
            if (since < 0) return;
            if (drawing != null) drawing.fullscreenPassthrough = false;
            if (camera != null && camera.targetTexture == still) camera.targetTexture = null;
            if (cover != null) Object.Destroy(cover);
            if (still != null) { still.Release(); Object.Destroy(still); }
            since = -1; camera = null; drawing = null; still = null; cover = null; Frozen = false;
        }
    }
}
