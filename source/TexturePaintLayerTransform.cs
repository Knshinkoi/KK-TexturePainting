using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.15). "Transform layer": the active layer's painted content is
    // moved, resized, rotated or tiled with the same handles as "Import image as
    // layer". While transforming, the layer is left out of the composite and shown
    // through the placement preview instead. Apply writes the result back into the
    // same layer as one Undo step; Cancel leaves the layer exactly as it was.
    internal sealed partial class TexturePaintDocument
    {
        // Composited as hidden while it is being transformed. Not part of history.
        internal TexturePaintLayer TransformHidden { get; private set; }

        internal void HideForTransform(TexturePaintLayer layer)
        {
            if (layer == null || !Layers.Contains(layer)) throw new InvalidOperationException("The layer is no longer available.");
            EndStroke();
            TransformHidden = layer; AdvanceGpuRevision();
            foreach (int key in layer.Tiles.Keys) DirtyTile(key);
        }

        internal void ShowAfterTransform()
        {
            var layer = TransformHidden;
            if (layer == null) return;
            TransformHidden = null; AdvanceGpuRevision();
            if (Layers.Contains(layer)) foreach (int key in layer.Tiles.Keys) DirtyTile(key);
            else DirtyAll();
        }

        // Replaces the content of one layer (same name, opacity and place) as one Undo step.
        internal void ReplaceLayerContent(TexturePaintLayer layer, Dictionary<int, byte[]> tiles)
        {
            int index = Layers.IndexOf(layer);
            if (index < 0) throw new InvalidOperationException("The layer is no longer available.");
            if (layer.Locked) throw new InvalidOperationException("Unlock the layer before transforming it.");
            if (InStroke) throw new InvalidOperationException("Finish the current paint stroke before transforming the layer.");
            long bytes = LayerBytes(Layers) - (long)layer.Tiles.Count * TileBytes + (long)tiles.Count * TileBytes;
            if (bytes > MaxEditableBytes)
                throw new InvalidOperationException("The transformed layer would exceed the 256 MB editable-paint limit. Make it smaller or turn off tiling.");
            if (TransformHidden == layer) { TransformHidden = null; AdvanceGpuRevision(); }
            Structural(delegate
            {
                var target = Layers[index];
                target.Tiles.Clear();
                foreach (var pair in tiles) target.Tiles.Add(pair.Key, pair.Value);
                target.ContentPixels = -1;
                ActiveLayer = index;
            });
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private bool TransformingLayer { get { return placement != null && placement.TransformLayer != null; } }
        private long transformRevision;

        private bool CanTransformLayer
        {
            get
            {
                return !IsNormalTarget && CanImportImage && document.Active != null && !document.Active.IsOriginal && !document.Active.Locked &&
                    document.Active.Visible && document.Active.Tiles.Count > 0 && LinkedLayerEmpty;
            }
        }

        // A linked overtex1 layer would no longer line up with a moved main layer.
        private bool LinkedLayerEmpty
        {
            get
            {
                var linked = document == null ? null : document.Companion;
                return linked == null || document.ActiveLayer >= linked.Layers.Count || linked.Layers[document.ActiveLayer].Tiles.Count == 0;
            }
        }

        private string TransformLayerHint
        {
            get
            {
                if (document == null) return "Choose a texture first.";
                if (IsNormalTarget) return "Normal map layers cannot be transformed: moving or rotating them would point their relief the wrong way.";
                // By Claude (0.50.126): the old "turn off painting several meshes" text showed even when Transform was available.
                string block = SharedPlacementBlock; if (block != null) return block;
                if (UvEditing) return "Finish UV editing to transform a layer.";
                if (document.Active.IsOriginal) return "The Base texture layer cannot be moved. Choose a painted layer.";
                if (document.Active.Locked) return "This layer is locked. Untick Lock to transform it.";
                if (!document.Active.Visible) return "This layer is hidden. Show it to transform it.";
                if (document.Active.Tiles.Count == 0) return "This layer is empty. Paint on it first.";
                if (!LinkedLayerEmpty) return "This layer also has linked overtex1 paint, which would no longer line up. Transform is unavailable for it.";
                return "Move, resize, rotate or tile everything painted on the selected layer, with the same handles as Import image. Apply changes the layer itself; Undo puts it back. Cancel changes nothing." + PlacementScopeNote(true);
            }
        }

        private void BeginLayerTransform()
        {
            if (!CanTransformLayer) return;
            if (document.HasDirty) document.RecomposeDirty();
            var layer = document.Active;
            int w = document.Width, h = document.Height, size = TexturePaintDocument.TileSize;
            int columns = (w + size - 1) / size;
            // Bounds of every painted pixel on the layer.
            int minX = w, minY = h, maxX = -1, maxY = -1;
            foreach (var pair in layer.Tiles)
            {
                byte[] tile = pair.Value; int tx = (pair.Key % columns) * size, ty = (pair.Key / columns) * size;
                for (int i = 0; i < size * size; i++)
                {
                    int at = i * 8;
                    if (tile[at + 4] == 0 && tile[at + 5] == 0 && tile[at + 6] == 0 && tile[at + 7] == 0) continue;
                    int x = tx + i % size, y = ty + i / size;
                    if (x >= w || y >= h) continue;
                    if (x < minX) minX = x; if (x > maxX) maxX = x; if (y < minY) minY = y; if (y > maxY) maxY = y;
                }
            }
            if (maxX < 0) throw new InvalidOperationException("This layer has no visible paint to transform.");
            int bw = maxX - minX + 1, bh = maxY - minY + 1;
            EnsureWorkspaceGrowth((long)bw * bh * 8 + (long)w * h * 4);
            int bits = ChannelBits;
            int channel = bits == 1 ? 0 : bits == 2 ? 1 : bits == 4 ? 2 : bits == 8 ? 3 : -1;
            float opacity = Mathf.Clamp01(layer.Opacity);
            var pixels = new Color32[bw * bh];
            for (int y = 0; y < bh; y++)
                for (int x = 0; x < bw; x++)
                {
                    int px = minX + x, py = minY + y;
                    byte[] tile;
                    if (!layer.Tiles.TryGetValue((py / size) * columns + px / size, out tile)) continue;
                    int at = ((py % size) * size + px % size) * 8;
                    byte coverage;
                    if (channel >= 0)
                    {
                        byte value = tile[at + channel]; coverage = tile[at + 4 + channel];
                        pixels[y * bw + x] = new Color32(value, value, value, (byte)Mathf.RoundToInt(coverage * opacity));
                    }
                    else
                    {
                        coverage = Math.Max(tile[at + 4], Math.Max(tile[at + 5], tile[at + 6]));
                        pixels[y * bw + x] = new Color32(tile[at], tile[at + 1], tile[at + 2], (byte)Mathf.RoundToInt(coverage * opacity));
                    }
                }
            var image = new Texture2D(bw, bh, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            var next = new ImagePlacement { Document = document, Image = image, Width = bw, Height = bh, Pixels = pixels, Name = layer.Name };
            try
            {
                image.SetPixels32(pixels); image.Apply(false, false);
                next.TransformLayer = layer; next.TransformTiles = new Dictionary<int, byte[]>(layer.Tiles);
                next.SourceX = minX; next.SourceY = minY;
                next.Center = next.Home = new Vector2(minX + bw * .5f, minY + bh * .5f);
                document.HideForTransform(layer);
            }
            catch { next.Dispose(); throw; }
            transformRevision = document.GpuRevision;
            placement = next; placementPreview = true; placementStatus = ""; placementDrag = 0; scrollToPlacement = true;
            placementKey = ""; placementOverlayDirty = true; showInspect = true;
            placementInSelection = false; placementMask = null; placementMaskKey = null; nextReferenceRefresh = 0;
            RenderPlacement();
            if (previewEnabled) ApplyPreview();
            Message("Transforming " + layer.Name + ". Adjust it in 2D view, then press Apply or Cancel.");
        }

        // From TickImagePlacement: any other change to the layers ends the transform.
        private bool TransformStillValid()
        {
            if (!TransformingLayer) return true;
            var p = placement;
            return p.Document == document && document.TransformHidden == p.TransformLayer && document.Layers.Contains(p.TransformLayer) &&
                document.GpuRevision == transformRevision && !p.TransformLayer.Locked;
        }

        private void ApplyLayerTransform()
        {
            var p = placement;
            if (Busy || gesture || finishStroke || document.InStroke) throw new InvalidOperationException("Let the current paint operation finish before applying the transform.");
            if (p.Tile && TooManyTiles(p, document.Width, document.Height)) throw new InvalidOperationException("The layer is too small to tile. Make it larger first.");
            if (placementInSelection && !PlacementFacesActive && !PlacementColorsActive)
                throw new InvalidOperationException("The selection is empty. Make a selection or turn off Crop to selection before applying.");
            byte[] crop = UpdatePlacementMask(true) ? placementMask : null;
            var tiles = ResampleLayer(p, document.Width, document.Height, crop);
            EnsureWorkspaceGrowth((long)tiles.Count * TexturePaintDocument.TileBytes);
            document.ReplaceLayerContent(p.TransformLayer, tiles);
            string name = p.Name;
            EndImagePlacement();
            Message(tiles.Count == 0 ? "No transformed pixels remain on " + name + ". Undo puts them back." : "Transformed " + name + ". Undo puts it back.");
        }

        // Resamples the layer's own data (color and per-channel coverage), so masks,
        // transparency and partly erased paint keep their exact meaning.
        private static Dictionary<int, byte[]> ResampleLayer(ImagePlacement p, int w, int h, byte[] crop)
        {
            int size = TexturePaintDocument.TileSize, columns = (w + size - 1) / size;
            int iw = p.Width, ih = p.Height;
            var tiles = new Dictionary<int, byte[]>();
            int x0 = 0, y0 = 0, x1 = w, y1 = h;
            if (!p.Tile)
            {
                float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
                Vector2 half = p.HalfSize;
                foreach (var corner in new[] { new Vector2(-half.x, -half.y), new Vector2(half.x, -half.y), new Vector2(half.x, half.y), new Vector2(-half.x, half.y) })
                {
                    Vector2 t = p.ToTexture(corner);
                    minX = Mathf.Min(minX, t.x); maxX = Mathf.Max(maxX, t.x); minY = Mathf.Min(minY, t.y); maxY = Mathf.Max(maxY, t.y);
                }
                x0 = Mathf.Clamp(Mathf.FloorToInt(minX) - 1, 0, w); x1 = Mathf.Clamp(Mathf.CeilToInt(maxX) + 1, 0, w);
                y0 = Mathf.Clamp(Mathf.FloorToInt(minY) - 1, 0, h); y1 = Mathf.Clamp(Mathf.CeilToInt(maxY) + 1, 0, h);
            }
            float r = p.Angle * Mathf.Deg2Rad, cos = Mathf.Cos(r), sin = Mathf.Sin(r);
            float invX = 1f / Mathf.Max(1e-6f, p.ScaleX), invY = 1f / Mathf.Max(1e-6f, p.ScaleY);
            var source = p.TransformTiles;
            float[] cover = new float[4], value = new float[4];
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    if (crop != null && crop[y * w + x] == 0) continue;
                    Vector2 uv = p.ImageCoordinate(x + .5f - p.Center.x, y + .5f - p.Center.y, cos, sin, invX, invY); // By Claude (0.50.67): flips
                    float u = uv.x, v = uv.y;
                    int ux = Mathf.FloorToInt(u), vy = Mathf.FloorToInt(v);
                    float fx = u - ux, fy = v - vy;
                    for (int c = 0; c < 4; c++) cover[c] = value[c] = 0;
                    bool any = false;
                    for (int k = 0; k < 4; k++)
                    {
                        int sx = ux + (k & 1), sy = vy + (k >> 1);
                        float weight = ((k & 1) != 0 ? fx : 1 - fx) * ((k >> 1) != 0 ? fy : 1 - fy);
                        if (weight <= 0) continue;
                        if (p.Tile) { sx %= iw; if (sx < 0) sx += iw; sy %= ih; if (sy < 0) sy += ih; }
                        else if (sx < 0 || sy < 0 || sx >= iw || sy >= ih) continue;
                        int px = p.SourceX + sx, py = p.SourceY + sy;
                        byte[] tile;
                        if (!source.TryGetValue((py / size) * columns + px / size, out tile)) continue;
                        int at = ((py % size) * size + px % size) * 8;
                        for (int c = 0; c < 4; c++)
                        {
                            float amount = tile[at + 4 + c] * weight;
                            if (amount <= 0) continue;
                            cover[c] += amount; value[c] += tile[at + c] * amount; any = true;
                        }
                    }
                    if (!any) continue;
                    byte[] result = null; int to = ((y % size) * size + x % size) * 8;
                    for (int c = 0; c < 4; c++)
                    {
                        if (cover[c] < .5f) continue;
                        if (result == null)
                        {
                            int key = (y / size) * columns + x / size;
                            if (!tiles.TryGetValue(key, out result)) { result = new byte[TexturePaintDocument.TileBytes]; tiles.Add(key, result); }
                        }
                        result[to + c] = (byte)Mathf.Clamp(Mathf.RoundToInt(value[c] / cover[c]), 0, 255);
                        result[to + 4 + c] = (byte)Mathf.Clamp(Mathf.RoundToInt(cover[c]), 0, 255);
                    }
                }
            return tiles;
        }
    }
}
