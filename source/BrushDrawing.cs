using System;
using UnityEngine;
namespace ClothingFitPreview
{
    internal sealed partial class BrushWarpEditor
    {
        internal float MaximumDiameter
        {
            get
            {
                return Size * 1.42f;
            }
        }
        private State Snapshot()
        {
            // By Claude (0.43.37): no displacement copy while nothing is warped.
            return new State { Size = Size, Origin = origin, SourceSize = sourceSize, Source = (byte[])source.Clone(), Colors = Colors, Values = warped ? (Vector2[])displacement.Clone() : null, Zoom = viewZoom, Pan = viewPan };
        }
        internal void FlattenDrawing()
        {
            // By Claude (0.43.37): already flat (every stroke after the first starts
            // here); rendering the whole canvas would only reproduce the source.
            if (!warped && origin == 0 && sourceSize == Size) return;
            byte[] pixels = Render();
            viewZoom *= (float)Size / sourceSize;
            sourceSize = Size;
            source = pixels;
            origin = 0;
            displacement = null;
            warped = false;
            dirty = true;
        }
        internal void ClearArtwork()
        {
            FlattenDrawing();
            Array.Clear(source, 0, source.Length);
            dirty = true;
        }
        internal void DrawingColors(bool colors)
        {
            if (colors == Colors)
                return;
            FlattenDrawing();
            if (!colors)
            for (int i = 0; i < source.Length; i += 4)
            {
                source[i + 3] = (byte)(source[i + 3] * (255 - (source[i] + source[i + 1] + source[i + 2]) / 3) / 255);
                source[i] = source[i + 1] = source[i + 2] = 0;
            }
            Colors = colors;
            dirty = true;
        }
        internal void ReplaceArtwork(TextureBrushShape shape)
        {
            using (var other = new BrushWarpEditor(shape))
            {
                Size = other.Size;
                sourceSize = other.sourceSize;
                source = (byte[])other.source.Clone();
                origin = other.origin;
                displacement = null;
                warped = false;
                Colors = other.Colors;
                viewZoom = 1;
                viewPan = Vector2.zero;
                dirty = true;
                Limit = false;
            }
        }
    }
}
