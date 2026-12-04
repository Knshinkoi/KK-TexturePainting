using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // A round brush swept along the pointer in screen space. Its silhouette is
    // shared by the GPU and CPU projectors, including changes in pen pressure.
    internal sealed class BrushXrayStroke
    {
        internal struct Dab
        {
            internal Vector2 Point;
            internal float Radius;
        }

        private readonly int screenWidth, screenHeight;
        private readonly List<Dab> dabs = new List<Dab>();
        private Rect bounds;
        internal Rect Bounds { get { return bounds; } }
        internal float LastRadius { get { return dabs[dabs.Count - 1].Radius; } }
        internal int Count { get { return dabs.Count; } }
        internal Dab this[int index] { get { return dabs[index]; } }

        internal BrushXrayStroke(int width, int height) { screenWidth = width; screenHeight = height; }
        internal bool FitsScreen(int width, int height) { return width == screenWidth && height == screenHeight; }

        internal void Append(Vector2 point, float radius)
        {
            radius = Mathf.Max(.5f, radius);
            if (dabs.Count > 0)
            {
                var previous = dabs[dabs.Count - 1];
                if (previous.Point == point && previous.Radius == radius) return;
            }
            Rect dab = Rect.MinMaxRect(point.x-radius, point.y-radius, point.x+radius, point.y+radius);
            bounds = dabs.Count == 0 ? dab : Rect.MinMaxRect(Mathf.Min(bounds.xMin, dab.xMin), Mathf.Min(bounds.yMin, dab.yMin),
                Mathf.Max(bounds.xMax, dab.xMax), Mathf.Max(bounds.yMax, dab.yMax));
            dabs.Add(new Dab { Point = point, Radius = radius });
        }

        private static bool DiskSpan(Dab dab, float y, out float left, out float right)
        {
            float dy = y - dab.Point.y, square = dab.Radius * dab.Radius - dy * dy;
            if (square < 0) { left = float.PositiveInfinity; right = float.NegativeInfinity; return false; }
            float dx = Mathf.Sqrt(square);
            left = dab.Point.x - dx; right = dab.Point.x + dx; return true;
        }

        private static void ExtendBySide(Vector2 a, Vector2 b, float y, ref float left, ref float right)
        {
            if (a.y == b.y || y < Mathf.Min(a.y,b.y) || y > Mathf.Max(a.y,b.y)) return;
            float x = a.x + (b.x-a.x) * ((y-a.y)/(b.y-a.y));
            left = Mathf.Min(left,x); right = Mathf.Max(right,x);
        }

        // Emit half-open screen-pixel spans for both the live trail and the
        // selection. Each consumer clips them to its own horizontal bounds.
        private static void RasterSegment(Dab a, Dab b, bool first, int top, int bottom, Action<int,int,int> mark)
        {
            Vector2 delta = b.Point - a.Point;
            float distance = delta.magnitude, dr = a.Radius - b.Radius;
            bool sides = distance > Mathf.Abs(dr);
            Vector2 n1 = Vector2.zero, n2 = Vector2.zero;
            if (sides)
            {
                Vector2 direction = delta / distance;
                float k = dr / distance;
                Vector2 offset = new Vector2(-direction.y,direction.x) * Mathf.Sqrt(Mathf.Max(0,1-k*k));
                n1 = direction*k + offset; n2 = direction*k - offset;
            }
            var a1 = a.Point+n1*a.Radius; var b1 = b.Point+n1*b.Radius;
            var a2 = a.Point+n2*a.Radius; var b2 = b.Point+n2*b.Radius;
            int y0 = Mathf.Max(top,Mathf.CeilToInt(Mathf.Min(a.Point.y-a.Radius,b.Point.y-b.Radius)-.5f));
            int y1 = Mathf.Min(bottom-1,Mathf.FloorToInt(Mathf.Max(a.Point.y+a.Radius,b.Point.y+b.Radius)-.5f));
            for (int y = y0; y <= y1; y++)
            {
                float scan = y+.5f, al, ar, bl, br;
                bool oldDisk = DiskSpan(a, scan, out al, out ar);
                DiskSpan(b, scan, out bl, out br);
                float lo = Mathf.Min(al,bl), hi = Mathf.Max(ar,br);
                if (sides)
                {
                    // The sides of the hull of two circles are their common
                    // outer tangents. This also handles a tapered pen stroke.
                    ExtendBySide(a1,b1,scan,ref lo,ref hi);
                    ExtendBySide(a2,b2,scan,ref lo,ref hi);
                }
                if (lo > hi) continue;
                int begin = Mathf.CeilToInt(lo-.5f);
                int end = Mathf.FloorToInt(hi-.5f)+1;
                if (begin >= end) continue;
                if (!first && oldDisk)
                {
                    // The previous segment already marked this disk. Skipping
                    // it keeps slow drags with a large brush inexpensive.
                    int oldBegin = Mathf.CeilToInt(al-.5f), oldEnd = Mathf.FloorToInt(ar-.5f)+1;
                    if (begin < oldBegin) mark(y,begin,Mathf.Min(end,oldBegin));
                    if (end > oldEnd) mark(y,Mathf.Max(begin,oldEnd),end);
                }
                else mark(y,begin,end);
            }
        }

        internal void MaskOutsideStroke(byte[] ui, int left, int top, int width, int height)
        {
            // Only open pixels (0) may be marked. Existing UI blockers (2) win.
            Action<int,int,int> mark = delegate(int y, int x0, int x1)
            {
                int row = (y-top)*width;
                int end = row + Mathf.Min(width,x1-left);
                for (int i = row+Mathf.Max(0,x0-left); i < end; i++) if (ui[i] == 0) ui[i] = 1;
            };
            for (int i = 0; i < dabs.Count; i++)
                RasterSegment(i == 0 ? dabs[0] : dabs[i-1], dabs[i], i == 0, top, top+height, mark);
            for (int i = 0; i < ui.Length; i++) ui[i] = ui[i] == 1 ? (byte)0 : (byte)2;
        }

        private const int TileSize = 128;
        internal sealed class PreviewTile
        {
            internal readonly Rect Rect;
            internal Texture2D Texture;
            // Legacy IMGUI multiplies the sampled RGB by GUI.color. Alpha8
            // supplies black RGB on D3D11, so covered pixels must carry white.
            private readonly Color32[] pixels = new Color32[TileSize*TileSize];
            private static readonly Color32 covered = new Color32(255,255,255,255);
            private bool dirty;

            internal PreviewTile(int left, int top) { Rect = new Rect(left,top,TileSize,TileSize); }
            internal void Cover(int y, int x0, int x1)
            {
                int row = (TileSize-1-y)*TileSize;
                for (int i = row+x0; i < row+x1; i++)
                {
                    if (pixels[i].a == 255) continue;
                    pixels[i] = covered;
                    dirty = true;
                }
            }
            internal void Upload()
            {
                if (!dirty) return;
                if (!Texture)
                    Texture = new Texture2D(TileSize,TileSize,TextureFormat.RGBA32,false,true) {
                        hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
                    };
                Texture.SetPixels32(pixels);
                Texture.Apply(false,false);
                dirty = false;
            }
        }

        private readonly Dictionary<int,PreviewTile> previewTiles = new Dictionary<int,PreviewTile>();
        private int previewDabs;

        private void CoverPreviewSpan(int y, int x0, int x1)
        {
            int x = Mathf.Max(0,x0), end = Mathf.Min(screenWidth,x1);
            int tileRow = y/TileSize, columns = (screenWidth+TileSize-1)/TileSize;
            while (x < end)
            {
                int column = x/TileSize, left = column*TileSize, next = Mathf.Min(end,left+TileSize);
                int key = tileRow*columns+column;
                PreviewTile tile;
                if (!previewTiles.TryGetValue(key,out tile))
                    previewTiles.Add(key,tile = new PreviewTile(left,tileRow*TileSize));
                tile.Cover(y%TileSize,x-left,next-left);
                x = next;
            }
        }

        internal Dictionary<int,PreviewTile>.ValueCollection UpdatePreview()
        {
            if (previewDabs < dabs.Count)
            {
                Action<int,int,int> mark = CoverPreviewSpan;
                for (; previewDabs < dabs.Count; previewDabs++)
                {
                    int i = previewDabs;
                    RasterSegment(i == 0 ? dabs[0] : dabs[i-1],dabs[i],i == 0,0,screenHeight,mark);
                }
                foreach (var tile in previewTiles.Values) tile.Upload();
            }
            return previewTiles.Values;
        }

        internal void ReleasePreview()
        {
            foreach (var tile in previewTiles.Values)
                if (tile.Texture) UnityEngine.Object.Destroy(tile.Texture);
            previewTiles.Clear();
            previewDabs = 0;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private static void ConstrainBrushXrayFootprint(ModelBrushBox b)
        {
            if (b.Stroke != null) b.Stroke.MaskOutsideStroke(b.Ui,b.UiLeft,b.UiTop,b.UiWidth,b.UiHeight);
        }

    }
}
