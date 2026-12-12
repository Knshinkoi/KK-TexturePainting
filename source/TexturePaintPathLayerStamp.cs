using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        // RGB strokes store their shape in per-channel coverage. A placed RGBA image on
        // a transparent base can have full RGB coverage even on its antialiased edges.
        private static int StampAlpha(byte[] tile, int i, float opacity, out int rgb)
        {
            rgb = Math.Max(tile[i + 4], Math.Max(tile[i + 5], tile[i + 6]));
            if (rgb == 0) return 0;
            int amount = tile[i + 7], value = tile[i + 3];
            float alpha = rgb;
            if (amount != 0)
            {
                // "Over" PNG placement writes opaque A with coverage equal to the image's
                // alpha. A transparency cut, on the other hand, attenuates existing color
                // only in proportion to how much of that alpha edit was actually painted.
                alpha = value == 255 ? Math.Min(rgb, amount) : rgb * (1 - (amount / 255f) * (1 - value / 255f));
            }
            return (int)(alpha * opacity + .5f);
        }

        internal TextureBrushShape CapturePathLayerStamp(Action<long> reserve)
        {
            TexturePaintLayer source = Active;
            if (source == null || source.IsOriginal || !source.Visible || source.Opacity <= 0)
                throw new InvalidOperationException("Choose a visible layer with color artwork.");
            int left = Width, bottom = Height, right = -1, top = -1, rgb;
            foreach (var pair in source.Tiles)
            {
                int x0, y0, x1, y1;
                GetTileBounds(pair.Key, out x0, out y0, out x1, out y1);
                for (int y = y0; y < y1; ++y)
                    for (int x = x0; x < x1; ++x)
                    {
                        int at = ((y - y0) * TileSize + x - x0) * 8;
                        if (StampAlpha(pair.Value, at, source.Opacity, out rgb) == 0) continue;
                        left = Math.Min(left, x); right = Math.Max(right, x);
                        bottom = Math.Min(bottom, y); top = Math.Max(top, y);
                    }
            }
            if (right < left) throw new InvalidOperationException("This layer has no visible color artwork to repeat.");

            // The brush supports up to 2048 px. Box-filter only the cropped artwork, and
            // weight colors by opacity so that hidden RGB never fringes the stamp.
            int width = right - left + 1, height = top - bottom + 1;
            double ratio = Math.Min(1, 2048.0 / Math.Max(width, height));
            int w = Math.Max(1, (int)Math.Round(width * ratio)), h = Math.Max(1, (int)Math.Round(height * ratio));
            if (reserve != null) reserve(8L * w * h + 5L * Math.Max(w,h) * Math.Max(w,h) + 512 * 1024);
            var rgba = new byte[w * h * 4];
            int columns = (Width + TileSize - 1) / TileSize, lastKey = -1;
            byte[] tile = null;
            bool adjusted = source.Hue != 0 || source.Saturation != 1 || source.HasAdjustments;
            if (w == width && h == height)
            {
                foreach (var pair in source.Tiles)
                {
                    int x0, y0, x1, y1;
                    GetTileBounds(pair.Key, out x0, out y0, out x1, out y1);
                    for (int y = Math.Max(y0, bottom); y < Math.Min(y1, top + 1); ++y)
                        for (int x = Math.Max(x0, left); x < Math.Min(x1, right + 1); ++x)
                        {
                            int at = ((y - y0) * TileSize + x - x0) * 8;
                            int alpha = StampAlpha(pair.Value, at, source.Opacity, out rgb);
                            if (alpha == 0) continue;
                            int dest = ((y - bottom) * w + x - left) * 4;
                            StampColor(source, pair.Value, at, rgb, adjusted, rgba, dest);
                            rgba[dest + 3] = (byte)alpha;
                        }
                }
                return new TextureBrushShape(w, h, rgba, true);
            }
            var color = new byte[3];
            for (int dy = 0; dy < h; ++dy)
                for (int dx = 0; dx < w; ++dx)
                {
                    double xa = left + dx * (double)width / w, xb = left + (dx + 1) * (double)width / w;
                    double ya = bottom + dy * (double)height / h, yb = bottom + (dy + 1) * (double)height / h;
                    double a = 0, red = 0, green = 0, blue = 0;
                    for (int y = (int)ya; y < yb; ++y)
                        for (int x = (int)xa; x < xb; ++x)
                        {
                            int key = (y / TileSize) * columns + x / TileSize;
                            if (key != lastKey) { source.Tiles.TryGetValue(key, out tile); lastKey = key; }
                            if (tile == null) continue;
                            int i = ((y % TileSize) * TileSize + x % TileSize) * 8;
                            int alpha = StampAlpha(tile, i, source.Opacity, out rgb);
                            if (alpha == 0) continue;
                            double weight = alpha * (Math.Min(x + 1, xb) - Math.Max(x, xa))
                                * (Math.Min(y + 1, yb) - Math.Max(y, ya));
                            StampColor(source, tile, i, rgb, adjusted, color, 0);
                            a += weight;
                            red += weight * color[0]; green += weight * color[1]; blue += weight * color[2];
                        }
                    if (a <= 0) continue;
                    int dest = (dy * w + dx) * 4;
                    rgba[dest] = RoundByte((float)(red / a)); rgba[dest + 1] = RoundByte((float)(green / a));
                    rgba[dest + 2] = RoundByte((float)(blue / a));
                    rgba[dest + 3] = RoundByte((float)(a / ((xb - xa) * (yb - ya))));
                }
            return new TextureBrushShape(w, h, rgba, true);
        }

        private static void StampColor(TexturePaintLayer layer, byte[] tile, int at, int rgb, bool adjusted, byte[] rgba, int dest)
        {
            if (!adjusted && tile[at + 4] == rgb && tile[at + 5] == rgb && tile[at + 6] == rgb)
            {
                rgba[dest] = tile[at]; rgba[dest + 1] = tile[at + 1]; rgba[dest + 2] = tile[at + 2];
                return;
            }
            float r = tile[at], g = tile[at + 1], b = tile[at + 2];
            if (adjusted) Adjust(tile, at, layer.Hue, layer.Saturation, layer.Brightness, layer.Contrast, out r, out g, out b);
            rgba[dest] = RoundByte(r * tile[at + 4] / rgb);
            rgba[dest + 1] = RoundByte(g * tile[at + 5] / rgb);
            rgba[dest + 2] = RoundByte(b * tile[at + 6] / rgb);
        }

        // Stage the output and its linked layer before installing on any checked texture.
        internal long PathRepeatLayerScratch()
        {
            // The structural change shares tile byte arrays. Its history and live
            // layer copies each need their own dictionary of references, though.
            long estimate = 4096 + Layers.Count * 512L;
            foreach (var layer in Layers) estimate += 160L * layer.Tiles.Count;
            return estimate + (Companion == null ? 0 : Companion.PathRepeatLayerScratch());
        }

        internal Action PreparePathRepeatLayer(string name, object owner)
        {
            if (InStroke || HasPendingOpacity || (Companion != null && (Companion.InStroke || Companion.HasPendingOpacity)))
                throw new InvalidOperationException("Finish the current edit before repeating artwork.");
            CheckOperationMemory(PathRepeatLayerScratch());
            var change = MakeBakeLayerChange(null, new TexturePaintLayer(name) { PathRepeatOwner = owner });
            change.ActionName = "Add path repeat layer";
            if (Companion != null) change.Linked = Companion.MakeBakeLayerChange(null, new TexturePaintLayer(name) { PathRepeatOwner = owner });
            Action install = PrepareResizeInstallation(change);
            var node = new LinkedListNode<Change>(change);
            return delegate { install(); Push(change, node); };
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private WeakReference pathLayerBrush;
        private object pathResultOwner;
        private float pathRepeatSpacing = 1.25f;
        private bool IsPathLayerBrush { get { return brushShape != null && pathLayerBrush != null && pathLayerBrush.Target == brushShape; } }
        private long PathLayerBrushBytes()
        {
            var shape = pathLayerBrush == null ? null : pathLayerBrush.Target as TextureBrushShape;
            if (shape == null) return 0;
            // Straight RGBA, coverage, mip levels and the square GPU form for a rectangle.
            return 8L * shape.Width * shape.Height + (shape.Width == shape.Height ? 0 : 5L * shape.Side * shape.Side);
        }
        private bool PathColorTarget { get { return PathToolAvailable && mode != 4 && (ChannelBits & 7) == 7 && (mode != 1 || unlockAlphaColors); } }
        private bool CanUseLayerPathStamp
        {
            get { return document != null && !Busy && !gesture && !finishStroke && !UvEditing && !makerFraming && placement == null &&
                !document.InStroke && !multiHistory.IsOpen && PathColorTarget &&
                !document.Active.IsOriginal && document.Active.Visible && document.Active.Opacity > 0 && document.Active.Tiles.Count != 0; }
        }

        private void UseLayerPathStamp()
        {
            if (!CanUseLayerPathStamp) { Message("Choose a visible color layer with artwork to repeat."); return; }
            var shape = document.CapturePathLayerStamp(EnsureWorkspaceGrowth);
            string name = document.Active.Name;
            bool oldFlip = brushFlipped;
            brushFlipped = false;
            try { InstallBrushShape(shape, name); }
            catch { brushFlipped = oldFlip; throw; }
            sessionMotif = shape; sessionMotifName = name; sessionMotifSaved = false;
            pathLayerBrush = new WeakReference(shape); pathResultOwner = new object();
            brushAspect = 1; brushList = false; tool = PathTool; pathStrokeTool = 0;
            toolsSection = true;
            if (toolsFloating && floatingMinimized) floatingRequest = FloatingWindowRequest.Restore;
            Message("Path stamp ready: " + name + ". " + (enabled ? "Add" : "Turn editing on, then add") +
                " points on the model or in the 2D view and choose Repeat along path.");
        }

        // By Claude (0.50.238): shownOnly = a 2D path, which paints only the texture shown in 2D.
        private void EnsurePathRepeatLayers(bool shownOnly = false)
        {
            bool across = PaintAcrossCheckedMeshes && !shownOnly;
            var docs = across ? MultiSelectDocuments() : new List<TexturePaintDocument> { document };
            if (docs.Count == 0) throw new InvalidOperationException("Choose a visible paint target first.");
            var changes = new List<Action>();
            var destinations = new List<TexturePaintDocument>();
            long scratch = 0;
            foreach (var doc in docs)
            {
                if (pathResultOwner != null && pathResultOwner == doc.Active.PathRepeatOwner &&
                    doc.Active.Visible && !doc.Active.Locked) continue;
                destinations.Add(doc);
                scratch += doc.PathRepeatLayerScratch();
            }
            if (destinations.Count == 0) return;
            EnsureWorkspaceGrowth(scratch);
            string name = brushShapeName;
            if (name.Length > 65) name = name.Substring(0,65);
            foreach (var doc in destinations) changes.Add(doc.PreparePathRepeatLayer(name + " (path)", pathResultOwner));
            if (across) multiHistory.ApplyPreparedResizes(destinations, changes, HistoryDocument);
            else changes[0]();
            rename = document.Active.Name; layerRenaming = false;
        }
    }
}
