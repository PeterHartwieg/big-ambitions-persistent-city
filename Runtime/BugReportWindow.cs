using System;
using PersistentCity.Core;
using UnityEngine;

namespace PersistentCity.Runtime
{
    internal sealed class BugReportWindow
    {
        private const int WindowId = 0x50434252;
        private const string NoteControlName = "PersistentCityBugReportNote";
        private readonly GUI.WindowFunction drawContents;
        private Rect rect;
        private Vector2 noteScroll;
        private GUIStyle? labelStyle, statusStyle, noteStyle;
        private string note = "";
        private string feedback = "";
        private string lastFolder = "";
        private bool open;
        private Func<string, BugReportResult>? submitAction;
        private Func<string>? folderAction;

        internal BugReportWindow() { drawContents = DrawContents; }

        internal bool Open => open;
        internal Rect Area => open ? rect : default;
        internal void Show() { open = true; }
        internal void Hide() { open = false; }
        internal void Toggle() { open = !open; }

        internal void Draw(Func<string, BugReportResult> onSubmit, Func<string> getFolder)
        {
            if (!open) return;
            submitAction = onSubmit;
            folderAction = getFolder;
            if (rect.width <= 0)
            {
                float width = Math.Min(600, Screen.width - 40);
                float height = Math.Min(460, Screen.height - 40);
                rect = new Rect(Math.Max(20, (Screen.width - width) * 0.5f), Math.Max(20, (Screen.height - height) * 0.5f), width, height);
            }
            rect = GUILayout.Window(WindowId, rect, drawContents, "PERSISTENT CITY · BUG REPORT");
            var input = Event.current;
            if ((input.type == EventType.MouseDown || input.type == EventType.MouseUp || input.type == EventType.MouseDrag || input.type == EventType.ScrollWheel)
                && rect.Contains(input.mousePosition))
                input.Use();
            if ((input.type == EventType.KeyDown || input.type == EventType.KeyUp)
                && GUI.GetNameOfFocusedControl() == NoteControlName
                && input.keyCode != KeyCode.Escape
                && !(input.control && input.keyCode == KeyCode.F9))
                input.Use();
        }

        private void DrawContents(int id)
        {
            labelStyle ??= new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 14 };
            statusStyle ??= new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 13 };
            noteStyle ??= new GUIStyle(GUI.skin.textArea) { wordWrap = true, fontSize = 14 };

            GUILayout.BeginHorizontal();
            GUILayout.Label("Describe what happened and how to reproduce it:", labelStyle);
            if (GUILayout.Button("Close", GUILayout.Width(80))) { Hide(); GUILayout.EndHorizontal(); return; }
            GUILayout.EndHorizontal();

            GUILayout.Label("Bundles your note, live diagnostics, persistent-city.json, Player.log and Player-prev.log into one zip. No save files are included.", statusStyle);

            noteScroll = GUILayout.BeginScrollView(noteScroll, GUILayout.ExpandHeight(true));
            GUI.SetNextControlName(NoteControlName);
            note = GUILayout.TextArea(note, BugReportArchive.MaxNoteCharacters, noteStyle, GUILayout.ExpandHeight(true));
            GUILayout.EndScrollView();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Create bug report (.zip)", GUILayout.Height(30))) Submit();
            if (GUILayout.Button("Open folder", GUILayout.Width(110), GUILayout.Height(30))) OpenFolder();
            if (GUILayout.Button("Clear", GUILayout.Width(70), GUILayout.Height(30))) { note = ""; feedback = ""; }
            GUILayout.EndHorizontal();

            if (feedback.Length > 0) GUILayout.Label(feedback, statusStyle);
            GUI.DragWindow(new Rect(0, 0, 10000, 22));
        }

        private void Submit()
        {
            if (submitAction == null) return;
            try
            {
                var result = submitAction(note);
                lastFolder = System.IO.Path.GetDirectoryName(result.ZipPath) ?? "";
                GUIUtility.systemCopyBuffer = result.ZipPath;
                feedback = "Saved to " + result.ZipPath + " (path copied to clipboard). Included: " + string.Join(", ", result.IncludedEntries)
                    + (result.SkippedFiles.Count > 0 ? ". Skipped: " + string.Join(", ", result.SkippedFiles) : ".");
            }
            catch (Exception error)
            {
                feedback = "Could not create bug report: " + error.Message;
            }
        }

        private void OpenFolder()
        {
            string folder = lastFolder.Length > 0 ? lastFolder : folderAction?.Invoke() ?? "";
            if (folder.Length == 0) return;
            try
            {
                System.IO.Directory.CreateDirectory(folder);
                Application.OpenURL("file://" + folder.Replace('\\', '/'));
            }
            catch (Exception error)
            {
                feedback = "Could not open folder: " + error.Message;
            }
        }
    }
}
