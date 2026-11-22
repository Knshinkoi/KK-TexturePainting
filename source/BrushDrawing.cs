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
            displacement = new Vector2[Size * Size];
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
                displacement = new Vector2[Size * Size];
                warped = false;
                Colors = other.Colors;
                viewZoom = 1;
                viewPan = Vector2.zero;
                dirty = true;
                Limit = false;
            }
        }
        // Returns the shifted endpoint if transparent padding was added.
        internal Vector2 DrawSegment(Vector2 from, Vector2 to, float diameter, float strength, float softness, Color color, bool erase)
        {
            float r = Math.Max(1, diameter * .5f);
            if (!erase && (Math.Min(from.x, to.x) - r < 8 || Math.Min(from.y, to.y) - r < 8 || Math.Max(from.x, to.x) + r > Size - 8 || Math.Max(from.y, to.y) + r > Size - 8))
            {
                int next = Math.Min(2048, Size + 256), add = (next - Size) / 2;
                if (add > 0)
                {
                    var grown = new byte[next * next * 4];
                    for (int y = 0; y < Size; y++)
                        Buffer.BlockCopy(source, y * Size * 4, grown, ((y + add) * next + add) * 4, Size * 4);
                    viewZoom *= (float)next / sourceSize;
                    source = grown;
                    Size = sourceSize = next;
                    origin = 0;
                    displacement = new Vector2[next * next];
                    warped = false;
                    dirty = true;
                    from += Vector2.one * add;
                    to += Vector2.one * add;
                }
                else
                    Limit = true;
            }
            Vector2 delta = to - from;
            float length2 = delta.sqrMagnitude;
            int x0 = Math.Max(0, (int)Math.Floor(Math.Min(from.x, to.x) - r)), x1 = Math.Min(Size - 1, (int)Math.Ceiling(Math.Max(from.x, to.x) + r));
            int y0 = Math.Max(0, (int)Math.Floor(Math.Min(from.y, to.y) - r)), y1 = Math.Min(Size - 1, (int)Math.Ceiling(Math.Max(from.y, to.y) + r));
            Color32 ink = Colors ? color : Color.black;
            for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                Vector2 p = new Vector2(x + .5f, y + .5f);
                float t = length2 == 0 ? 0 : Mathf.Clamp01(Vector2.Dot(p - from, delta) / length2);
                float distance = (p - from - delta * t).magnitude / r;
                if (distance >= 1)
                    continue;
                float a = Mathf.Clamp01(strength) * (softness <= 0 ? 1 : 1 - Mathf.SmoothStep(0, 1, Mathf.Clamp01((distance - (1 - softness)) / softness)));
                int at = (y * Size + x) * 4;
                float old = source[at + 3] / 255f;
                if (erase)
                {
                    source[at + 3] = (byte)Mathf.RoundToInt(old * (1 - a) * 255);
                    continue;
                }
                float alpha = a + old * (1 - a);
                if (alpha <= 0)
                    continue;
                source[at] = (byte)Mathf.RoundToInt((ink.r * a + source[at] * old * (1 - a)) / alpha);
                source[at + 1] = (byte)Mathf.RoundToInt((ink.g * a + source[at + 1] * old * (1 - a)) / alpha);
                source[at + 2] = (byte)Mathf.RoundToInt((ink.b * a + source[at + 2] * old * (1 - a)) / alpha);
                source[at + 3] = (byte)Mathf.RoundToInt(alpha * 255);
            }
            // By Claude (0.43.37): on a flat canvas only these pixels change on screen.
            if (!warped && origin == 0 && sourceSize == Size) MarkDirty(x0, y0, x1, y1);
            else dirty = true;
            return to;
        }
    }
}
