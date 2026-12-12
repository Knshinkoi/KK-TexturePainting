using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.66): Guide texture "Under layers". The guide sits on the original
    // texture and under the painted layers: it shows only where the original is still
    // visible, by Guide strength, and the paint stays on top of it.
    //
    // For each edited texture a small "where the original still shows" map is made from
    // its layers (1 = nothing painted, 0 = fully painted over; the Original texture layer
    // counts as the original). The guide is copied into an image with that map as its
    // transparency and drawn over the texture at Guide strength. Where the original shows
    // fully or not at all this is exact; on soft paint edges it is a close match.
    internal sealed partial class TexturePaintingPanel
    {
        private bool guideUnderLayers;

        // By Claude (0.50.130): a new project starts with Show guide on 3D on and the guide placed Under layers
        // (user request). They take effect when Guide texture is turned on. Opening a saved project keeps
        // the current choices.
        private void ApplyNewProjectGuideDefaults()
        {
            guideOnGarment = true;
            guideUnderLayers = true;
        }
        private long guideBuildCount; // counts rebuilds of the 2D guide image (it is refilled in place)

        private sealed class UnderLayersGuide
        {
            internal Texture2D Mask;        // Alpha8: square root of "original still shows"
            internal byte[] MaskBytes;
            // Red-channel masks for the sprite shader's separate alpha input.
            internal Texture2D PaintCoverage, GuideVisibility;
            internal long PaintSignature, VisibilitySignature;
            internal RenderTexture Image;   // guide colors, transparency = the map
            internal long Signature;        // the layers the map was made from
            internal long ImageSignature;
            internal Texture Guide, ImageMask;
            internal Rect Coords;
            internal long GuideStamp;       // the guide's content version
            internal float BuiltAt;
            internal float UsedAt;
        }

        private readonly Dictionary<TexturePaintDocument, UnderLayersGuide> underLayersGuides = new Dictionary<TexturePaintDocument, UnderLayersGuide>();
        private readonly List<TexturePaintDocument> underLayersStale = new List<TexturePaintDocument>();
        private readonly HashSet<int> underLayersTiles = new HashSet<int>();
        private byte[] guidePaintCoverageBytes;

        // Everything about the layers that changes the map.
        private static long UnderLayersSignature(TexturePaintDocument doc)
        {
            unchecked
            {
                long h = doc.GpuRevision * 31 + doc.Layers.Count;
                foreach (var layer in doc.Layers)
                    h = h * 31 + (layer.Visible ? 1 : 0) + (layer.IsOriginal ? 2 : 0) + (long)(layer.Opacity * 1000) * 4 + layer.Tiles.Count * 8191L + (layer == doc.TransformHidden ? 3 : 0);
                return h;
            }
        }

        // The "original still shows" map at width x height (rows from the bottom, like the
        // texture), stored as its square root (see ComposeUnderLayersGuide).
        internal static void BuildOriginalVisibility(TexturePaintDocument doc, int width, int height, byte[] mask, HashSet<int> tiles)
        {
            for (int i = 0; i < mask.Length; i++) mask[i] = 255;
            tiles.Clear();
            foreach (var layer in doc.Layers)
            {
                if (!layer.Visible || layer.IsOriginal || layer.IsMask || layer == doc.TransformHidden || layer.Opacity <= 0) continue; // By Claude (0.50.109): masks are not paint
                foreach (int key in layer.Tiles.Keys) tiles.Add(key);
            }
            bool masked = doc.HasMasksOrClips;
            var entries = masked ? new TexturePaintDocument.ComposeEntry[TexturePaintDocument.MaxLayers] : null;
            var weights = masked ? new float[TexturePaintDocument.MaxLayers * 4] : null;
            int size = TexturePaintDocument.TileSize;
            foreach (int key in tiles)
            {
                int x0, y0, x1, y1; doc.GetTileBounds(key, out x0, out y0, out x1, out y1);
                // Map pixels whose nearest texture pixel lies in this tile.
                int mx0 = (int)(((long)x0 * width + doc.Width - 1) / doc.Width), mx1 = (int)(((long)x1 * width + doc.Width - 1) / doc.Width);
                int my0 = (int)(((long)y0 * height + doc.Height - 1) / doc.Height), my1 = (int)(((long)y1 * height + doc.Height - 1) / doc.Height);
                int gathered = masked ? TexturePaintDocument.GatherCompose(doc.Layers, key, delegate(TexturePaintLayer l, int k, out byte[] t) { return l.Tiles.TryGetValue(k, out t); }, entries, true, doc.TransformHidden) : 0;
                for (int my = my0; my < Math.Min(height, my1); my++)
                {
                    int sy = (int)((long)my * doc.Height / height);
                    for (int mx = mx0; mx < Math.Min(width, mx1); mx++)
                    {
                        int sx = (int)((long)mx * doc.Width / width);
                        int local = ((sy % size) * size + sx % size) * 8;
                        float shows = 1f;
                        if (masked)
                        {
                            // By Claude (0.50.109): with masks and clipping, each layer covers as much as it shows.
                            TexturePaintDocument.ComposeWeights(entries, gathered, local, weights);
                            for (int e = 0; e < gathered; e++) shows *= 1f - Mathf.Clamp01(Math.Max(weights[e * 4], Math.Max(weights[e * 4 + 1], weights[e * 4 + 2])));
                            mask[my * width + mx] = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Sqrt(Mathf.Clamp01(shows)) * 255f), 0, 255);
                            continue;
                        }
                        foreach (var layer in doc.Layers)
                        {
                            if (!layer.Visible || layer.IsOriginal || layer == doc.TransformHidden || layer.Opacity <= 0) continue;
                            byte[] tile; if (!layer.Tiles.TryGetValue(key, out tile)) continue;
                            int cover = Math.Max(tile[local + 4], Math.Max(tile[local + 5], tile[local + 6]));
                            shows *= 1f - cover / 255f * Mathf.Clamp01(layer.Opacity);
                        }
                        mask[my * width + mx] = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Sqrt(Mathf.Clamp01(shows)) * 255f), 0, 255);
                    }
                }
            }
        }

        private UnderLayersGuide GuideEntry(TexturePaintDocument doc)
        {
            UnderLayersGuide entry;
            if (!underLayersGuides.TryGetValue(doc, out entry)) underLayersGuides.Add(doc, entry = new UnderLayersGuide { Signature = long.MinValue });
            entry.UsedAt = Time.realtimeSinceStartup;
            return entry;
        }

        private UnderLayersGuide OriginalVisibilityFor(TexturePaintDocument doc)
        {
            UnderLayersGuide entry = GuideEntry(doc);
            int width, height; GuideSize(doc.Width, doc.Height, out width, out height);
            bool sized = entry.Mask && entry.Mask.width == width && entry.Mask.height == height;
            long signature = UnderLayersSignature(doc);
            bool layersChanged = !sized || signature != entry.Signature;
            // While paint is arriving, refresh a few times a second at most.
            if (layersChanged && sized && (gesture || Busy || composing) && Time.realtimeSinceStartup - entry.BuiltAt < .2f) layersChanged = false;
            if (layersChanged)
            {
                if (!sized)
                {
                    if (entry.Mask) UnityEngine.Object.Destroy(entry.Mask);
                    entry.Mask = new Texture2D(width, height, TextureFormat.Alpha8, false, true);
                    entry.Mask.name = "CF guide under layers map"; entry.Mask.hideFlags = HideFlags.HideAndDontSave;
                    entry.Mask.filterMode = FilterMode.Bilinear; entry.Mask.wrapMode = TextureWrapMode.Clamp;
                    entry.MaskBytes = new byte[width * height];
                }
                BuildOriginalVisibility(doc, width, height, entry.MaskBytes, underLayersTiles);
                entry.Mask.LoadRawTextureData(entry.MaskBytes);
                entry.Mask.Apply(false, false);
                entry.Signature = signature;
                entry.BuiltAt = entry.UsedAt;
            }
            return entry;
        }

        private void UpdateGpuGuideVisibility(GpuPaintTarget item, TexturePaintGpuNative.StatusInfo state)
        {
            if (!TexturePaintGpuNative.SupportsGuideVisibility) return;
            bool wanted = guideShown && guideUnderLayers && guideStrength > 0f &&
                Time.realtimeSinceStartup - item.LastGuideUse < .5f;
            if (wanted != item.GuideRequested)
            {
                int sequence = TexturePaintGpuNative.SetGuideVisibility(item.Id, wanted);
                if (sequence == -2) return;
                item.GuideSequence = TexturePaintGpuNative.Check(item.Id, sequence);
                item.GuideRequested = wanted;
                if (!wanted && item.GuideMask)
                {
                    UnityEngine.Object.Destroy(item.GuideMask);
                    item.GuideMask = null;
                }
            }
            if (!wanted || state.CompletedSequence < item.GuideSequence) return;
            item.GuideContentSequence = state.CompletedSequence;
            if (item.GuideMask) return;
            IntPtr pointer = TexturePaintGpuNative.GuideVisibilityTexture(item.Id);
            if (pointer == IntPtr.Zero) return;
            item.GuideMask = Texture2D.CreateExternalTexture(item.Document.Width, item.Document.Height,
                TextureFormat.RGBA32, false, true, pointer);
            item.GuideMask.name = "Texture Painting - live guide visibility";
            item.GuideMask.hideFlags = HideFlags.HideAndDontSave;
            item.GuideMask.filterMode = FilterMode.Bilinear;
            item.GuideMask.wrapMode = item.Repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
        }

        private Texture LiveGuideVisibility(TexturePaintDocument doc, out long stamp)
        {
            stamp = 0;
            GpuPaintTarget item;
            if (doc == document) item = gpuMain;
            else if (!multiGpuExtras.TryGetValue(doc, out item)) return null;
            if (item == null || item.Document != doc) return null;
            item.LastGuideUse = Time.realtimeSinceStartup;
            if (!item.Ready || !item.GuideMask || (item.Revision != doc.GpuRevision &&
                !(gpuStroke && (item == gpuMain || multiGpuStrokeTargets.Contains(item))))) return null;
            stamp = item.GuideContentSequence;
            return item.GuideMask;
        }

        // A camera-only guide can use different UVs from the paint. Supply paint
        // coverage separately so the second draw follows the edited coordinates.
        private Texture GuideCoverageFor(TexturePaintDocument doc, Texture edited, bool visibility)
        {
            UnderLayersGuide entry = OriginalVisibilityFor(doc);
            int width = entry.Mask.width, height = entry.Mask.height;
            Texture2D image = visibility ? entry.GuideVisibility : entry.PaintCoverage;
            bool resized = !image || image.width != width || image.height != height;
            if (resized || (visibility ? entry.VisibilitySignature : entry.PaintSignature) != entry.Signature)
            {
                if (resized)
                {
                    if (image) UnityEngine.Object.Destroy(image);
                    TextureFormat format = SystemInfo.SupportsTextureFormat(TextureFormat.R8) ? TextureFormat.R8 : TextureFormat.RGB24;
                    image = new Texture2D(width, height, format, false, true);
                    image.name = visibility ? "Texture Painting - guide visibility" : "Texture Painting - paint coverage for guide";
                    image.hideFlags = HideFlags.HideAndDontSave;
                    image.filterMode = FilterMode.Bilinear;
                    if (visibility) entry.GuideVisibility = image; else entry.PaintCoverage = image;
                }
                int stride = image.format == TextureFormat.R8 ? 1 : 3;
                if (guidePaintCoverageBytes == null || guidePaintCoverageBytes.Length != width * height * stride)
                    guidePaintCoverageBytes = new byte[width * height * stride];
                for (int i = 0; i < entry.MaskBytes.Length; i++)
                {
                    int a = entry.MaskBytes[i];
                    int revealed = (a * a + 127) / 255;
                    guidePaintCoverageBytes[stride * i] = (byte)(visibility ? revealed : 255 - revealed);
                }
                image.LoadRawTextureData(guidePaintCoverageBytes);
                image.Apply(false, false);
                if (visibility) entry.VisibilitySignature = entry.Signature; else entry.PaintSignature = entry.Signature;
            }
            image.wrapMode = edited.wrapMode;
            return image;
        }

        // The guide image for one edited texture, or null. coords: the guide's texture
        // coordinates over the edited texture's 0..1 square.
        private Texture UnderLayersGuideFor(TexturePaintDocument doc, Texture guide, Rect coords, long guideStamp)
        {
            if (doc == null || !guide) return null;
            long signature;
            Texture mask = LiveGuideVisibility(doc, out signature);
            UnderLayersGuide entry = mask ? GuideEntry(doc) : OriginalVisibilityFor(doc);
            if (!mask) { mask = entry.Mask; signature = entry.Signature; }
            int width, height; GuideSize(doc.Width, doc.Height, out width, out height);
            if (!entry.Image || entry.Image.width != width || entry.Image.height != height)
            {
                if (entry.Image) { entry.Image.Release(); UnityEngine.Object.Destroy(entry.Image); }
                entry.Image = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                entry.Image.name = "CF guide under layers"; entry.Image.hideFlags = HideFlags.HideAndDontSave;
                entry.Image.filterMode = FilterMode.Bilinear; entry.Image.wrapMode = TextureWrapMode.Clamp;
                if (!entry.Image.Create()) throw new InvalidOperationException("The graphics card could not prepare the guide.");
                entry.Guide = null;
            }
            if (entry.ImageSignature != signature || !ReferenceEquals(entry.ImageMask, mask) || !entry.Image.IsCreated() || !ReferenceEquals(entry.Guide, guide) || entry.Coords != coords || entry.GuideStamp != guideStamp)
            {
                if (!entry.Image.IsCreated()) entry.Image.Create();
                ComposeUnderLayersGuide(entry.Image, guide, coords, mask, new Rect(0, 0, 1, 1));
                entry.Guide = guide; entry.Coords = coords; entry.GuideStamp = guideStamp;
                entry.ImageMask = mask; entry.ImageSignature = signature;
            }
            return entry.Image;
        }

        // Clear to transparent, draw the guide's colors (color only), then write the map
        // into the transparency. The map is drawn see-through by its own value a, so the
        // stored value becomes a * a: storing the square root gives the map itself.
        private void ComposeUnderLayersGuide(RenderTexture image, Texture guide, Rect coords, Texture mask, Rect maskCoords)
        {
            if (!garmentGuideDraw) garmentGuideDraw = UiMaterial("Clothing Fit garment guide");
            RenderTexture previous = RenderTexture.active; bool srgb = GL.sRGBWrite;
            try
            {
                GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
                RenderTexture.active = image;
                GL.Clear(false, true, new Color(0, 0, 0, 0));
                DrawGarmentGuideLayer(guide, coords, 1f, true, 14f);
                DrawGarmentGuideLayer(mask, maskCoords, 1f, false, 1f);
            }
            finally { RenderTexture.active = previous; GL.sRGBWrite = srgb; }
        }

        // The guide for the 2D view's texture (Under layers), when it is shown.
        private Texture UnderLayersGuide2D()
        {
            if (!guideUnderLayers || document == null || !guideTexture) return null;
            try { return UnderLayersGuideFor(document, guideTexture, guideCoords, guideBuildCount); }
            catch (InvalidOperationException ex) { guideProblem = "Guide unavailable: " + ex.Message; return null; }
            catch (UnityException ex) { guideProblem = "Guide unavailable: " + ex.Message; return null; }
        }

        // Frees the images of textures not shown for a few seconds (or all of them).
        private void ExpireUnderLayersGuides(bool all)
        {
            underLayersStale.Clear();
            float now = Time.realtimeSinceStartup;
            foreach (var pair in underLayersGuides) if (all || !guideUnderLayers || now - pair.Value.UsedAt > 3f) underLayersStale.Add(pair.Key);
            foreach (var key in underLayersStale)
            {
                var entry = underLayersGuides[key];
                if (entry.Mask) UnityEngine.Object.Destroy(entry.Mask);
                if (entry.PaintCoverage) UnityEngine.Object.Destroy(entry.PaintCoverage);
                if (entry.GuideVisibility) UnityEngine.Object.Destroy(entry.GuideVisibility);
                if (entry.Image) { entry.Image.Release(); UnityEngine.Object.Destroy(entry.Image); }
                underLayersGuides.Remove(key);
            }
            if (underLayersGuides.Count == 0) guidePaintCoverageBytes = null;
        }
    }
}
