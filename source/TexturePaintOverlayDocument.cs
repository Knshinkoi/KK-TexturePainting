using System;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        // By Claude (0.40.0). A skin overlay document has a transparent base; the
        // overlay currently on the card becomes a locked bottom layer, so erasing it
        // (after unlocking) makes those pixels transparent again. Painting starts on
        // the empty layer above it. This is the starting state, not an undo step.
        internal void LoadStartingLayer(byte[] pixels, string name)
        {
            if (pixels == null || pixels.Length != checked(Width * Height * 4))
                throw new InvalidOperationException("The overlay image could not be read.");
            var layer = new TexturePaintLayer(name) { Locked = true };
            for (int key = 0; key < TileCount; key++)
            {
                byte[] tile = BaseTile(key, pixels);
                bool visible = false;
                for (int i = 3; i < tile.Length; i += 8) if (tile[i] != 0) { visible = true; break; }
                if (visible) layer.Tiles.Add(key, tile);
            }
            layer.ContentPixels = -1;
            Layers.Insert(0, layer);
            ActiveLayer = Layers.Count - 1;
            AdvanceGpuRevision();
            DirtyAll();
        }
    }
}
