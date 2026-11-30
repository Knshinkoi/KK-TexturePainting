using System;
using System.IO;
using System.Threading;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.68): "Normal map as brush". A normal-map image (any common
    // format) or a grayscale height image becomes a relief brush: the normals are
    // turned into a height image once, saved in the brush folder, and painted with the
    // existing Raise/Recess "Use image shading" relief (CPU and GPU, single and multi-mesh,
    // 2D view). Existing detail under the brush is kept: relief adds to it.
    // By Claude (0.43.69): the overall lean of a texture is removed first, and all-over
    // textures (fabric, knit) become up-and-down relief brushes that tile seamlessly.
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class NormalBrushImport
        {
            internal string Path, Name;
            internal byte[] Rgba, Sample;
            internal int SampleWidth, SampleHeight;
            internal int Width, Height;
            internal NormalImageInfo Info;
            internal TexturePaintDocument LayerTarget;
            internal Color32[] LayerPixels;
            internal bool FlipGreen, AllOver;
            internal Texture2D Lit, Relief;
            internal bool PreviewFlip, PreviewAllOver;
            // Conversion on a worker thread.
            internal Thread Worker;
            internal volatile bool Done, Cancel;
            internal byte[] Result;
            internal bool Recessed, Signed;
            internal float Dropped, Peak;
            internal Exception Error;
        }

        private NormalBrushImport normalBrushImport;
        private const int NormalBrushMaximumSize = 1024;
        private const int NormalBrushPreviewSize = 112;

        private void BeginNormalBrushImport()
        {
            string path = TexturePaintFileDialog.Choose(false, PluginOutputPaths.PaintingBrushes, "", "PNG images\0*.png\0\0", "png");
            if (string.IsNullOrEmpty(path)) return;
            BeginNormalImageImport(path, null);
        }

        private void BeginNormalImageImport(string path, TexturePaintDocument layerTarget)
        {
            bool forLayer = layerTarget != null;
            int width, height;
            byte[] png;
            if (forLayer) png = ReadPlacementImage(path, true, out width, out height);
            else
            {
                if (new FileInfo(path).Length > 64L * 1024 * 1024) throw new InvalidOperationException("Choose a PNG smaller than 64 MB.");
                png = File.ReadAllBytes(path);
                using (var stream = new MemoryStream(png, false)) PlacementImageHeader.ReadDimensions(stream, out width, out height);
            }
            byte[] rgba;
            var loaded = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            try
            {
                loaded.hideFlags = HideFlags.HideAndDontSave;
                if (!loaded.LoadImage(png) || loaded.width != width || loaded.height != height)
                    throw new InvalidOperationException("This normal image could not be read.");
                Color32[] raw = loaded.GetPixels32();
                rgba = new byte[checked(raw.Length * 4)];
                for (int i = 0; i < raw.Length; i++) { rgba[i * 4] = raw[i].r; rgba[i * 4 + 1] = raw[i].g; rgba[i * 4 + 2] = raw[i].b; rgba[i * 4 + 3] = raw[i].a; }
            }
            finally { UnityEngine.Object.Destroy(loaded); }
            int detectW = width, detectH = height;
            byte[] sample = NormalImageImport.Shrink(rgba, ref detectW, ref detectH, NormalBrushMaximumSize);
            var info = NormalImageImport.Detect(sample, detectW, detectH);
            if (info.Format == NormalImageFormat.Unknown) throw new InvalidOperationException(info.Description);
            if (!forLayer) { rgba = sample; width = detectW; height = detectH; }
            CancelNormalBrushImport();
            var import = new NormalBrushImport { Path = path, Name = System.IO.Path.GetFileNameWithoutExtension(path), Rgba = rgba, Width = width, Height = height, Info = info, FlipGreen = info.FlipGreen, LayerTarget = layerTarget };
            // Design or all-over texture, judged on a small copy.
            int sw = detectW, sh = detectH;
            byte[] small = NormalImageImport.Shrink(sample, ref sw, ref sh, 256);
            import.Sample = small; import.SampleWidth = sw; import.SampleHeight = sh;
            float[] gx, gy, cover;
            ImportSlopes(import, small, sw, sh, out gx, out gy, out cover);
            import.AllOver = NormalImageImport.IsAllOver(gx, gy, sw, sh);
            normalBrushImport = import;
            UpdateNormalBrushPreview();
        }

        // Slopes of the image as chosen (grayscale height: from its brightness), lean removed.
        private static void ImportSlopes(NormalBrushImport import, byte[] rgba, int w, int h, out float[] gx, out float[] gy, out float[] cover)
        {
            if (import.Info.Format == NormalImageFormat.Height)
            {
                int n = w * h; gx = new float[n]; gy = new float[n]; cover = new float[n];
                var gray = new float[n];
                for (int i = 0; i < n; i++) { gray[i] = (rgba[i * 4] * .2126f + rgba[i * 4 + 1] * .7152f + rgba[i * 4 + 2] * .0722f) / 255f; cover[i] = rgba[i * 4 + 3] / 255f; }
                for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
                {
                    int p = y * w + x;
                    gx[p] = (gray[y * w + Math.Min(w - 1, x + 1)] - gray[y * w + Math.Max(0, x - 1)]) * .5f * 32f;
                    gy[p] = (gray[Math.Min(h - 1, y + 1) * w + x] - gray[Math.Max(0, y - 1) * w + x]) * .5f * 32f;
                }
                return;
            }
            NormalImageImport.Slopes(rgba, w, h, import.Info.Format, import.FlipGreen, import.Info.GreenEncoded, out gx, out gy, out cover);
            NormalImageImport.RemoveTilt(gx, gy, import.Info.Format == NormalImageFormat.UnityAG ? null : cover);
        }

        // The relief values (0..1) the brush will hold, at this size.
        private static NormalImageImport.HeightResult ImportRelief(NormalBrushImport import, byte[] rgba, int w, int h, float pixelScale, Func<bool> cancelled, out float[] cover)
        {
            float[] gx, gy;
            ImportSlopes(import, rgba, w, h, out gx, out gy, out cover);
            if (import.Info.Format == NormalImageFormat.Height)
            {
                // A height image is already a height: brightness, around its average when all-over.
                var gray = new float[w * h];
                for (int i = 0; i < gray.Length; i++) gray[i] = (rgba[i * 4] * .2126f + rgba[i * 4 + 1] * .7152f + rgba[i * 4 + 2] * .0722f) / 255f;
                if (import.AllOver) return NormalImageImport.NormalizeSigned(gray);
                return new NormalImageImport.HeightResult { Height = gray, Peak = 4f };
            }
            if (pixelScale != 1f) for (int i = 0; i < gx.Length; i++) { gx[i] *= pixelScale; gy[i] *= pixelScale; }
            float[] raw = NormalImageImport.Integrate(gx, gy, w, h, cancelled, import.AllOver);
            var result = import.AllOver ? NormalImageImport.NormalizeSigned(raw) : NormalImageImport.Normalize(raw, w, h);
            result.Peak /= pixelScale;
            if (import.Info.Format == NormalImageFormat.UnityAG) cover = null;
            return result;
        }

        private void CancelNormalBrushImport()
        {
            var import = normalBrushImport; normalBrushImport = null;
            if (import == null) return;
            import.Cancel = true;
            if (import.Lit) UnityEngine.Object.Destroy(import.Lit);
            if (import.Relief) UnityEngine.Object.Destroy(import.Relief);
        }

        // Small pictures: the normals lit from the top left, and the brush they become.
        private void UpdateNormalBrushPreview()
        {
            var import = normalBrushImport;
            if (import == null || (import.Lit && import.PreviewFlip == import.FlipGreen && import.PreviewAllOver == import.AllOver)) return;
            int w = import.SampleWidth, h = import.SampleHeight;
            byte[] small = NormalImageImport.Shrink(import.Sample, ref w, ref h, NormalBrushPreviewSize);
            if (import.LayerTarget != null)
            {
                var pixels = NormalLayerImage.Decode(small, w, h, import.Info, import.FlipGreen, import.AllOver, null);
                for (int i = 0; i < pixels.Length; i++)
                {
                    float x = pixels[i].r / 127.5f - 1f, y = pixels[i].g / 127.5f - 1f;
                    float z = (float)Math.Sqrt(Math.Max(.0001f, 1f - x * x - y * y));
                    byte shade = NormalImageImport.Shade(-x / z, -y / z);
                    pixels[i] = new Color32(shade, shade, shade, pixels[i].a);
                }
                if (import.Lit) UnityEngine.Object.Destroy(import.Lit);
                import.Lit = PreviewTexture(w, h, pixels);
                import.PreviewFlip = import.FlipGreen; import.PreviewAllOver = import.AllOver;
                return;
            }
            float scale = (float)import.Width / w;
            float[] cover;
            float[] relief = ImportRelief(import, small, w, h, scale, null, out cover).Height;
            float[] gx, gy, ignored;
            ImportSlopes(import, small, w, h, out gx, out gy, out ignored);
            var lit = new Color32[w * h]; var bump = new Color32[w * h];
            for (int i = 0; i < lit.Length; i++)
            {
                byte shade = NormalImageImport.Shade(gx[i] * 2f, gy[i] * 2f);
                byte a = (byte)Mathf.RoundToInt(Mathf.Clamp01(cover == null ? 1f : cover[i]) * 255);
                lit[i] = new Color32(shade, shade, shade, a);
                byte v = (byte)Mathf.RoundToInt(Mathf.Clamp01(relief[i]) * 255);
                bump[i] = new Color32(v, v, v, a);
            }
            if (import.Lit) UnityEngine.Object.Destroy(import.Lit);
            if (import.Relief) UnityEngine.Object.Destroy(import.Relief);
            import.Lit = PreviewTexture(w, h, lit);
            import.Relief = PreviewTexture(w, h, bump);
            import.PreviewFlip = import.FlipGreen; import.PreviewAllOver = import.AllOver;
        }

        private static Texture2D PreviewTexture(int w, int h, Color32[] pixels)
        {
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
            t.hideFlags = HideFlags.HideAndDontSave; t.filterMode = FilterMode.Bilinear; t.wrapMode = TextureWrapMode.Clamp;
            t.SetPixels32(pixels); t.Apply(false, false);
            return t;
        }

        // The full conversion, on a worker thread (pure math).
        private void StartNormalBrushConversion()
        {
            var import = normalBrushImport;
            if (import == null || import.Worker != null) return;
            import.Done = false; import.Error = null;
            import.Worker = new Thread(delegate()
            {
                try
                {
                    float[] cover;
                    if (import.LayerTarget != null)
                    {
                        import.LayerPixels = NormalLayerImage.Decode(import.Rgba, import.Width, import.Height, import.Info,
                            import.FlipGreen, import.AllOver, delegate { return import.Cancel; });
                        return;
                    }
                    var result = ImportRelief(import, import.Rgba, import.Width, import.Height, 1f, delegate { return import.Cancel; }, out cover);
                    import.Recessed = result.Recessed; import.Dropped = result.Dropped; import.Signed = result.Signed; import.Peak = result.Peak;
                    import.Result = NormalImageImport.HeightBrush(result.Height, cover, import.Width * import.Height);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { import.Error = ex; }
                finally { import.Done = true; }
            });
            import.Worker.IsBackground = true;
            import.Worker.Start();
        }

        // Called while the import panel is shown: save and equip once the conversion is done.
        private void FinishNormalBrushConversion()
        {
            var import = normalBrushImport;
            if (import == null || import.Worker == null || !import.Done) return;
            normalBrushImport = null;
            try
            {
                if (import.Error != null) throw new InvalidOperationException("The normal map could not be converted: " + import.Error.Message);
                if (import.LayerTarget != null)
                {
                    if (import.LayerPixels != null && document == import.LayerTarget && CanImportImage && IsNormalTarget)
                        BeginNormalLayerPlacement(import);
                    return;
                }
                if (import.Result == null) return;
                string path = WriteBrushImage(import.Width, import.Height, import.Result, true, import.Name + " (relief)", ReliefBrushSuffix(import.Signed, import.Peak));
                RefreshBrushFiles();
                LoadBrushShape(path);
                brushAspect = 1f; tool = 0;
                normalImageShading = true;
                normalAction = import.Recessed ? 1 : 0;
                ConfigureNormalDocument();
                string note = import.Signed ? " It is an all-over texture: it raises and sinks detail around the surface. For a whole area, try Relief pattern fill below." :
                    import.Recessed ? " The design is pushed in, so Recess is selected." : "";
                if (!import.Signed && import.Dropped > .15f) note += " About " + Mathf.RoundToInt(import.Dropped * 100) + "% of the relief went the opposite way and was left out.";
                Message("Relief brush ready: " + BrushFileLabel(path) + ". Raise/Recess and Relief strength control it." + note);
            }
            finally
            {
                if (import.Lit) UnityEngine.Object.Destroy(import.Lit);
                if (import.Relief) UnityEngine.Object.Destroy(import.Relief);
            }
        }

        private void DrawNormalBrushImportButton()
        {
            bool before = GUI.enabled;
            GUI.enabled = before && normalBrushImport == null && !Busy && !gesture;
            if (GUILayout.Button(new GUIContent("Normal map as brush…", "Choose a normal-map PNG (blue-purple, DirectX, Unity/Koikatsu red-looking, or two-channel) or a grayscale height image. It becomes a relief brush: paint it with Raise or Recess, and Relief strength sets how deep. The detail already on the texture is kept. All-over textures (fabric, knit) also work with Relief pattern fill.")))
                Attempt(BeginNormalBrushImport);
            GUI.enabled = before;
        }

        private void DrawNormalBrushImport(UiTheme theme, bool forLayer = false)
        {
            var import = normalBrushImport;
            if (import == null || (import.LayerTarget != null) != forLayer) return;
            if (!forLayer) FinishNormalBrushConversion();
            import = normalBrushImport;
            if (import == null) return;
            GUILayout.BeginVertical(theme.OptionPanel);
            GUILayout.Label(new GUIContent((forLayer ? "Normal map as layer · " : "Normal map as brush · ") + import.Name + "  (" + import.Width + " × " + import.Height + ")", import.Path), theme.Heading);
            GUILayout.Label(import.Info.Description, theme.MeshDetail);
            bool converting = import.Worker != null;
            bool before = GUI.enabled; GUI.enabled = before && !converting;
            if (import.Info.Format != NormalImageFormat.Height)
            {
                int pick = GUILayout.Toolbar(import.FlipGreen ? 1 : 0, new[] {
                    new GUIContent("Green up (OpenGL / Unity)", "The usual direction for Unity, Koikatsu, Blender and most downloads."),
                    new GUIContent("Green down (DirectX)", "For maps made for DirectX (Substance \"DirectX\", Unreal). Choose this if raised details look pushed in.") });
                import.FlipGreen = pick == 1;
                GUILayout.Label(import.Info.Certain
                    ? (import.Info.FlipGreen ? "Detected: green down (DirectX)." : "Detected: green up (OpenGL / Unity).")
                    : "Green direction could not be told for sure: check the lit preview. Raised details should be bright on their top-left edges.", theme.MeshDetail);
            }
            // By Claude (0.43.69)
            int kind = GUILayout.Toolbar(import.AllOver ? 1 : 0, new[] {
                new GUIContent("Single design", forLayer ? "Place one design. Flat normal pixels let the underlying map show through." : "One shape on a flat background (a teardrop, a stitch, a logo). It is raised (or pushed in) from the surface."),
                new GUIContent("All-over texture", forLayer ? "Use the whole map, including flat areas. Height images join across opposite edges. Tiling can be changed while placing." : "A texture with detail everywhere (fabric, knit, leather). Its detail goes up and down around the surface, and it repeats without seams in Relief pattern fill.") });
            import.AllOver = kind == 1;
            GUI.enabled = before;
            UpdateNormalBrushPreview();
            GUILayout.BeginHorizontal();
            DrawNormalBrushPreview(theme, import.Lit, "Lit from the top left");
            if (!forLayer) DrawNormalBrushPreview(theme, import.Relief, import.AllOver ? "Brush (gray is level)" : "Brush (white is high)");
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            bool ready = GUI.enabled && !converting && !Busy && !gesture;
            bool was = GUI.enabled; GUI.enabled = ready;
            if (GUILayout.Button(new GUIContent(forLayer ? (converting ? "Preparing image…" : "Continue to placement") : (converting ? "Making the brush…" : "Make brush"), forLayer ? "Position, resize or rotate the image in the 2D view, then place it on a new normal layer." : "Convert the image into a relief brush, save it in the brush folder and equip it with Use image shading."), ready ? theme.PendingWrappedButton : theme.WrappedButton))
                StartNormalBrushConversion();
            GUI.enabled = was;
            if (GUILayout.Button(new GUIContent("Cancel", forLayer ? "Close without adding a normal layer." : "Close without making a brush.")))
                CancelNormalBrushImport();
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
        }

        private void DrawNormalBrushPreview(UiTheme theme, Texture2D picture, string caption)
        {
            GUILayout.BeginVertical(GUILayout.Width(NormalBrushPreviewSize + 8));
            Rect r = GUILayoutUtility.GetRect(NormalBrushPreviewSize, NormalBrushPreviewSize, GUILayout.Width(NormalBrushPreviewSize), GUILayout.Height(NormalBrushPreviewSize));
            if (Event.current.type == EventType.Repaint)
            {
                GUI.DrawTexture(r, Texture2D.blackTexture, ScaleMode.StretchToFill);
                if (picture) GUI.DrawTexture(r, picture, ScaleMode.ScaleToFit, true);
            }
            UnityEngine.GUILayout.Label(caption, theme.MeshDetail);
            GUILayout.EndVertical();
        }
    }
}
