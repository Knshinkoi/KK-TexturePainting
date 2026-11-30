using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private DragPaintSettings pendingCanvasDragPaint;

        private void CompleteCanvasDragPaint(Rect image, Rect visible, Vector2 start, Vector2 end, DragPaintSettings settings)
        {
            if (settings == null || document == null || image.width <= 0 || image.height <= 0 || Busy) return;
            EnsureWorkspaceGrowth((long)document.Width * document.Height + document.Width + document.Height);
            pendingCanvasDragPaint = settings;
            jobs.Enqueue(FinishCanvasDragPaint(document, image, visible, start, end, settings, MultiMeshPainting).GetEnumerator());
        }

        private IEnumerable<int> FinishCanvasDragPaint(TexturePaintDocument owner, Rect image, Rect visible,
            Vector2 start, Vector2 end, DragPaintSettings settings, bool grouped)
        {
            try
            {
                var coverage = new byte[checked(owner.Width * owner.Height)];
                foreach (int work in RasterCanvasDragPaint(coverage, owner, image, visible, start, end, settings.Softness))
                {
                    if (pendingCanvasDragPaint != settings || owner != document || !enabled || !active || !DragPainting) yield break;
                    yield return work;
                }
                if (pendingCanvasDragPaint != settings || owner != document || !enabled || !active || !DragPainting) yield break;
                ApplyDragPaintCoverage(new Dictionary<TexturePaintDocument, byte[]> { { owner, coverage } }, settings, grouped);
            }
            finally { if (pendingCanvasDragPaint == settings) pendingCanvasDragPaint = null; }
        }

        private static IEnumerable<int> RasterCanvasDragPaint(byte[] coverage, TexturePaintDocument owner, Rect image, Rect visible,
            Vector2 start, Vector2 end, float softness)
        {
            int width = owner.Width, height = owner.Height;
            bool click = (end - start).sqrMagnitude < 25f;
            Rect box = Rect.MinMaxRect(Mathf.Min(start.x,end.x), Mathf.Min(start.y,end.y),
                Mathf.Max(start.x,end.x), Mathf.Max(start.y,end.y));
            if (click)
            {
                if (!visible.Contains(end) || !image.Contains(end)) yield break;
                var texel = new Vector2(Mathf.Floor((end.x-image.xMin)*width/image.width)+.5f,
                    Mathf.Floor((image.yMax-end.y)*height/image.height)+.5f);
                // Reflect the sampled texel centre, including on offset mirror axes.
                for (int i = 0; i < 4; i++)
                {
                    if (((i & 1) != 0 && !owner.MirrorX) || ((i & 2) != 0 && !owner.MirrorY)) continue;
                    int x = Mathf.FloorToInt((i & 1) != 0 ? 2f*owner.MirrorU*width-texel.x : texel.x);
                    int y = Mathf.FloorToInt((i & 2) != 0 ? 2f*owner.MirrorV*height-texel.y : texel.y);
                    if (x >= 0 && x < width && y >= 0 && y < height) coverage[y*width+x] = 255;
                }
                yield break;
            }
            if (box.width <= 0) box = Rect.MinMaxRect(box.xMin-.5f,box.yMin,box.xMax+.5f,box.yMax);
            if (box.height <= 0) box = Rect.MinMaxRect(box.xMin,box.yMin-.5f,box.xMax,box.yMax+.5f);
            float xMin = Mathf.Max(box.xMin, Mathf.Max(visible.xMin,image.xMin));
            float xMax = Mathf.Min(box.xMax, Mathf.Min(visible.xMax,image.xMax));
            float yMin = Mathf.Max(box.yMin, Mathf.Max(visible.yMin,image.yMin));
            float yMax = Mathf.Min(box.yMax, Mathf.Min(visible.yMax,image.yMax));
            if (xMin >= xMax || yMin >= yMax) yield break;
            float u0 = (xMin-image.xMin)*width/image.width, u1 = (xMax-image.xMin)*width/image.width;
            float v0 = (image.yMax-yMax)*height/image.height, v1 = (image.yMax-yMin)*height/image.height;
            float axisX = 2f*owner.MirrorU*width, axisY = 2f*owner.MirrorV*height;
            var xWeight = new byte[width]; var yWeight = new byte[height];
            for (int i = 0; i < 4; i++)
            {
                bool flipX = (i & 1) != 0, flipY = (i & 2) != 0;
                if ((flipX && !owner.MirrorX) || (flipY && !owner.MirrorY)) continue;
                int left, right, bottom, top;
                if (!BrushBoxPixelRange(flipX ? axisX-u1 : u0, flipX ? axisX-u0 : u1,width,out left,out right) ||
                    !BrushBoxPixelRange(flipY ? axisY-v1 : v0, flipY ? axisY-v0 : v1,height,out bottom,out top)) continue;
                // The nearest of the four edges determines coverage. Sample each axis
                // once using the complete box, including its portion outside the viewport.
                for (int x = left; x <= right; x++)
                {
                    float px = flipX ? axisX-(x+.5f) : x+.5f;
                    if (px < u0 || px > u1) px = (u0+u1)*.5f;
                    xWeight[x] = DragPaintWeight(box,new Vector2(image.xMin+px*image.width/width,box.center.y),softness);
                }
                for (int y = bottom; y <= top; y++)
                {
                    float py = flipY ? axisY-(y+.5f) : y+.5f;
                    if (py < v0 || py > v1) py = (v0+v1)*.5f;
                    yWeight[y] = DragPaintWeight(box,new Vector2(box.center.x,image.yMax-py*image.height/height),softness);
                }
                int processed = 0;
                for (int y = bottom; y <= top; y++)
                {
                    byte wy = yWeight[y];
                    for (int x = left, p = y*width+left; x <= right; x++,p++)
                    {
                        byte w = xWeight[x] < wy ? xWeight[x] : wy;
                        if (w > coverage[p]) coverage[p] = w;
                    }
                    processed += right-left+1;
                    if (processed >= 32768) { processed = 0; yield return 1; }
                }
            }
        }
    }
}
