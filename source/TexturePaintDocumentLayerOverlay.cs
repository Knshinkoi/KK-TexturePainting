using System;
using System.Diagnostics;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        internal enum OverlayContent { Checking, Empty, Ready }

        private OverlayContent overlayContent;
        private long overlayRevision = -1;
        private int nextOverlayTile;
        private int OverlayTileCount { get { return columns * ((Height + TileSize - 1) / TileSize); } }

        // The button's availability must not allocate an image or scan a large stack
        // every GUI frame. Only the actual export requests a full-size pixel buffer.
        internal OverlayContent CheckLayerOverlay()
        {
            if (overlayRevision != GpuRevision)
            {
                overlayRevision = GpuRevision;
                nextOverlayTile = 0;
                overlayContent = OverlayContent.Empty;
                foreach (var layer in Layers)
                    if (layer.Visible && layer.Opacity > 0 && layer.Tiles.Count != 0)
                    { overlayContent = OverlayContent.Checking; break; }
            }
            if (overlayContent != OverlayContent.Checking) return overlayContent;
            var stack = new VisibleTileStack();
            long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 1000;
            while (nextOverlayTile < OverlayTileCount)
            {
                if (WriteOverlayTile(nextOverlayTile++, stack, null))
                    return overlayContent = OverlayContent.Ready;
                if (Stopwatch.GetTimestamp() >= deadline) return overlayContent;
            }
            return overlayContent = OverlayContent.Empty;
        }

        internal byte[] RenderLayerOverlay()
        {
            var rgba = RenderLayerOverlayOrEmpty();
            if (rgba == null) throw new InvalidOperationException("These layers have no visible color to export.");
            return rgba;
        }

        private byte[] RenderLayerOverlayOrEmpty()
        {
            var rgba = new byte[checked(Width * Height * 4)];
            var stack = new VisibleTileStack();
            bool found = false;
            for (int key = 0; key < OverlayTileCount; ++key)
                found |= WriteOverlayTile(key, stack, rgba);
            return found ? rgba : null;
        }

        internal byte[] RenderSkinPlacementBase()
        {
            foreach (var layer in Layers)
                if (layer.Visible && layer.Opacity > 0 && layer.Tiles.Count != 0)
                    return RenderLayerOverlayOrEmpty();
            return null;
        }

        private bool WriteOverlayTile(int key, VisibleTileStack stack, byte[] output)
        {
            // Every visible layer is exported, the Original texture layer included.
            if (!stack.Gather(Layers, key, false)) return false;
            int x0, y0, x1, y1;
            GetTileBounds(key, out x0, out y0, out x1, out y1);
            bool found = false;
            bool skinOverlay = TexturePaintingPanel.IsOverlayProperty(Property);
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    var paint = stack.Sample(((y - y0) * TileSize + x - x0) * 8, skinOverlay);
                    // PNG has one shared opacity. For individual RGB channel edits
                    // keep each channel's contribution over transparent black.
                    float coverage = Math.Max(paint.Red.Coverage, Math.Max(paint.Green.Coverage, paint.Blue.Coverage));
                    float visibility = 1 - paint.Alpha.Coverage + paint.Alpha.Premultiplied / 255f;
                    byte alpha = Byte(coverage * visibility);
                    if (alpha == 0) continue;
                    if (output == null) return true;
                    int index = (y * Width + x) * 4;
                    output[index] = RoundByte(paint.Red.Premultiplied / coverage);
                    output[index + 1] = RoundByte(paint.Green.Premultiplied / coverage);
                    output[index + 2] = RoundByte(paint.Blue.Premultiplied / coverage);
                    output[index + 3] = alpha;
                    found = true;
                }
            return found;
        }
    }
}
