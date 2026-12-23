using System;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private TexturePaintDocument makerDocument;
        private MotifBrushImage makerImage;
        private Texture2D makerPreview;
        private byte[] makerSelection;
        private long makerRevision;
        private bool makerOriginalColors, makerFraming, makerFrameSet, makerRebuild;
        private bool scrollToMaker, scrollToMakerFrame;
        private int makerControl;
        private Vector2 makerStart, makerEnd, makerLow, makerHigh;
        private string makerName, makerStatus;

        private void OpenBrushMaker()
        {
            CloseBrushMaker();
            makerDocument = document;
            makerName = "My pattern";
            makerOriginalColors = false;
            makerRebuild = scrollToMaker = true;
        }

        private void EndMakerFrame()
        {
            if (makerControl != 0 && GUIUtility.hotControl == makerControl) GUIUtility.hotControl = 0;
            makerControl = 0;
            makerFraming = scrollToMakerFrame = false;
        }

        private void CloseBrushMaker()
        {
            EndMakerFrame();
            if (makerPreview) UnityEngine.Object.Destroy(makerPreview);
            makerDocument = null; makerPreview = null; makerImage = null; makerSelection = null;
            makerFrameSet = makerRebuild = scrollToMaker = false;
            makerStatus = "";
        }

        private void RebuildBrushCandidate()
        {
            makerRebuild = false;
            makerSelection = document.ColorSelectionMask;
            makerRevision = document.GpuRevision;
            makerImage = null;
            if (makerPreview) UnityEngine.Object.Destroy(makerPreview);
            makerPreview = null;
            try
            {
                if (document.ColorSelectionCount == 0) { makerStatus = "Select the pixels you want to use first."; return; }
                int w = document.Width, h = document.Height;
                int x0 = makerFrameSet ? Mathf.FloorToInt(makerLow.x * w) : 0;
                int y0 = makerFrameSet ? Mathf.FloorToInt(makerLow.y * h) : 0;
                int x1 = makerFrameSet ? Mathf.CeilToInt(makerHigh.x * w) : w;
                int y1 = makerFrameSet ? Mathf.CeilToInt(makerHigh.y * h) : h;
                if (composing || document.HasDirty) CompleteComposition();
                int maxSide = Math.Min(2048, Math.Max(x1 - x0, y1 - y0));
                EnsureWorkspaceGrowth((long)maxSide * maxSide * 4 + 144 * 144 * 8);
                MotifBrushImage next = MotifBrushImage.Capture(document.Composite, w, h, makerSelection, x0, y0, x1, y1, makerOriginalColors, mode == 0);
                makerPreview = MakeBrushThumbnail(next);
                makerImage = next;
                makerStatus = "";
            }
            catch (Exception e) { makerStatus = e.Message; }
        }

        // Box-filter straight color in premultiplied form so a fine pattern
        // remains visible in the thumbnail and clear pixels do not tint its edges.
        private static Texture2D MakeBrushThumbnail(MotifBrushImage image)
        {
            int size = Math.Min(144, image.Size);
            Color32[] colors = new Color32[size * size];
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            {
                int x0 = x * image.Size / size, x1 = (x + 1) * image.Size / size;
                int y0 = y * image.Size / size, y1 = (y + 1) * image.Size / size;
                int a = 0, r = 0, g = 0, b = 0;
                for (int sy = y0; sy < y1; sy++) for (int sx = x0; sx < x1; sx++)
                {
                    int i = (sy * image.Size + sx) * 4, alpha = image.Pixels[i + 3];
                    a += alpha;
                    if (!image.OriginalColors) continue;
                    r += image.Pixels[i] * alpha; g += image.Pixels[i + 1] * alpha; b += image.Pixels[i + 2] * alpha;
                }
                bool rgb = image.OriginalColors && a > 0;
                colors[y * size + x] = new Color32(rgb ? (byte)(r / a) : (byte)255, rgb ? (byte)(g / a) : (byte)255,
                    rgb ? (byte)(b / a) : (byte)255, (byte)(a / ((x1 - x0) * (y1 - y0))));
            }
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false, PaintGameTarget.LinearUiTextures);
            try
            {
                texture.hideFlags = HideFlags.HideAndDontSave; texture.wrapMode = TextureWrapMode.Clamp;
                texture.SetPixels32(colors); texture.Apply(false, true);
                return texture;
            }
            catch { UnityEngine.Object.Destroy(texture); throw; }
        }

        private void DrawBrushMaker(UiTheme theme)
        {
            if (makerDocument == null) return;
            if (!PickingSelectionColor || makerDocument != document || !enabled) { CloseBrushMaker(); return; }
            bool idle = !Busy && !gesture && !finishStroke && !colorSelectionPending;
            GUILayout.BeginVertical(theme.MeshPanel);
            GUILayout.Label("Create brush from selection", theme.Heading);
            if (scrollToMaker && Event.current.type == EventType.Repaint)
            { GUI.ScrollTo(GUILayoutUtility.GetLastRect()); scrollToMaker = false; }
            bool original = GUILayout.Toolbar(makerOriginalColors ? 1 : 0, new[] {
                new GUIContent("Use paint color", "Keep the selected shape and use your current paint color each time you apply it."),
                new GUIContent("Keep original colors", "Copy the colors of the current painting target into the brush. When you use a clothing Color mask to select a shape on Main texture, the brush copies the Main texture inside that shape.") }) == 1;
            if (original != makerOriginalColors) { makerOriginalColors = original; makerRebuild = true; }
            if (idle && (makerRebuild || makerSelection != document.ColorSelectionMask || makerRevision != document.GpuRevision)) RebuildBrushCandidate();

            Rect row = GUILayoutUtility.GetRect(144, 144, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                Color before = GUI.color;
                Rect rect = new Rect(row.center.x - 72, row.y, 144, 144);
                for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
                {
                    float tint = (x + y) % 2 == 0 ? .45f : .65f;
                    GUI.color = new Color(tint, tint, tint, 1);
                    GUI.DrawTexture(new Rect(rect.x + x * 18, rect.y + y * 18, 18, 18), Texture2D.whiteTexture);
                }
                GUI.color = makerOriginalColors ? Color.white : new Color(paintColor.r, paintColor.g, paintColor.b, 1f);
                if (makerPreview) GUI.DrawTexture(rect, makerPreview);
                GUI.color = before;
            }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent(makerFraming ? "Cancel framing" : "Frame one pattern", "Drag a box around one copy in 2D view. Only selected pixels inside the box become the brush. Framing keeps your original selection.")))
            {
                if (makerFraming) EndMakerFrame();
                else { makerFraming = targetSection = showInspect = scrollToMakerFrame = true; }
            }
            if (makerFrameSet && GUILayout.Button(new GUIContent("Use whole selection", "Remove the frame and include all selected pixels.")))
            { EndMakerFrame(); makerFrameSet = false; makerRebuild = true; }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Brush name", "Name this brush for the brush selector and for the optional saved copy."), GUILayout.ExpandWidth(false));
            makerName = GUILayout.TextField(makerName, 80);
            GUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(makerStatus)) GUILayout.Label(makerStatus, theme.MeshDetail);
            GUILayout.BeginHorizontal();
            bool available = GUI.enabled;
            GUI.enabled = available && idle && makerImage != null && !makerFraming && !makerRebuild && !string.IsNullOrEmpty(makerName.Trim());
            bool use = GUILayout.Button(new GUIContent("Use brush", "Switch to Paint with this brush. Painting is freed from the source color selection. Nothing is saved to disk."), GUI.enabled ? theme.PendingWrappedButton : theme.WrappedButton);
            bool save = GUILayout.Button(new GUIContent("Save brush", "Save a PNG copy in the painting brushes folder for future sessions. Existing files are kept."));
            GUI.enabled = available;
            bool cancel = GUILayout.Button(new GUIContent("Close", "Close the brush maker and keep your current brush, selection and layers."));
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            try
            {
                if (save) makerStatus = "Saved brush to " + SaveMotifBrush(makerImage, makerName.Trim());
                else if (use) { UseMotifBrush(makerImage, makerName.Trim()); CloseBrushMaker(); GUIUtility.keyboardControl = 0; }
                else if (cancel) CloseBrushMaker();
            }
            catch (Exception e) { makerStatus = e.Message; }
        }

        private void HandleMakerFrame(Rect viewport, Rect image, Event e, int control)
        {
            if (!makerFraming || e.type == EventType.Layout || e.type == EventType.Used) return;
            if (scrollToMakerFrame && e.type == EventType.Repaint) { GUI.ScrollTo(viewport); scrollToMakerFrame = false; }
            if (CancelKey.Pressed(e)) // By Claude (0.43.68): Backspace, not Escape
            { EndMakerFrame(); scrollToMaker = true; e.Use(); return; }
            if (GUI.enabled && GUIUtility.hotControl == 0 && e.type == EventType.MouseDown && e.button == 0 &&
                viewport.Contains(e.mousePosition) && image.Contains(e.mousePosition))
            {
                makerStart = makerEnd = InspectionUv(e.mousePosition, image);
                GUIUtility.hotControl = makerControl = control; e.Use(); return;
            }
            if (makerControl == 0 || GUIUtility.hotControl != makerControl) return;
            if (e.type != EventType.MouseDrag && e.rawType != EventType.MouseUp) return;
            Vector2 point = e.mousePosition;
            point.x = Mathf.Clamp(point.x, viewport.xMin, viewport.xMax); point.y = Mathf.Clamp(point.y, viewport.yMin, viewport.yMax);
            Vector2 uv = InspectionUv(point, image); makerEnd = new Vector2(Mathf.Clamp01(uv.x), Mathf.Clamp01(uv.y));
            if (e.rawType == EventType.MouseUp && e.button == 0)
            {
                GUIUtility.hotControl = makerControl = 0;
                if (Mathf.Abs(makerEnd.x - makerStart.x) * image.width >= 2 && Mathf.Abs(makerEnd.y - makerStart.y) * image.height >= 2)
                {
                    makerLow = Vector2.Min(makerStart, makerEnd); makerHigh = Vector2.Max(makerStart, makerEnd);
                    makerFrameSet = makerRebuild = scrollToMaker = true; EndMakerFrame();
                }
            }
            e.Use();
        }

        private void DrawMakerFrame(Rect local)
        {
            if (makerDocument != document || makerDocument == null || (!makerFrameSet && makerControl == 0)) return;
            Vector2 low = makerControl == 0 ? makerLow : Vector2.Min(makerStart, makerEnd);
            Vector2 high = makerControl == 0 ? makerHigh : Vector2.Max(makerStart, makerEnd);
            Rect box = Rect.MinMaxRect(local.x + low.x * local.width, local.y + (1 - high.y) * local.height,
                local.x + high.x * local.width, local.y + (1 - low.y) * local.height);
            Color before = GUI.color;
            GUI.color = new Color(1f, .7f, .27f, 1f);
            GUI.DrawTexture(new Rect(box.x, box.y, box.width, 2), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(box.x, box.yMax - 2, box.width, 2), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(box.x, box.y, 2, box.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(box.xMax - 2, box.y, 2, box.height), Texture2D.whiteTexture);
            GUI.color = before;
        }
    }
}
