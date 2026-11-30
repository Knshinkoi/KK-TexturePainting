using System;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.75): "Capture brush from selection" (replaces Capture brush). One
    // click copies exactly the selected pixels of the texture as it looks now, at full
    // resolution (no resampling below 2048 px), with their exact colors. A compact panel
    // shows the result and offers Original colors / Black and white, Use brush, Edit
    // brush, Save brush and Close.
    internal static class SelectionCapture
    {
        internal const int MaximumSide = 2048;

        // The selected pixels (mask > 0) of a w x h RGBA image, bottom row first, cropped to
        // their bounds with a 1-pixel transparent margin. Colors are copied unchanged; alpha
        // is the selection times the texture's own alpha when useTextureAlpha. Larger than
        // 2048 px: halved (premultiplied) until it fits.
        internal static byte[] Capture(byte[] rgba, int width, int height, byte[] mask, bool useTextureAlpha, out int outWidth, out int outHeight)
        {
            outWidth = outHeight = 0;
            if (rgba == null || mask == null || rgba.Length != width * height * 4 || mask.Length != width * height) throw new ArgumentException("There is no selection to capture.");
            int left = width, right = -1, bottom = height, top = -1;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int p = y * width + x;
                    if (mask[p] == 0 || (useTextureAlpha && rgba[p * 4 + 3] == 0)) continue;
                    if (x < left) left = x; if (x > right) right = x;
                    if (y < bottom) bottom = y; if (y > top) top = y;
                }
            if (right < 0) throw new InvalidOperationException("The selection has no visible pixels to capture.");
            int x0 = left - 1, y0 = bottom - 1, w = right - left + 3, h = top - bottom + 3;
            var full = new float[w * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int sx = x0 + x, sy = y0 + y;
                    if (sx < 0 || sy < 0 || sx >= width || sy >= height) continue;
                    int p = sy * width + sx, to = (y * w + x) * 4;
                    float a = mask[p] / 255f * (useTextureAlpha ? rgba[p * 4 + 3] / 255f : 1f);
                    if (a <= 0) continue;
                    full[to] = rgba[p * 4] * a; full[to + 1] = rgba[p * 4 + 1] * a; full[to + 2] = rgba[p * 4 + 2] * a; full[to + 3] = a;
                }
            while (w > MaximumSide || h > MaximumSide)
            {
                int nw = Math.Max(1, (w + 1) / 2), nh = Math.Max(1, (h + 1) / 2);
                var next = new float[nw * nh * 4];
                for (int y = 0; y < nh; y++)
                    for (int x = 0; x < nw; x++)
                    {
                        int k = 0;
                        for (int iy = y * 2; iy < Math.Min(h, y * 2 + 2); iy++)
                            for (int ix = x * 2; ix < Math.Min(w, x * 2 + 2); ix++)
                            { k++; for (int c = 0; c < 4; c++) next[(y * nw + x) * 4 + c] += full[(iy * w + ix) * 4 + c]; }
                        for (int c = 0; c < 4; c++) next[(y * nw + x) * 4 + c] /= k;
                    }
                full = next; w = nw; h = nh;
            }
            var result = new byte[w * h * 4];
            for (int i = 0; i < w * h; i++)
            {
                float a = full[i * 4 + 3];
                result[i * 4 + 3] = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(a * 255)));
                if (a > 1e-6f) for (int c = 0; c < 3; c++) result[i * 4 + c] = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(full[i * 4 + c] / a)));
            }
            outWidth = w; outHeight = h;
            return result;
        }

        // Black and white: black paints, alpha is how much (a regular stencil brush).
        internal static byte[] Stencil(byte[] rgba)
        {
            var result = new byte[rgba.Length];
            for (int i = 3; i < rgba.Length; i += 4) result[i] = rgba[i];
            return result;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private byte[] selectionCapture;          // colors as captured
        private int selectionCaptureWidth, selectionCaptureHeight;
        private bool selectionCaptureBlackWhite;
        private string selectionCaptureName = "Captured brush", selectionCaptureStatus = "";
        private Texture2D selectionCapturePreview;
        private TexturePaintDocument selectionCaptureDocument;

        private void CloseSelectionCapture()
        {
            selectionCapture = null; selectionCaptureDocument = null; selectionCaptureStatus = "";
            if (selectionCapturePreview) UnityEngine.Object.Destroy(selectionCapturePreview);
            selectionCapturePreview = null;
        }

        private static bool HasCaptureSelection(TexturePaintDocument doc, TexturePaintSurface mesh)
        {
            return doc != null && !doc.IsNormalMap && (doc.ColorSelectionCount > 0 ||
                (mesh != null && mesh.SelectedFaces.Count > 0));
        }

        // Several meshes can share one document. Only independent texture layouts
        // need a choice, and the existing "View in 2D" button makes that choice.
        private TexturePaintDocument CaptureSource(bool across, out bool chooseIn2D, out MultiPaintTarget sourceTarget)
        {
            chooseIn2D = false;
            sourceTarget = null;
            if (!across)
                return HasCaptureSelection(document, surface) ? document : null;
            foreach (var item in multiTargets)
            {
                if (!HasCaptureSelection(item.Document, item.Surface)) continue;
                if (item.Document == document) { sourceTarget = item; chooseIn2D = false; return document; }
                if (sourceTarget == null) sourceTarget = item;
                else if (item.Document != sourceTarget.Document) chooseIn2D = true;
            }
            return chooseIn2D || sourceTarget == null ? null : sourceTarget.Document;
        }

        private bool HasViewedEffectSelection()
        {
            if (document==null) return false;
            if (document.ColorSelectionCount>0 || (surface!=null && surface.SelectedFaces.Count>0)) return true;
            if (MultiMeshPainting)
                foreach (var item in multiTargets)
                    if (item.Document==document && item.Surface!=null && item.Surface.SelectedFaces.Count>0) return true;
            return false;
        }

        private byte[] CaptureMask(TexturePaintDocument source, bool across)
        {
            byte[] faces = null;
            if (source==document && surface!=null && surface.SelectedFaces.Count>0)
                faces=surface.SelectedFacesMask(source.Width,source.Height);
            if (across)
            {
                foreach (var item in multiTargets)
                    if (item.Document == source && item.Surface != null && (source!=document || item.Surface!=surface) && item.Surface.SelectedFaces.Count > 0)
                        faces = item.Surface.SelectedFacesMask(source.Width, source.Height, faces);
            }
            byte[] pixels = source.ColorSelectionCount>0 ? source.ColorSelectionMask : null;
            if (faces == null) return pixels;
            if (pixels != null)
                for (int i = 0; i < faces.Length; i++) if (faces[i] != 0) faces[i] = pixels[i];
            return faces;
        }

        private void CaptureSelection(TexturePaintDocument source)
        {
            if (Busy || gesture) throw new InvalidOperationException("Let the current paint operation finish first.");
            // Pending preview uploads may already own the dirty-tile list. Read
            // the actual layer stack without stealing tiles from either preview.
            source.RecomposeRegion(0, 0, source.Width, source.Height);
            byte[] mask = CaptureMask(source, PaintAcrossCheckedMeshes);
            if (mask == null) throw new InvalidOperationException("Select something first with Select area.");
            int w, h;
            byte[] captured = SelectionCapture.Capture(source.Composite, source.Width, source.Height, mask, (PaintAcrossCheckedMeshes ? multiMode : mode) == 0, out w, out h);
            CloseSelectionCapture();
            selectionCapture = captured; selectionCaptureWidth = w; selectionCaptureHeight = h; selectionCaptureDocument = source;
            selectionCaptureBlackWhite = false;
            var pixels = new Color32[w * h];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32(captured[i * 4], captured[i * 4 + 1], captured[i * 4 + 2], captured[i * 4 + 3]);
            selectionCapturePreview = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            selectionCapturePreview.hideFlags = HideFlags.HideAndDontSave; selectionCapturePreview.filterMode = FilterMode.Bilinear; selectionCapturePreview.wrapMode = TextureWrapMode.Clamp;
            selectionCapturePreview.SetPixels32(pixels); selectionCapturePreview.Apply(false, false);
        }

        private byte[] SelectionCaptureImage { get { return selectionCaptureBlackWhite ? SelectionCapture.Stencil(selectionCapture) : selectionCapture; } }

        // Under the Select area options (single mesh, color textures, main window).
        private void DrawSelectionCapture(UiTheme theme)
        {
            if (IsNormalTarget || (!PaintAcrossCheckedMeshes && (document == null || surface == null))) { if (selectionCapture != null) CloseSelectionCapture(); return; }
            bool chooseIn2D;
            MultiPaintTarget sourceTarget;
            var source = CaptureSource(PaintAcrossCheckedMeshes, out chooseIn2D, out sourceTarget);
            if (selectionCapture != null && selectionCaptureDocument != source) CloseSelectionCapture();
            bool before = GUI.enabled;
            bool any = source != null;
            if (chooseIn2D) GUILayout.Label("Several textures have selections. Use View in 2D on the one to capture.", theme.MeshDetail);
            else if (sourceTarget != null && sourceTarget.Renderer)
                GUILayout.Label("Brush source: " + sourceTarget.Renderer.name + " · " + source.Property, theme.MeshDetail);
            GUI.enabled = before && any && !Busy && !gesture;
            if (GUILayout.Button(new GUIContent(selectionCapture == null ? "Capture brush from selection" : "Capture again",
                any ? "Copy exactly the selected pixels of this texture, with their colors, into a new brush. Select a decal by color first; Ctrl-click adds more colors." : "Select something first (Select by color works best for decals).")))
                Attempt(delegate { CaptureSelection(source); });
            GUI.enabled = before;
            if (selectionCapture == null) return;
            GUILayout.BeginVertical(theme.OptionPanel);
            GUILayout.BeginHorizontal();
            Rect area = GUILayoutUtility.GetRect(150, 150, GUILayout.Width(150), GUILayout.Height(150));
            if (Event.current.type == EventType.Repaint)
            {
                Color old = GUI.color;
                for (int y = 0; y < 6; y++) for (int x = 0; x < 6; x++)
                {
                    float tint = (x + y) % 2 == 0 ? .45f : .65f; GUI.color = new Color(tint, tint, tint, 1);
                    GUI.DrawTexture(new Rect(area.x + x * 25, area.y + y * 25, 25, 25), Texture2D.whiteTexture);
                }
                GUI.color = selectionCaptureBlackWhite ? new Color(0, 0, 0, 1) : Color.white;
                if (selectionCapturePreview) GUI.DrawTexture(area, selectionCapturePreview, ScaleMode.ScaleToFit, true);
                GUI.color = old;
            }
            GUILayout.BeginVertical();
            GUILayout.Label(selectionCaptureWidth + " × " + selectionCaptureHeight + " px", theme.MeshDetail);
            int look = GUILayout.Toolbar(selectionCaptureBlackWhite ? 1 : 0, new[] {
                new GUIContent("Original colors", "The brush paints the decal's own colors, as captured."),
                new GUIContent("Black and white", "A regular brush: it paints its shape with your paint color.") });
            selectionCaptureBlackWhite = look == 1;
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Name", "The name shown in the brush list and used for the saved file."), GUILayout.ExpandWidth(false));
            selectionCaptureName = GUILayout.TextField(selectionCaptureName ?? "", 80);
            GUILayout.EndHorizontal();
            bool ready = before && !Busy && !gesture && !string.IsNullOrEmpty((selectionCaptureName ?? "").Trim());
            GUI.enabled = ready;
            GUILayout.BeginHorizontal();
            bool use = GUILayout.Button(new GUIContent("Use brush", "Paint with it now (switches to Paint). For a decal that matches the original, keep Stroke opacity and Flow at 100%."), ready ? theme.PendingWrappedButton : theme.WrappedButton);
            bool edit = GUILayout.Button(new GUIContent("Edit brush", "Open it in the brush editor to clean it up (Shift + wheel changes the draw and erase size). Save there to keep it."));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            bool save = GUILayout.Button(new GUIContent("Save brush", "Save it in the brushes folder so it stays in your brush list."));
            GUI.enabled = before;
            bool close = GUILayout.Button(new GUIContent("Close", "Close this panel. Your brush, selection and layers stay as they are."));
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(selectionCaptureStatus)) GUILayout.Label(selectionCaptureStatus, theme.MeshDetail);
            GUILayout.EndVertical();
            try
            {
                if (use || edit || save)
                {
                    bool colors = !selectionCaptureBlackWhite;
                    byte[] image = SelectionCaptureImage;
                    string name = selectionCaptureName.Trim();
                    if (save)
                    {
                        string path = WriteBrushImage(selectionCaptureWidth, selectionCaptureHeight, image, colors, name, null);
                        RefreshBrushFiles();
                        selectionCaptureStatus = "Saved: " + BrushFileLabel(path) + " (in the brushes folder).";
                    }
                    else
                    {
                        UseCapturedBrush(new TextureBrushShape(selectionCaptureWidth, selectionCaptureHeight, (byte[])image.Clone(), colors), name);
                        if (edit) { OpenBrushEditor(); Message("Captured brush opened in the brush editor. Clean it up there and Save to keep it."); }
                        CloseSelectionCapture();
                    }
                }
                else if (close) CloseSelectionCapture();
            }
            catch (Exception ex) { selectionCaptureStatus = ex.Message; }
        }

        private void UseCapturedBrush(TextureBrushShape shape, string name)
        {
            if (Busy || gesture) throw new InvalidOperationException("Finish the current paint operation first.");
            string label = MotifName(name);
            InstallBrushShape(shape, label);
            sessionMotif = shape; sessionMotifName = label; sessionMotifSaved = false;
            // Straight and unstretched, so it matches the original decal.
            brushAspect = 1f; brushRotation = 0f; brushList = false; tool = 0;
            Message("Brush ready: " + label + "." + (document != null && document.HasColorRestriction ? " Your selection still limits painting: untick Paint only inside the selected area to paint anywhere." : ""));
        }
    }

    internal sealed partial class TexturePaintSurface
    {
        // The selected faces as a pixel mask (255 inside) of a w x h texture.
        internal byte[] SelectedFacesMask(int width, int height, byte[] existing = null)
        {
            var mask = existing ?? new byte[width * height];
            if (Triangles == null || UV == null) return mask;
            for (int face = 0; face < Triangles.Length / 3; face++)
            {
                if (!SelectedFaces.Contains(SourceFaces == null ? face : SourceFaces[face])) continue;
                int t = face * 3;
                Vector2 a = Transform(UV[Triangles[t]]), b = Transform(UV[Triangles[t + 1]]), c = Transform(UV[Triangles[t + 2]]);
                float det = Cross(b - a, c - a); if (Mathf.Abs(det) < 1e-12f) continue;
                int x0 = Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)) * width), x1 = Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)) * width);
                int y0 = Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)) * height), y1 = Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y)) * height);
                if (((long)x1 - x0 + 1) * ((long)y1 - y0 + 1) > 32000000) continue;
                for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
                {
                    if (!Repeat && (x < 0 || y < 0 || x >= width || y >= height)) continue;
                    Vector2 p = new Vector2((x + .5f) / width, (y + .5f) / height);
                    float v = Cross(p - a, c - a) / det, w = Cross(b - a, p - a) / det;
                    if (v < 0 || w < 0 || v + w > 1) continue;
                    mask[Mod(y, height) * width + Mod(x, width)] = 255;
                }
            }
            return mask;
        }
    }
}
