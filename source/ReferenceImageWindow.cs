using System;
using System.IO;
using BepInEx.Configuration;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.50.24): a reference picture that floats over the game while you paint, to look at
    // or to trace. The window itself is minimal: a slim strip with minimize and close, the picture, and
    // a corner grip; everything (strip and buttons too) follows the opacity. Unlocked: drag the picture
    // or strip to move it, drag the corner to resize it. Locked: it is only drawn, behind the plugin's
    // windows, so clicks and strokes pass through it to the model. Load, Lock, Opacity, rotation and
    // flips sit in the main window, so the main window can be minimized while the reference stays.
    // One reference, remembered between sessions.
    internal static class ReferenceOverlay
    {
        private const int WindowId = 0x434650A;
        private const float Strip = 20f, Grip = 30f, MinimumSize = 80f, MaximumZoom = 16f; // By Claude (0.50.26): grip 18 -> 30 px
        private static ConfigFile file;
        private static ConfigEntry<string> pathEntry;
        private static ConfigEntry<float> xEntry, yEntry, widthEntry, heightEntry, rotationEntry, opacityEntry;
        // By Claude (0.50.26): zoom (1 = whole picture) and where the view sits on the picture: the picture's
        // offset from the window's middle, as a fraction of its drawn size, in the picture's own directions.
        private static ConfigEntry<float> zoomEntry, panXEntry, panYEntry;
        private static int pointerButton; private static Vector2 startPan; private static GUIStyle gripStyle;
        private static ConfigEntry<bool> flipXEntry, flipYEntry, lockedEntry, shownEntry, minimizedEntry;
        private static Texture2D image;
        private static string loadedPath, loadError;
        private static bool controlsOpen, unsaved;
        private static int pointer, drawnFrame = -10;
        private static bool resizing;
        private static Vector2 pointerStart;
        private static Rect startRect;
        private static GUIStyle clearStyle, stripText;

        internal static void Initialize(ConfigFile config)
        {
            const string section = "Reference image";
            file = config;
            pathEntry = config.Bind(section, "ImagePath", "", "The picture shown as a reference while painting (empty = none).");
            xEntry = config.Bind(section, "X", 60f, "Left edge of the reference window (pixels).");
            yEntry = config.Bind(section, "Y", 60f, "Top edge of the reference window (pixels).");
            widthEntry = config.Bind(section, "Width", 420f, "Width of the reference window (pixels).");
            heightEntry = config.Bind(section, "Height", 440f, "Height of the reference window (pixels).");
            rotationEntry = config.Bind(section, "Rotation", 0f, "Rotation of the picture in degrees.");
            opacityEntry = config.Bind(section, "Opacity", .6f, "Opacity of the reference window and its picture (0.05 to 1).");
            flipXEntry = config.Bind(section, "FlipLeftRight", false, "Mirror the picture left to right.");
            flipYEntry = config.Bind(section, "FlipUpDown", false, "Mirror the picture top to bottom.");
            lockedEntry = config.Bind(section, "Locked", false, "Locked: clicks and strokes pass through the reference to the model.");
            shownEntry = config.Bind(section, "Shown", false, "Show the reference window while Texture Painting is open.");
            minimizedEntry = config.Bind(section, "Minimized", false, "Show only the reference window's slim strip.");
            zoomEntry = config.Bind(section, "Zoom", 1f, "How far the picture is zoomed in (1 = the whole picture fits the window).");
            panXEntry = config.Bind(section, "PanX", 0f, "Where the zoomed view sits on the picture, left to right.");
            panYEntry = config.Bind(section, "PanY", 0f, "Where the zoomed view sits on the picture, top to bottom.");
        }

        private static float Zoom { get { return Mathf.Clamp(zoomEntry.Value, 1f, MaximumZoom); } }

        // By Claude (0.50.26): the picture's drawn size in 'area' (fit at any angle, times the zoom).
        private static Vector2 PictureSize(Rect area)
        {
            float r = rotationEntry.Value * Mathf.Deg2Rad, c = Mathf.Abs(Mathf.Cos(r)), s = Mathf.Abs(Mathf.Sin(r));
            float iw = image.width, ih = image.height, bw = iw * c + ih * s, bh = iw * s + ih * c;
            float scale = Mathf.Min(area.width / bw, area.height / bh) * Zoom;
            return new Vector2(iw * scale, ih * scale);
        }

        // A screen direction turned into the picture's own directions (undoing its rotation).
        private static Vector2 Unrotate(Vector2 v)
        {
            float a = -rotationEntry.Value * Mathf.Deg2Rad, c = Mathf.Cos(a), s = Mathf.Sin(a);
            return new Vector2(v.x * c - v.y * s, v.x * s + v.y * c);
        }

        private static void SetPan(float x, float y)
        {
            Set(panXEntry, Mathf.Clamp(x, -.5f, .5f));
            Set(panYEntry, Mathf.Clamp(y, -.5f, .5f));
        }

        // Zoom to 'zoom', keeping the spot of the picture under 'point' (window coordinates) where it is.
        private static void ZoomAt(Rect area, Vector2 point, float zoom)
        {
            zoom = Mathf.Clamp(zoom, 1f, MaximumZoom);
            float old = Zoom;
            if (Mathf.Abs(zoom - old) < 1e-4f) return;
            if (zoom <= 1.0001f) { Set(zoomEntry, 1f); SetPan(0, 0); return; }
            Vector2 size = PictureSize(area), q = Unrotate(point - area.center);
            Vector2 offset = new Vector2(panXEntry.Value * size.x, panYEntry.Value * size.y);
            float k = zoom / old;
            Vector2 moved = q - (q - offset) * k;
            Set(zoomEntry, zoom);
            SetPan(moved.x / (size.x * k), moved.y / (size.y * k));
        }

        private static void ResetView() { Set(zoomEntry, 1f); SetPan(0, 0); }

        private static bool Ready { get { return pathEntry != null; } }
        private static bool Locked { get { return lockedEntry.Value; } }
        private static bool HasPicture { get { return !string.IsNullOrEmpty(pathEntry.Value); } }
        private static float Opacity { get { return Mathf.Clamp(opacityEntry.Value, .05f, 1f); } }

        // Changes made while dragging are written to the settings file once the mouse is released.
        private static void Set<T>(ConfigEntry<T> entry, T value)
        {
            if (Equals(entry.Value, value)) return;
            bool automatic = file.SaveOnConfigSet;
            try { file.SaveOnConfigSet = false; entry.Value = value; }
            finally { file.SaveOnConfigSet = automatic; }
            unsaved = true;
        }

        private static void Flush()
        {
            if (!unsaved || file == null || pointer != 0 || Input.GetMouseButton(0)) return;
            unsaved = false;
            try { file.Save(); } catch (Exception) { }
        }

        private static Rect WindowRect
        {
            get
            {
                float w = Mathf.Clamp(widthEntry.Value, MinimumSize, Mathf.Max(MinimumSize, Screen.width));
                float h = minimizedEntry.Value ? Strip : Mathf.Clamp(heightEntry.Value, MinimumSize, Mathf.Max(MinimumSize, Screen.height));
                float x = Mathf.Clamp(xEntry.Value, 60 - w, Mathf.Max(0, Screen.width - 60));
                float y = Mathf.Clamp(yEntry.Value, 0, Mathf.Max(0, Screen.height - Strip));
                return new Rect(x, y, w, h);
            }
        }

        // The screen area that takes the pointer: the unlocked window, drawn this frame or just before.
        internal static Rect InteractiveBounds
        {
            get { return Ready && !Locked && shownEntry.Value && image && Time.frameCount - drawnFrame <= 2 ? WindowRect : new Rect(); }
        }
        internal static bool Dragging { get { return pointer != 0; } }

        private static bool EnsureImage()
        {
            string path = pathEntry.Value;
            if (string.IsNullOrEmpty(path)) { Release(); loadedPath = null; return false; }
            if (image && loadedPath == path) return true;
            if (loadedPath == path && loadError != null) return false;
            Release();
            loadedPath = path; loadError = null;
            try
            {
                if (!File.Exists(path)) throw new FileNotFoundException("The picture was moved or deleted: " + path);
                // By Claude (0.50.27): raw (linear) texture. The game renders in linear color, and the GUI does not
                // re-encode what it samples, so an sRGB texture came out darker and more contrasty than the file.
                // Sunshine does re-encode, so there the picture has to be an sRGB texture (2026-12-23).
                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, PaintGameTarget.LinearUiTextures);
                texture.hideFlags = HideFlags.HideAndDontSave;
                if (!texture.LoadImage(File.ReadAllBytes(path)))
                {
                    UnityEngine.Object.Destroy(texture);
                    throw new InvalidOperationException("This file could not be read as a PNG or JPG picture.");
                }
                texture.wrapMode = TextureWrapMode.Clamp;
                texture.filterMode = FilterMode.Bilinear;
                image = texture;
            }
            catch (Exception ex) { loadError = ex.Message; }
            return image;
        }

        private static void Release()
        {
            if (image) UnityEngine.Object.Destroy(image);
            image = null;
        }

        internal static void Dispose()
        {
            FinishPointer();
            Release();
            loadedPath = loadError = null;
            Flush();
        }

        internal static void FinishPointer()
        {
            if (pointer == 0) return;
            if (GUIUtility.hotControl == pointer) GUIUtility.hotControl = 0;
            pointer = 0;
            Flush();
        }

        // ---------------------------------------------------------------- main window controls

        internal static void ShowControls() { controlsOpen = true; } // By Claude (0.50.283)
        internal static void DrawControls(UiTheme theme)
        {
            if (!Ready) return;
            bool before = GUI.enabled;
            bool has = HasPicture;
            if (has) EnsureImage();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent((controlsOpen ? "▼  " : "▶  ") + "Reference image",
                "A picture that floats over the game while you paint, to look at or to trace. Load it here, then Lock it so your strokes pass through it. Lock and Opacity stay in this window, so you can minimize this window and keep only the reference."),
                theme.WrappedButton, GUILayout.ExpandWidth(false))) controlsOpen = !controlsOpen;
            GUI.enabled = before && has;
            bool shown = shownEntry.Value;
            if (GUILayout.Button(new GUIContent(shown ? "Hide" : "Show", shown ? "Hide the reference window. It keeps its picture, place and size." : "Show the reference window again."),
                shown ? theme.SubTabSelected : theme.WrappedButton, GUILayout.Width(58))) Set(shownEntry, !shown);
            if (GUILayout.Button(new GUIContent(Locked ? "Locked" : "Lock", Locked
                    ? "The reference is locked: your pointer, strokes and selections pass through it to the model. Click to unlock it, so you can move it, resize it and use its buttons."
                    : "Lock the reference: it can no longer be moved or clicked, and your pointer, strokes and selections pass through it to the model, so you can trace it."),
                Locked ? theme.SubTabSelected : theme.WrappedButton, GUILayout.Width(70))) { FinishPointer(); Set(lockedEntry, !Locked); }
            GUILayout.Label(new GUIContent("Opacity " + Mathf.RoundToInt(Opacity * 100) + "%", "How solid the reference window and its picture are. Lower it to see the model through the picture."), GUILayout.Width(96));
            float opacity = GUILayout.HorizontalSlider(Opacity, .05f, 1f, theme.Skin.horizontalSlider, theme.Skin.horizontalSliderThumb, GUILayout.MinWidth(60));
            if (Mathf.Abs(opacity - Opacity) > .004f) Set(opacityEntry, Mathf.Round(opacity * 100) / 100f);
            GUI.enabled = before;
            GUILayout.EndHorizontal();
            if (controlsOpen)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(new GUIContent("Load picture…", "Choose a PNG or JPG picture to use as the reference. It opens in its own window over the game, and is remembered next time."), theme.WrappedButton, GUILayout.ExpandWidth(false)))
                {
                    string folder = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                    try { if (has && Directory.Exists(Path.GetDirectoryName(pathEntry.Value))) folder = Path.GetDirectoryName(pathEntry.Value); } catch (Exception) { }
                    string path = TexturePaintFileDialog.Choose(false, folder, "", "Pictures (PNG, JPG)\0*.png;*.jpg;*.jpeg\0\0", "png");
                    if (!string.IsNullOrEmpty(path))
                    {
                        loadedPath = null; loadError = null;
                        Set(pathEntry, path); Set(shownEntry, true); Set(minimizedEntry, false); ResetView();
                        Flush();
                    }
                }
                // By Claude (0.50.26): forget the picture entirely.
                GUI.enabled = before && has;
                if (GUILayout.Button(new GUIContent("Remove picture",
                    "Close the reference and forget this picture: it is unloaded from memory and will not open again next time. The picture file itself is not touched. Reference pictures are never saved into your projects, textures or character cards."),
                    theme.DangerWrappedButton, GUILayout.ExpandWidth(false))) RemovePicture();
                GUI.enabled = before && has;
                if (GUILayout.Button(new GUIContent("Turn ↺", "Turn the picture 90 degrees to the left."), theme.WrappedButton, GUILayout.ExpandWidth(false))) Rotate(-90);
                if (GUILayout.Button(new GUIContent("Turn ↻", "Turn the picture 90 degrees to the right."), theme.WrappedButton, GUILayout.ExpandWidth(false))) Rotate(90);
                if (GUILayout.Button(new GUIContent("Flip ↔", "Mirror the picture left to right."), flipXEntry.Value ? theme.SubTabSelected : theme.WrappedButton, GUILayout.ExpandWidth(false))) Set(flipXEntry, !flipXEntry.Value);
                if (GUILayout.Button(new GUIContent("Flip ↕", "Mirror the picture top to bottom."), flipYEntry.Value ? theme.SubTabSelected : theme.WrappedButton, GUILayout.ExpandWidth(false))) Set(flipYEntry, !flipYEntry.Value);
                if (GUILayout.Button(new GUIContent("Straighten", "Undo the picture's rotation and flips. The window keeps its place and size."), theme.WrappedButton, GUILayout.ExpandWidth(false)))
                { Set(rotationEntry, 0f); Set(flipXEntry, false); Set(flipYEntry, false); }
                GUI.enabled = before;
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
                if (has)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(new GUIContent("Rotation " + Mathf.RoundToInt(rotationEntry.Value) + "°", "Turn the picture freely. The window keeps its size and the picture shrinks to fit inside it."), GUILayout.Width(110));
                    float rotation = GUILayout.HorizontalSlider(rotationEntry.Value, -180f, 180f, theme.Skin.horizontalSlider, theme.Skin.horizontalSliderThumb);
                    if (Mathf.Abs(rotation - rotationEntry.Value) > .5f) Set(rotationEntry, Mathf.Round(rotation));
                    GUILayout.EndHorizontal();
                    // By Claude (0.50.26): zoom here works while locked too; the wheel over the unlocked picture zooms at the pointer.
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(new GUIContent("Zoom " + Mathf.RoundToInt(Zoom * 100) + "%",
                        "Zoom into the picture (up to 1600%). Over the unlocked picture, the mouse wheel zooms in on the spot under the pointer and middle-drag moves the picture inside the window."), GUILayout.Width(110));
                    float steps = GUILayout.HorizontalSlider(Mathf.Log(Zoom, 2f), 0f, 4f, theme.Skin.horizontalSlider, theme.Skin.horizontalSliderThumb);
                    float zoom = Mathf.Pow(2f, steps);
                    if (Mathf.Abs(zoom - Zoom) > .01f)
                    {
                        if (zoom <= 1.01f) ResetView();
                        else { float k = zoom / Zoom; Set(zoomEntry, zoom); SetPan(panXEntry.Value / k, panYEntry.Value / k); } // keeps the middle of the view
                    }
                    if (GUILayout.Button(new GUIContent("Fit", "Show the whole picture again (zoom 100%, centered)."), theme.WrappedButton, GUILayout.Width(44))) ResetView();
                    GUILayout.EndHorizontal();
                    GUILayout.Label(loadError != null ? loadError
                        : Path.GetFileName(pathEntry.Value) + (Locked ? "  ·  locked: strokes pass through it"
                            : "  ·  drag to move, corner to resize, wheel to zoom, middle-drag to look around"), theme.MeshDetail);
                }
                else GUILayout.Label("Load a picture to keep it in view while you paint, or to trace it.", theme.MeshDetail);
            }
            GUI.enabled = before;
            Flush();
        }

        private static void RemovePicture()
        {
            FinishPointer();
            Release();
            loadedPath = loadError = null;
            Set(pathEntry, ""); Set(shownEntry, false); Set(minimizedEntry, false);
            Set(rotationEntry, 0f); Set(flipXEntry, false); Set(flipYEntry, false); ResetView();
            Flush();
        }

        private static void Rotate(float degrees)
        {
            float r = Mathf.Round(rotationEntry.Value + degrees);
            while (r > 180) r -= 360;
            while (r < -180) r += 360;
            Set(rotationEntry, r);
        }

        // ---------------------------------------------------------------- over the game

        // Locked: drawn before the plugin's windows, so they stay on top, without taking any input.
        internal static void DrawBehind(bool active)
        {
            if (!active || !Ready || !Locked || !shownEntry.Value || Event.current.type != EventType.Repaint || !EnsureImage()) return;
            drawnFrame = Time.frameCount;
            Rect rect = WindowRect;
            Color color = GUI.color;
            try
            {
                GUI.color = new Color(1, 1, 1, Opacity);
                if (minimizedEntry.Value) DrawStripLook(new Rect(rect.x, rect.y, rect.width, Strip), true);
                else DrawPicture(new Rect(rect.x, rect.y + Strip, rect.width, rect.height - Strip));
            }
            finally { GUI.color = color; }
        }

        // Unlocked: a window that can be moved, resized, minimized and closed.
        internal static void DrawWindow(UiTheme theme, bool active, bool interactionAllowed)
        {
            if (!active || !Ready || Locked || !shownEntry.Value || !EnsureImage()) { if (pointer != 0) FinishPointer(); return; }
            drawnFrame = Time.frameCount;
            if (clearStyle == null) clearStyle = new GUIStyle();
            Rect rect = WindowRect;
            Color color = GUI.color;
            try
            {
                GUI.color = new Color(1, 1, 1, Opacity);
                GUI.Window(WindowId, rect, delegate(int id) { DrawWindowContents(theme, rect, interactionAllowed); }, GUIContent.none, clearStyle);
            }
            finally { GUI.color = color; }
        }

        private static void DrawWindowContents(UiTheme theme, Rect rect, bool interactionAllowed)
        {
            GUI.color = new Color(1, 1, 1, Opacity);
            DrawStripLook(new Rect(0, 0, rect.width, Strip), false);
            Rect close = new Rect(rect.width - 24, 1, 22, Strip - 2), minimize = new Rect(rect.width - 48, 1, 22, Strip - 2);
            bool before = GUI.enabled;
            GUI.enabled = before && interactionAllowed;
            if (GUI.Button(minimize, UiExplanations.Content(new GUIContent("—", minimizedEntry.Value ? "Show the picture again." : "Fold the reference down to this slim strip."))))
                Set(minimizedEntry, !minimizedEntry.Value);
            if (GUI.Button(close, UiExplanations.Content(new GUIContent("X", "Close the reference window. Show, in the main window's Reference image row, opens it again with the same picture."))))
            { FinishPointer(); Set(shownEntry, false); }
            GUI.enabled = before;
            Rect grip = new Rect(), area = new Rect(0, Strip, rect.width, rect.height - Strip);
            if (!minimizedEntry.Value)
            {
                DrawPicture(area);
                GUI.Label(area, UiExplanations.Content(new GUIContent("", "Left-drag to move the window. Mouse wheel zooms in on the spot under the pointer; middle-drag moves the picture inside the window. Fit, in the main window, shows the whole picture again.")), GUIStyle.none);
                grip = new Rect(rect.width - Grip, rect.height - Grip, Grip, Grip);
                DrawGrip(grip);
                GUI.Label(grip, UiExplanations.Content(new GUIContent("", "Drag this corner to resize the reference window. The picture fits inside it.")), GUIStyle.none);
            }
            HandlePointer(rect, area, grip, interactionAllowed);
            Rect local = new Rect(0, 0, rect.width, rect.height);
            if (local.Contains(Event.current.mousePosition)) UiExplanations.DrawPopup(local, theme);
            Flush();
        }

        private static void DrawStripLook(Rect strip, bool locked)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (stripText == null)
            {
                stripText = new GUIStyle(GUI.skin.label);
                stripText.fontSize = 11; stripText.clipping = TextClipping.Clip; stripText.wordWrap = false;
                stripText.alignment = TextAnchor.MiddleLeft;
                stripText.normal.textColor = new Color(.86f, .9f, 1f);
            }
            Color color = GUI.color;
            GUI.color = new Color(.08f, .1f, .14f, .85f * color.a);
            GUI.DrawTexture(strip, Texture2D.whiteTexture);
            GUI.color = color;
            GUI.Label(new Rect(strip.x + 6, strip.y, Mathf.Max(0, strip.width - (locked ? 8 : 56)), strip.height), locked ? "Reference (locked)" : "Reference", stripText);
        }

        // By Claude (0.50.26): a large, easy-to-see resize corner: three diagonal ridges on a dark backing.
        private static void DrawGrip(Rect grip)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (gripStyle == null)
            {
                gripStyle = new GUIStyle(GUI.skin.label);
                gripStyle.fontSize = 26; gripStyle.alignment = TextAnchor.LowerRight; gripStyle.padding = new RectOffset(0, 1, 0, 0);
                gripStyle.clipping = TextClipping.Overflow; gripStyle.normal.textColor = Color.white;
            }
            Color color = GUI.color;
            GUI.color = new Color(.05f, .07f, .1f, .55f * color.a);
            GUI.DrawTexture(grip, Texture2D.whiteTexture);
            GUI.color = new Color(.85f, .9f, 1f, color.a);
            GUI.Label(grip, "◢", gripStyle);
            GUI.color = color;
        }

        // The picture, rotated, flipped and zoomed, clipped to 'area'.
        private static void DrawPicture(Rect area)
        {
            if (Event.current.type != EventType.Repaint || !image || area.width < 2 || area.height < 2) return;
            float angle = rotationEntry.Value;
            Vector2 size = PictureSize(area);
            Vector2 center = new Vector2(area.width * .5f, area.height * .5f);
            // The pan offset is in the picture's own directions; the rotation below turns it with the picture.
            Rect drawn = new Rect(center.x - size.x * .5f + panXEntry.Value * size.x, center.y - size.y * .5f + panYEntry.Value * size.y, size.x, size.y);
            bool fx = flipXEntry.Value, fy = flipYEntry.Value;
            Rect uv = new Rect(fx ? 1 : 0, fy ? 1 : 0, fx ? -1 : 1, fy ? -1 : 1);
            GUI.BeginGroup(area);
            Matrix4x4 matrix = GUI.matrix;
            try
            {
                if (Mathf.Abs(angle) > .01f) GUIUtility.RotateAroundPivot(angle, center);
                GUI.DrawTextureWithTexCoords(drawn, image, uv, true);
            }
            finally { GUI.matrix = matrix; GUI.EndGroup(); }
        }

        private static void HandlePointer(Rect rect, Rect area, Rect grip, bool interactionAllowed)
        {
            int control = GUIUtility.GetControlID(0x43465A, FocusType.Passive);
            Event e = Event.current;
            EventType type = e.GetTypeForControl(control);
            Vector2 screen = GUIUtility.GUIToScreenPoint(e.mousePosition);
            bool picture = !minimizedEntry.Value && area.Contains(e.mousePosition) && !grip.Contains(e.mousePosition);
            // By Claude (0.50.26): the wheel zooms in on the spot under the pointer.
            if (type == EventType.ScrollWheel && pointer == 0 && interactionAllowed && picture)
            {
                float wheel = e.delta.y != 0 ? e.delta.y : e.delta.x;
                if (wheel != 0) ZoomAt(area, e.mousePosition, Zoom * (wheel < 0 ? 1.25f : 1f / 1.25f));
                e.Use();
            }
            else if (type == EventType.MouseDown && (e.button == 0 || (e.button == 2 && picture)) && pointer == 0 && interactionAllowed)
            {
                Rect buttons = new Rect(rect.width - 50, 0, 50, Strip);
                if (buttons.Contains(e.mousePosition) || !new Rect(0, 0, rect.width, rect.height).Contains(e.mousePosition)) return;
                resizing = e.button == 0 && grip.width > 0 && grip.Contains(e.mousePosition);
                pointer = control; pointerButton = e.button; pointerStart = screen; startRect = rect;
                startPan = new Vector2(panXEntry.Value, panYEntry.Value);
                GUIUtility.hotControl = control;
                GUI.BringWindowToFront(WindowId);
                e.Use();
            }
            else if (pointer != 0 && type == EventType.MouseDrag)
            {
                Vector2 delta = screen - pointerStart;
                if (pointerButton == 2)
                {
                    // Middle-drag: move the picture inside the window (in its own directions).
                    Vector2 size = PictureSize(area), d = Unrotate(delta);
                    SetPan(startPan.x + d.x / Mathf.Max(1f, size.x), startPan.y + d.y / Mathf.Max(1f, size.y));
                }
                else if (resizing)
                {
                    Set(widthEntry, Mathf.Round(Mathf.Clamp(startRect.width + delta.x, MinimumSize, Screen.width)));
                    Set(heightEntry, Mathf.Round(Mathf.Clamp(startRect.height + delta.y, MinimumSize, Screen.height)));
                }
                else
                {
                    Set(xEntry, Mathf.Round(startRect.x + delta.x));
                    Set(yEntry, Mathf.Round(startRect.y + delta.y));
                }
                e.Use();
            }
            else if (pointer != 0 && type == EventType.MouseUp && e.button == pointerButton)
            {
                FinishPointer();
                e.Use();
            }
        }

        // From Update: a release the window missed (pointer let go outside the game, window hidden).
        internal static void Tick()
        {
            if (pointer != 0 && !Input.GetMouseButton(pointerButton)) FinishPointer();
            else Flush();
        }
    }
}
