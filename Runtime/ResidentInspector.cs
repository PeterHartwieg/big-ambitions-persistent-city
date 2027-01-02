using System;
using HarmonyLib;
using PersistentCity.Core;
using UnityEngine;
using UnityEngine.EventSystems;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace PersistentCity.Runtime
{
    internal static class ModWords
    {
        internal static string Text(string key, string english)
        {
            try
            {
                string text = Localizor.LocalizorManager.Localize(key, (object?)null).ToString();
                return string.IsNullOrEmpty(text) || text == key ? english : text;
            }
            catch (Exception) { return english; }
        }
    }

    internal sealed class ResidentInspector
    {
        private const float RefreshSeconds = 1f;
        private const float PopupWidth = 400, PopupHeight = 360;
        private enum Mode { Closed, Hover, Open }
        private readonly ResidentPickThrottle throttle = new ResidentPickThrottle();
        private Vector2 mouse = new Vector2(float.NaN, float.NaN);
        private string? hoveredId;
        private long hoveredGeneration;
        private string hoveredName = "";
        private Rect hoveredRect;
        private string? selectedId;
        private ResidentInsight? insight;
        private ResidentInspectorCard? card;
        private string richBody = "", plainBody = "", detailBody = "", personality = "", header = "", mapProblem = "";
        private bool showDetails;
        private float nextRefresh;
        private Rect popup;
        private readonly InspectorPanelGuard panelGuard = new InspectorPanelGuard();
        private Vector2 scroll;
        private bool visible;
        private GUIStyle? text, richText, muted, warning, link, title, popupTitle, badge, smallButton;
        private readonly InspectorTiming timing = new InspectorTiming(Stopwatch.Frequency);
        private const string ClickGuardOwner = "persistentcity.resident-inspector-input";
        private static ResidentInspector? guarded;
        private Harmony? clickGuard;
        private Action<string>? warn;
        private bool mapFailureLogged, attachTried;
        private readonly InspectorPressClaim press = new InspectorPressClaim();
        private bool guardFailed, wheelFailed;
        private bool uiBlockInstalled, uiBlockFailed;
        private bool UiBlockActive => uiBlockInstalled && !uiBlockFailed;
        private int updatedFrame = -10;
        private static System.Reflection.FieldInfo? leftHeld, rightHeld;

        public void Attach(Action<string> warning)
        {
            warn = warning;
            if (attachTried) return;
            attachTried = true;
            try
            {
                if (Harmony.HasAnyPatches(ClickGuardOwner)) throw new InvalidOperationException("Inspector input patch ID already owned.");
                var run = AccessTools.Method(typeof(MouseController), nameof(MouseController.Run), Type.EmptyTypes)
                    ?? throw new MissingMethodException("MouseController.Run()");
                leftHeld = AccessTools.Field(typeof(MouseController), "LeftButtonHeld");
                rightHeld = AccessTools.Field(typeof(MouseController), "RightButtonHeld");
                if (leftHeld?.FieldType != typeof(bool) || !leftHeld.IsStatic || rightHeld?.FieldType != typeof(bool) || !rightHeld.IsStatic)
                    throw new MissingFieldException("MouseController hold-walk flags changed.");
                var installing = new Harmony(ClickGuardOwner);
                installing.Patch(run, prefix: new HarmonyMethod(typeof(ResidentInspector), nameof(MouseRunPrefix)));
                clickGuard = installing; guarded = this;
            }
            catch (Exception error) { warning("Resident inspector click guard unavailable; inspector clicks may also reach the game: " + error.Message); }
            if (clickGuard == null) return;
            try
            {
                var input = AccessTools.Method(typeof(CameraControllers.PedestrianCam), "UpdateInput", new[] { typeof(float) })
                    ?? throw new MissingMethodException("PedestrianCam.UpdateInput(float)");
                if (AccessTools.Field(typeof(CameraControllers.PedestrianCam), nameof(CameraControllers.PedestrianCam.distance))?.FieldType != typeof(float))
                    throw new MissingFieldException("PedestrianCam.distance changed.");
                clickGuard.Patch(input, prefix: new HarmonyMethod(typeof(ResidentInspector), nameof(CameraInputPrefix)),
                    postfix: new HarmonyMethod(typeof(ResidentInspector), nameof(CameraInputPostfix)));
            }
            catch (Exception error) { warning("Resident inspector scroll guard unavailable; scrolling the popup may also zoom the camera: " + error.Message); }
            try
            {
                var raycast = AccessTools.Method(typeof(UnityEngine.UI.GraphicRaycaster), nameof(UnityEngine.UI.GraphicRaycaster.Raycast),
                    new[] { typeof(PointerEventData), typeof(System.Collections.Generic.List<RaycastResult>) })
                    ?? throw new MissingMethodException("GraphicRaycaster.Raycast(PointerEventData, List<RaycastResult>)");
                clickGuard.Patch(raycast, prefix: new HarmonyMethod(typeof(ResidentInspector), nameof(UiRaycastPrefix)));
                uiBlockInstalled = true;
            }
            catch (Exception error) { warning("Resident inspector UI block unavailable; native UI under the popup keeps its clicks and the popup yields there: " + error.Message); }
        }

        private static bool UiRaycastPrefix(PointerEventData eventData)
        {
            var owner = guarded;
            if (owner == null || owner.uiBlockFailed || eventData == null) return true;
            try
            {
                Vector2 screen = eventData.position;
                var at = new Vector2(screen.x, Screen.height - screen.y);
                return !(owner.visible && owner.Fresh && owner.selectedId != null && owner.popup.Contains(at)) && !owner.PointerOnPanel(at);
            }
            catch (Exception error)
            {
                owner.uiBlockFailed = true;
                owner.warn?.Invoke("Resident inspector UI block failed and is disabled: " + error);
                return true;
            }
        }

        private static void CameraInputPrefix(CameraControllers.PedestrianCam __instance, out float __state) => __state = __instance.distance;

        private static void CameraInputPostfix(CameraControllers.PedestrianCam __instance, float __state)
        {
            var owner = guarded;
            if (owner == null || owner.wheelFailed) return;
            try { if (owner.PointerOnPopupNow()) __instance.distance = __state; }
            catch (Exception error)
            {
                owner.wheelFailed = true;
                owner.warn?.Invoke("Resident inspector scroll guard failed and is disabled: " + error);
            }
        }

        public void Detach()
        {
            if (ReferenceEquals(guarded, this)) guarded = null;
            press.Reset();
            try { clickGuard?.UnpatchAll(ClickGuardOwner); }
            finally { clickGuard = null; attachTried = false; guardFailed = wheelFailed = uiBlockFailed = uiBlockInstalled = false; }
        }

        private static Vector2 CurrentMouse()
        {
            Vector3 position = Input.mousePosition;
            return new Vector2(position.x, Screen.height - position.y);
        }

        private bool Fresh => updatedFrame >= Time.frameCount - 1;

        private bool PointerOnInspector(Vector2 at) => visible && Fresh && NormalView() && !NativeUiUnderPointer()
            && ((selectedId != null && popup.Contains(at)) || (hoveredId != null && hoveredId != selectedId && hoveredRect.Contains(at)));

        private bool PointerOnPopupNow() => visible && Fresh && selectedId != null && popup.Contains(CurrentMouse()) && NormalView() || PointerOnPanel(CurrentMouse());

        private bool PointerOnPanel(Vector2 at) => panelGuard.Contains(at.x, at.y, Time.frameCount, HudLayout.EconomyPanel(Screen.width, Screen.height));

        public bool AcceptsPanelPress() => press.AcceptsPanelPress(Time.frameCount, clickGuard != null && !guardFailed);

        public void GuiReleased() => press.GuiReleased(Time.frameCount);

        public void PanelDrawn(Rect area) => panelGuard.Drawn(new HudRect(area.x, area.y, area.width, area.height), Time.frameCount);

        public void PanelClosed(Rect area)
        {
            int frame = Time.frameCount;
            panelGuard.Closed(new HudRect(area.x, area.y, area.width, area.height), frame);
            press.ClaimPanelClose(frame, clickGuard != null && !guardFailed, Input.GetMouseButtonDown(0));
        }

        private static bool MouseRunPrefix()
        {
            var owner = guarded;
            if (owner == null || owner.guardFailed) return true;
            try { return !owner.SuppressNativeMouse(); }
            catch (Exception error)
            {
                owner.guardFailed = true; owner.press.Reset();
                owner.warn?.Invoke("Resident inspector click guard failed and is disabled; clicks go to the game: " + error);
                return true;
            }
        }

        private bool SuppressNativeMouse()
        {
            int frame = Time.frameCount;
            if (press.AlreadyDecided(frame, out bool decided)) return decided;
            bool pressed = Input.GetMouseButtonDown(0);
            bool released = Input.GetMouseButtonUp(0);
            bool anyDown = Input.GetMouseButton(0);
            press.ExpireStale(frame, pressed, released, anyDown);
            bool hold = !press.Owned && pressed && ((bool)leftHeld!.GetValue(null) || (bool)rightHeld!.GetValue(null));
            bool onPanel = !press.Owned && pressed && PointerOnPanel(CurrentMouse());
            bool onInspector = onPanel || !press.Owned && pressed && !hold && PointerOnInspector(CurrentMouse());
            if (onPanel) hold = false;
            var action = press.Decide(frame, pressed, released, anyDown, hold, onInspector);
            if (action == NativeMouseAction.SuppressAndReleaseHolds) { leftHeld!.SetValue(null, false); rightHeld!.SetValue(null, false); }
            return action != NativeMouseAction.Allow;
        }

        public void Reset()
        {
            ClearHover(); selectedId = null; insight = null; card = null;
            richBody = plainBody = detailBody = personality = header = mapProblem = ""; showDetails = false;
            throttle.Invalidate();
            press.Reset();
        }

        public void Suspend()
        {
            visible = false; ClearHover(); updatedFrame = -10;
        }

        private Mode Current => selectedId != null ? Mode.Open : hoveredId != null ? Mode.Hover : Mode.Closed;

        private void ClearHover() { hoveredId = null; hoveredGeneration = 0; hoveredName = ""; }

        private static bool NormalView()
        {
            if (CityMap.IsOpen || BuildingManager.IsInsideBuilding || BigAmbitions.PlacementSystem.PlacementSystem.IsInPlacementMode || UI.Smartphone.FullMenu.IsOpen || UI.MiniMenu.MiniMenu.IsOpen
                || PlayerActivity.PlayerActivityUI.IsPanelOpen || UI.InteriorDesigner.InteriorDesignerUI.IsOpen || SubwaySystem.IsRiding
                || GameManager.IsAnyMiniGameActive() || !ScreenshotController.uiIsVisible || ScreenshotController.isInFreeLookMode) return false;
            var screenshot = InstanceBehavior<UI.UIs>.Instance?.screenshot;
            return screenshot == null || !screenshot.enabled;
        }

        private static bool NativeUiUnderPointer()
        {
            var events = EventSystem.current;
            return events != null && events.IsPointerOverGameObject();
        }

        public void Update(CitySimulator simulation, PhysicalPopulation? physical, Rect blocked)
        {
            long started = Stopwatch.GetTimestamp();
            int mode = (int)Current;
            try
            {
                mouse = CurrentMouse();
                visible = NormalView();
                if (!visible || physical == null) { ClearHover(); }
                else
                {
                    var camera = GameManager.GetMainCamera();
                    bool overUi = (blocked.width > 0 && blocked.Contains(mouse)) || (selectedId != null && popup.Contains(mouse));
                    if (camera == null || overUi) ClearHover();
                    else
                    {
                        if (hoveredId != null && (NativeUiUnderPointer() || !physical.TryWalkerRect(camera, hoveredId, hoveredGeneration, out hoveredRect) || !hoveredRect.Contains(mouse)))
                            ClearHover();
                        if (throttle.ShouldPick(Time.unscaledTime, mouse.x, mouse.y) && !NativeUiUnderPointer())
                        {
                            var best = new ResidentPickAccumulator();
                            physical.PickWalker(camera, mouse.x, mouse.y, ref best);
                            if (best.Found && (best.Id != hoveredId || best.Generation != hoveredGeneration))
                            {
                                hoveredId = best.Id; hoveredGeneration = best.Generation;
                                hoveredName = simulation.FindCitizen(best.Id!)?.Identity.Name ?? "";
                                if (!physical.TryWalkerRect(camera, hoveredId!, hoveredGeneration, out hoveredRect)) ClearHover();
                            }
                            else if (!best.Found) ClearHover();
                        }
                    }
                }
                if (visible && selectedId != null && Time.unscaledTime >= nextRefresh) Refresh(simulation);
                updatedFrame = Time.frameCount;
            }
            finally
            {
                timing.Update(mode, Stopwatch.GetTimestamp() - started);
            }
        }

        internal string PopupText => selectedId == null ? "" : showDetails ? detailBody : plainBody;
        internal Func<string, string?>? ShopName { get; set; }
        internal Func<FoodScope, bool>? CurrentOwnShop { get; set; }
        private void Refresh(CitySimulator simulation)
        {
            long started = Stopwatch.GetTimestamp();
            nextRefresh = Time.unscaledTime + RefreshSeconds;
            string? vehicle = CitySimulator.DescribeVehicle(selectedId!);
            insight = vehicle != null ? null : simulation.Inspect(selectedId!, null, FormattedAddress, ShopName, CurrentOwnShop);
            if (vehicle != null)
            {
                card = null;
                plainBody = ModWords.Text(ThroughTraffic.InspectorKey, vehicle) + ".";
                richBody = "<color=" + ResidentInspectorCard.BodyColor + ">" + ResidentInspectorCard.Escape(plainBody) + "</color>";
                detailBody = plainBody;
                personality = "";
                header = "Car";
            }
            else if (insight == null)
            {
                card = null;
                plainBody = "This resident has left the city.";
                richBody = "<color=" + ResidentInspectorCard.MutedColor + ">" + plainBody + "</color>";
                detailBody = plainBody;
                personality = "";
                header = "Resident";
            }
            else
            {
                var visits = VenueFeedbackPanel.ResidentVisits(simulation.VenueFeedback, insight.ResidentId, (int)Math.Floor(simulation.State.Minute / 1440),
                    id => simulation.PlaceLabel(id, FormattedAddress), ModWords.Text);
                card = ResidentInspectorCard.Build(insight, visits);
                header = card.Header;
                richBody = card.RichBody;
                plainBody = card.PlainBody;
                detailBody = insight.Text();
                if (visits.Count > 0)
                {
                    var visitLines = new string[visits.Count];
                    for (int i = 0; i < visits.Count; i++) visitLines[i] = visits[i].Text;
                    detailBody += string.Join(".\n", visitLines) + ".\n";
                }
                personality = insight.Personality.Count == 0 ? "" : "Personality: " + string.Join(" · ", insight.Personality);
            }
            timing.Build(Stopwatch.GetTimestamp() - started);
        }

        public void Draw()
        {
            long started = Stopwatch.GetTimestamp();
            int mode = (int)Current;
            try
            {
                var input = Event.current;
                if (!visible) return;
                if (InspectorPointerGate.DrawsHover(visible, Fresh, hoveredId != null, hoveredId == selectedId))
                {
                    if (input.type == EventType.Repaint) DrawHighlight();
                    else if (input.type == EventType.MouseDown && input.button == 0 && hoveredRect.Contains(input.mousePosition)
                        && !(selectedId != null && popup.Contains(input.mousePosition)) && !PointerOnPanel(input.mousePosition)
                        && press.OpensOnPress(Time.frameCount, clickGuard != null && !guardFailed, NormalView(), NativeUiUnderPointer()))
                    {
                        Open(hoveredId!, input.mousePosition); input.Use();
                    }
                }
                if (selectedId != null)
                {
                    if (!UiBlockActive && IsPointerEvent(input.type) && popup.Contains(input.mousePosition) && NativeUiUnderPointer())
                    {
                        if (input.type == EventType.MouseUp) GUIUtility.hotControl = 0;
                        input.Use();
                    }
                    DrawPopup();
                }
            }
            finally
            {
                timing.Draw(mode, Stopwatch.GetTimestamp() - started);
            }
        }

        private static bool IsPointerEvent(EventType type) => type == EventType.MouseDown || type == EventType.MouseUp
            || type == EventType.MouseDrag || type == EventType.ScrollWheel || type == EventType.ContextClick;

        private void Open(string id, Vector2 at)
        {
            selectedId = id; insight = null; card = null;
            plainBody = detailBody = "Loading…";
            richBody = "<color=" + ResidentInspectorCard.MutedColor + ">Loading…</color>";
            header = "Resident"; personality = mapProblem = ""; showDetails = false; nextRefresh = 0; scroll = Vector2.zero;
            float x = Mathf.Clamp(at.x + 24, 10, Math.Max(10, Screen.width - PopupWidth - 10));
            float y = Mathf.Clamp(at.y - PopupHeight * 0.5f, 10, Math.Max(10, Screen.height - PopupHeight - 10));
            popup = new Rect(x, y, PopupWidth, PopupHeight);
        }

        private void DrawHighlight()
        {
            var previous = GUI.color;
            GUI.color = new Color(1f, .85f, .2f, .9f);
            const float edge = 2;
            GUI.DrawTexture(new Rect(hoveredRect.x, hoveredRect.y, hoveredRect.width, edge), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(hoveredRect.x, hoveredRect.yMax - edge, hoveredRect.width, edge), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(hoveredRect.x, hoveredRect.y, edge, hoveredRect.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(hoveredRect.xMax - edge, hoveredRect.y, edge, hoveredRect.height), Texture2D.whiteTexture);
            GUI.color = previous;
            if (hoveredName.Length > 0)
                GUI.Label(new Rect(hoveredRect.x - 60, hoveredRect.y - 22, hoveredRect.width + 120, 20), hoveredName, Title());
        }

        private GUIStyle Title() => title ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 14, richText = false };

        private void EnsureStyles()
        {
            text ??= new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 13, richText = false, normal = { textColor = new Color(.90f, .93f, .96f) } };
            richText ??= new GUIStyle(text) { richText = true };
            muted ??= new GUIStyle(text) { normal = { textColor = new Color(.60f, .66f, .74f) } };
            warning ??= new GUIStyle(text) { normal = { textColor = new Color(.94f, .64f, .36f) } };
            link ??= new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 13, richText = false, normal = { textColor = new Color(.45f, .75f, 1f) }, hover = { textColor = Color.white } };
            popupTitle ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, fontStyle = FontStyle.Bold, fontSize = 15, richText = false, normal = { textColor = new Color(.96f, .97f, .98f) } };
            badge ??= new GUIStyle(GUI.skin.label) { wordWrap = true, richText = true, fontSize = 12 };
            smallButton ??= new GUIStyle(GUI.skin.button) { fontSize = 11 };
        }

        private static void DrawDivider()
        {
            GUILayout.Space(2);
            var rect = GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true));
            var previous = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, .14f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
            GUILayout.Space(4);
        }

        private void DrawPopup()
        {
            EnsureStyles();
            bool details = showDetails;
            var previous = GUI.color;
            GUI.color = new Color(.075f, .085f, .105f, .97f);
            GUI.DrawTexture(popup, Texture2D.whiteTexture);
            GUI.color = previous;
            GUILayout.BeginArea(popup, GUI.skin.box);
            GUILayout.BeginHorizontal();
            GUILayout.Label(header, popupTitle);
            if (insight != null && GUILayout.Button(details ? "Less" : "Details", smallButton, GUILayout.Width(54)))
            {
                showDetails = !showDetails;
                scroll = Vector2.zero;
            }
            if (GUILayout.Button("×", GUILayout.Width(28))) { selectedId = null; insight = null; card = null; GUILayout.EndHorizontal(); GUILayout.EndArea(); return; }
            GUILayout.EndHorizontal();
            if (insight != null && card != null)
            {
                if (card.RoleBadgeRich.Length > 0) GUILayout.Label(card.RoleBadgeRich, badge);
                AddressRow("Home", insight.Home, card.HomeLabel, "—");
                AddressRow(card.WorkTitle, insight.Work, card.WorkLabel, card.WorkStatus);
                if (mapProblem.Length > 0) GUILayout.Label(mapProblem, warning);
                if (details)
                {
                    if (insight.PersonWords.Length > 0) GUILayout.Label(insight.PersonWords, muted);
                    if (personality.Length > 0) GUILayout.Label(personality, muted);
                }
                DrawDivider();
            }
            scroll = GUILayout.BeginScrollView(scroll);
            if (details && insight != null) GUILayout.Label(detailBody, text);
            else GUILayout.Label(richBody, richText);
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void AddressRow(string label, ResidentAddress? address, string shown, string fallback)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, muted, GUILayout.Width(68));
            if (address == null) GUILayout.Label(fallback, muted);
            else if (!address.CanNavigate) GUILayout.Label(shown, text);
            else if (GUILayout.Button(shown, link))
            {
                try { mapProblem = NativeMap.TryFocus(address, out string problem) ? "" : problem; }
                catch (Exception error)
                {
                    mapProblem = "The map could not open.";
                    if (!mapFailureLogged) { mapFailureLogged = true; warn?.Invoke("Resident inspector map link failed: " + error); }
                }
            }
            GUILayout.EndHorizontal();
        }

        private static readonly Func<string, int, string> FormattedAddress = (street, number) =>
            Streets.AddressHelper.ToFormattedString(new Address(street, number));

        public object Timing => timing.Projection(throttle.Picks, hoveredId, selectedId);

        public void ResetTiming()
        {
            timing.Reset();
            throttle.ResetPicks();
        }
    }
}
