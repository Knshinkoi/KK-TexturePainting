using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static class UvIslandRoomLayout
    {
        internal sealed class Surface
        {
            internal readonly Vector2[] Uv;
            internal readonly int[] Triangles;

            internal Surface(Vector2[] uv, int[] triangles) { Uv = uv; Triangles = triangles; }
        }

        // Project a triangle through the sampler's edge rule. Clipping before
        // wrapping also keeps an edge at exactly 1 on the correct side.
        internal static void ProjectTriangle(Vector2 a, Vector2 b, Vector2 c, bool repeat, Action<Vector2,Vector2,Vector2> emit)
        {
            float left=Math.Min(a.x,Math.Min(b.x,c.x)), right=Math.Max(a.x,Math.Max(b.x,c.x));
            float low=Math.Min(a.y,Math.Min(b.y,c.y)), high=Math.Max(a.y,Math.Max(b.y,c.y));
            if(left>=0 && low>=0 && right<=1 && high<=1) { emit(a,b,c); return; }
            int x0=Mathf.FloorToInt(left), x1=Math.Max(x0,Mathf.CeilToInt(right)-1);
            int y0=Mathf.FloorToInt(low), y1=Math.Max(y0,Mathf.CeilToInt(high)-1);
            if(!repeat)
            {
                x0=Mathf.Clamp(x0,-1,1); x1=Mathf.Clamp(x1,-1,1);
                y0=Mathf.Clamp(y0,-1,1); y1=Mathf.Clamp(y1,-1,1);
            }
            // Bound work on heavily tiled triangles. Conservatively reserve the tile.
            if(((long)x1-x0+1)*((long)y1-y0+1)>64)
            {
                emit(Vector2.zero,Vector2.right,Vector2.one);
                emit(Vector2.zero,Vector2.one,Vector2.up);
                return;
            }
            var polygon=new List<Vector2>(8);
            var scratch=new List<Vector2>(8);
            for(int y=y0;y<=y1;y++)
            for(int x=x0;x<=x1;x++)
            {
                polygon.Clear(); polygon.Add(a); polygon.Add(b); polygon.Add(c);
                if(repeat || x>=0) ClipTileEdge(ref polygon,ref scratch,0,x,true);
                if(repeat || x<=0) ClipTileEdge(ref polygon,ref scratch,0,x+1,false);
                if(repeat || y>=0) ClipTileEdge(ref polygon,ref scratch,1,y,true);
                if(repeat || y<=0) ClipTileEdge(ref polygon,ref scratch,1,y+1,false);
                var shift=repeat ? new Vector2(x,y) : Vector2.zero;
                for(int i=0;i<polygon.Count;i++)
                {
                    var p=polygon[i]-shift;
                    polygon[i]=new Vector2(Mathf.Clamp01(p.x),Mathf.Clamp01(p.y));
                }
                for(int i=2;i<polygon.Count;i++) emit(polygon[0],polygon[i-1],polygon[i]);
            }
        }

        private static void ClipTileEdge(ref List<Vector2> polygon,ref List<Vector2> scratch,int axis,float edge,bool lower)
        {
            if(polygon.Count==0) return;
            scratch.Clear();
            var prev=polygon[polygon.Count-1];
            bool wasInside=lower ? prev[axis]>=edge : prev[axis]<=edge;
            foreach(var p in polygon)
            {
                bool inside=lower ? p[axis]>=edge : p[axis]<=edge;
                if(inside!=wasInside)
                {
                    var hit=prev+(p-prev)*((edge-prev[axis])/(p[axis]-prev[axis]));
                    hit[axis]=edge;
                    scratch.Add(hit);
                }
                if(inside) scratch.Add(p);
                prev=p; wasInside=inside;
            }
            var swap=polygon; polygon=scratch; scratch=swap;
        }

        internal static Surface SampledSurface(Vector2[] uv,int[] faces,bool repeat)
        {
            var vertices=new List<Vector2>();
            var indices=new List<int>();
            Action<Vector2,Vector2,Vector2> add=delegate(Vector2 a,Vector2 b,Vector2 c)
            {
                vertices.Add(a); vertices.Add(b); vertices.Add(c);
            };
            for(int i=0;i<faces.Length;i+=3)
                ProjectTriangle(uv[faces[i]],uv[faces[i+1]],uv[faces[i+2]],repeat,add);
            for(int i=0;i<vertices.Count;i++) indices.Add(i);
            return new Surface(vertices.ToArray(),indices.ToArray());
        }

        internal sealed class Plan
        {
            internal readonly int Width, Height;
            internal readonly bool Expands;
            internal readonly Vector2 Shift;
            private readonly Vector2 oldImageScale;
            private readonly int oldWidth;

            internal Plan(int oldWidth, int oldHeight, int width, int height, Vector2 shift)
            {
                this.oldWidth = oldWidth;
                Width = width; Height = height; Expands = width != oldWidth || height != oldHeight;
                Shift = shift;
                oldImageScale = new Vector2((float)oldWidth / width, (float)oldHeight / height);
            }

            internal int WidthFor(int currentWidth)
            {
                long scaled = (long)currentWidth * Width;
                if (currentWidth <= 0 || scaled % oldWidth != 0 || scaled / oldWidth > 4096)
                    throw new InvalidOperationException("The texture cannot use this atlas width on a whole-pixel grid.");
                return (int)(scaled / oldWidth);
            }

            internal Vector2 Map(Vector2 uv, bool selected)
            {
                return Vector2.Scale(selected ? uv + Shift : uv, oldImageScale);
            }
        }

        // The moved-UV copy paints a perimeter around its island. Leave room for that
        // perimeter and for the existing island's own filtering/padding texels.
        private const int Margin = UvTextureCopy.Padding + 4;

        internal static bool TryPlan(int width, int height, int gridWidth, int gridHeight,
            Vector2[] selectedUv, int[] selectedTriangles, IList<Surface> occupied, int maxOutputWidth, int minAddedWidth,
            out Plan plan, out string reason)
        {
            plan = null;
            reason = null;
            if (width <= 0 || height <= 0 || width > 4096 || height > 4096 ||
                gridWidth <= 0 || gridHeight <= 0 || width % gridWidth != 0 || height % gridHeight != 0)
            { reason = "The textures do not have a usable common pixel grid."; return false; }
            if (occupied == null)
            { reason = "The other UV islands are unavailable."; return false; }

            var selection = new Surface(selectedUv, selectedTriangles);
            if (!Valid(selection) || selectedTriangles.Length == 0)
            { reason = "Select a UV island entirely inside the texture."; return false; }
            foreach (Surface owner in occupied)
                if (!Valid(owner))
                { reason = "A mesh using this texture has missing UVs or samples outside the image."; return false; }

            // A move of one grid cell is a whole number of pixels on every affected
            // map. Occupancy includes the original island even if it has no twin.
            var raster = new Raster(gridWidth, gridHeight);
            var bounds = new Footprint(gridHeight);
            bool hasArea = Rasterize(selection, raster, bounds);
            if (!hasArea)
            { reason = "This island has no UV area. Spread its collapsed UVs first."; return false; }
            foreach (Surface owner in occupied) Rasterize(owner, raster, null);

            int dx, dy;
            if (raster.FindRectangle(bounds, out dx, out dy) || raster.FindIsland(bounds, out dx, out dy))
            {
                plan = new Plan(width, height, width, height, new Vector2((float)dx / gridWidth, (float)dy / gridHeight));
                return true;
            }

            // Search across the old right edge so a partially empty strip can
            // contribute room. The GCD grid keeps every destination map pixel-aligned.
            int step = width / gridWidth;
            int maxCells = Math.Min(4096, maxOutputWidth) / step;
            int minExtraCells = (int)((Math.Max(1L, minAddedWidth) + step - 1) / step);
            int cells;
            if (raster.FindRightExtension(bounds, maxCells, minExtraCells, out dx, out dy, out cells))
            {
                plan = new Plan(width, height, cells * step, height, new Vector2((float)dx / gridWidth, (float)dy / gridHeight));
                return true;
            }
            reason = "No safe spot was found at the island's current detail within the available texture width.";
            return false;
        }

        private static bool Valid(Surface surface)
        {
            if (surface == null || surface.Uv == null || surface.Triangles == null || surface.Triangles.Length % 3 != 0) return false;
            foreach (int index in surface.Triangles)
            {
                if ((uint)index >= (uint)surface.Uv.Length) return false;
                Vector2 p = surface.Uv[index];
                // The affirmative comparison also rejects NaN.
                if (!(p.x >= 0 && p.x <= 1 && p.y >= 0 && p.y <= 1)) return false;
            }
            return true;
        }

        // Row bounds are conservative: any triangle touching a pixel cell counts,
        // including a thin triangle or a UV point with no pixel center inside it.
        private static bool Rasterize(Surface surface, Raster raster, Footprint footprint)
        {
            bool hasArea = false;
            var corners = new Vector2[3];
            for (int i = 0; i < surface.Triangles.Length; i += 3)
            {
                for (int k = 0; k < 3; k++)
                {
                    Vector2 p = surface.Uv[surface.Triangles[i + k]];
                    corners[k] = new Vector2(p.x * raster.Width, p.y * raster.Height);
                }
                Vector2 a = corners[0], b = corners[1], c = corners[2];
                if (((double)b.x - a.x) * (c.y - a.y) != ((double)c.x - a.x) * (b.y - a.y)) hasArea = true;
                int first = Cell(Math.Min(a.y, Math.Min(b.y, c.y)), raster.Height);
                int last = Cell(Math.Max(a.y, Math.Max(b.y, c.y)), raster.Height);
                for (int y = first; y <= last; y++)
                {
                    double left = double.PositiveInfinity, right = double.NegativeInfinity;
                    IncludeEdge(a, b, y, ref left, ref right);
                    IncludeEdge(b, c, y, ref left, ref right);
                    IncludeEdge(c, a, y, ref left, ref right);
                    if (left > right) continue;
                    int lo = Cell(left, raster.Width), hi = Cell(right, raster.Width);
                    raster.Mark(y, lo, hi);
                    if (footprint != null) footprint.Include(y, lo, hi);
                }
            }
            return hasArea;
        }

        private static int Cell(double p, int cells) { return Math.Max(0, Math.Min(cells - 1, (int)Math.Floor(p))); }

        private static void IncludeEdge(Vector2 a, Vector2 b, int y, ref double left, ref double right)
        {
            if (a.y > b.y) { Vector2 tmp = a; a = b; b = tmp; }
            if (b.y < y || a.y > y + 1) return;
            double x0 = a.x, x1 = b.x;
            if (a.y < y || b.y > y + 1)
            {
                double slope = ((double)b.x - a.x) / ((double)b.y - a.y);
                if (a.y < y) x0 = a.x + (y - (double)a.y) * slope;
                if (b.y > y + 1) x1 = a.x + (y + 1 - (double)a.y) * slope;
            }
            left = Math.Min(left, Math.Min(x0, x1));
            right = Math.Max(right, Math.Max(x0, x1));
        }

        internal sealed class Footprint
        {
            internal int Left = int.MaxValue, Right = -1, Bottom = int.MaxValue, Top = -1;
            internal readonly int[] Min, Max;
            internal Footprint(int height)
            {
                Min = new int[height]; Max = new int[height];
                for (int y = 0; y < height; y++) { Min[y] = int.MaxValue; Max[y] = -1; }
            }
            internal void Include(int y, int lo, int hi)
            {
                Min[y] = Math.Min(Min[y], lo); Max[y] = Math.Max(Max[y], hi);
                Left = Math.Min(Left, lo); Right = Math.Max(Right, hi);
                Bottom = Math.Min(Bottom, y); Top = Math.Max(Top, y);
            }
        }

        internal sealed class Raster
        {
            internal readonly int Width, Height;
            private readonly int wordsPerRow;
            private readonly uint[] bits;

            internal Raster(int width, int height)
            {
                Width = width; Height = height;
                wordsPerRow = (width + 31) / 32;
                bits = new uint[wordsPerRow * height];
            }

            internal void Mark(int y, int lo, int hi)
            {
                int start = y * wordsPerRow + (lo >> 5), end = y * wordsPerRow + (hi >> 5);
                uint first = uint.MaxValue << (lo & 31), last = uint.MaxValue >> (31 - (hi & 31));
                if (start == end) { bits[start] |= first & last; return; }
                bits[start] |= first;
                for (int i = start + 1; i < end; i++) bits[i] = uint.MaxValue;
                bits[end] |= last;
            }

            internal bool Contains(int x,int y) { return (bits[y*wordsPerRow+(x>>5)] & (1u<<(x&31)))!=0; }

            private readonly Surface singleTriangle=new Surface(new Vector2[3],new[]{0,1,2});
            internal void MarkTriangle(Vector2 a,Vector2 b,Vector2 c)
            {
                singleTriangle.Uv[0]=a; singleTriangle.Uv[1]=b; singleTriangle.Uv[2]=c;
                Rasterize(singleTriangle,this,null);
            }

            internal bool FindRectangle(Footprint shape, out int dx, out int dy)
            {
                dx = dy = 0;
                int w = shape.Right - shape.Left + 1 + 2 * Margin, h = shape.Top - shape.Bottom + 1 + 2 * Margin;
                if (w > Width || h > Height) return false;
                var clear = new int[Width];
                for (int y = 0; y < Height; y++)
                {
                    int run = 0, row = y * wordsPerRow;
                    for (int x = 0; x < Width; x++)
                    {
                        clear[x] = (bits[row + (x >> 5)] & (1u << (x & 31))) == 0 ? clear[x] + 1 : 0;
                        run = clear[x] >= h ? run + 1 : 0;
                        if (run < w) continue;
                        dx = x - w + 1 + Margin - shape.Left; dy = y - h + 1 + Margin - shape.Bottom;
                        return true;
                    }
                }
                return false;
            }

            internal bool FindIsland(Footprint shape, out int dx, out int dy)
            {
                dx = dy = 0;
                int left = shape.Left - Margin, right = shape.Right + Margin;
                int low = shape.Bottom - Margin, high = shape.Top + Margin;
                if (right - left >= Width || high - low >= Height) return false;
                // FindRectangle already proved whether a rectangular footprint fits.
                int firstNarrow = shape.Bottom;
                while (firstNarrow <= shape.Top && shape.Min[firstNarrow] == shape.Left && shape.Max[firstNarrow] == shape.Right)
                    firstNarrow++;
                if (firstNarrow > shape.Top) return false;
                // Follow the silhouette row by row when the bounding rectangle does not fit.
                var profile = PaddedRows(shape);
                int witness = 0;
                for (dy = -low; dy + high < Height; dy++)
                    if (FindRowPlacement(profile, low + dy, -left, Width - 1 - right, ref witness, out dx))
                        return true;
                return false;
            }

            private static Footprint PaddedRows(Footprint shape)
            {
                int first = shape.Bottom - Margin;
                var profile = new Footprint(shape.Top + Margin - first + 1);
                for (int y = shape.Bottom; y <= shape.Top; y++)
                    if (shape.Max[y] >= 0)
                        for (int yy = y - Margin; yy <= y + Margin; yy++)
                            profile.Include(yy - first, shape.Min[y] - Margin, shape.Max[y] + Margin);
                return profile;
            }

            internal bool FindRightExtension(Footprint shape, int limit, int minExtraCells, out int dx, out int dy, out int cells)
            {
                dx = dy = cells = 0;
                if (limit < Width) return false;

                var profile = PaddedRows(shape);
                int firstY = shape.Bottom - Margin, lastY = shape.Top + Margin;
                // The usual in-canvas search reserves margins on all four sides.
                // A piece touching a vertical wrap/clamp edge may keep its original
                // Y; protect its wrapped gutter on the opposite side as well.
                bool crossesY = firstY < 0 || lastY >= Height;
                int firstX = -profile.Left;
                int lastX = Width - 1 - profile.Right;
                int witness = 0;
                if (crossesY && FindRowPlacement(profile, firstY, firstX, lastX, ref witness, out dx))
                { cells = Width; return true; }
                if (limit - Width < minExtraCells) return false;

                // At least one padded cell lies in the new strip. A shift that
                // puts the entire footprint past the old edge is always sufficient.
                firstX = Math.Max(firstX, Width - profile.Right);
                lastX = Math.Min(Width - profile.Left, limit - 1 - profile.Right);
                if (firstX > lastX) return false;
                int best = lastX + 1;
                int optimal = Width + minExtraCells - 1 - profile.Right;
                // Prefer the original Y, then the closest Y, for equal widths.
                // Other vertical moves must fit both their gutters inside the canvas.
                int lowY = -firstY, highY = Height - 1 - lastY;
                int furthest = Math.Max(0, Math.Max(-lowY, highY));
                for (int distance = 0; distance <= furthest; distance++)
                {
                    for (int sign = 1; sign >= -1; sign -= 2)
                    {
                        int shiftY = sign * distance;
                        if ((distance == 0 && sign < 0) ||
                            (distance != 0 && (shiftY < lowY || shiftY > highY))) continue;
                        int shiftX;
                        if (!FindRowPlacement(profile, firstY + shiftY, firstX, best - 1, ref witness, out shiftX)) continue;
                        best = shiftX; dy = shiftY;
                        // At this width all sampler guards just fit. A closer fit
                        // inside the old edge cannot shorten the new canvas.
                        if (best <= optimal) { dx = best; cells = Width + minExtraCells; return true; }
                    }
                }
                if (best > lastX) return false;
                dx = best;
                cells = profile.Right + dx + 1;
                return true;
            }

            private bool FindRowPlacement(Footprint profile, int firstY, int firstX, int lastX, ref int witness, out int dx)
            {
                for (dx = firstX; dx <= lastX;)
                {
                    int next = dx;
                    // Start with the row that blocked the previous translation.
                    // Continue around the entire footprint before accepting a fit.
                    int row = witness;
                    for (int count = 0; count < profile.Min.Length; count++, row++)
                    {
                        if (row == profile.Min.Length) row = 0;
                        int left = profile.Min[row];
                        if (profile.Max[row] < left || left + dx >= Width) continue;
                        int y = firstY + row;
                        if ((uint)y >= (uint)Height) { y %= Height; if (y < 0) y += Height; }
                        int end = BlockedEnd(y, left + dx, Math.Min(Width - 1, profile.Max[row] + dx));
                        if (end < 0) continue;
                        // Every position until this row's left edge passes the same
                        // occupied run also overlaps it, so none must be revisited.
                        witness = row;
                        next = end + 1 - left;
                        break;
                    }
                    if (next == dx) return true;
                    dx = next;
                }
                return false;
            }

            private int BlockedEnd(int y, int lo, int hi)
            {
                int row = y * wordsPerRow, last = hi >> 5;
                for (int word = lo >> 5; word <= last; word++)
                {
                    uint mask = bits[row + word];
                    if (word == lo >> 5) mask &= uint.MaxValue << (lo & 31);
                    if (word == last) mask &= uint.MaxValue >> (31 - (hi & 31));
                    if (mask == 0) continue;
                    int x = word * 32;
                    while ((mask & 1u) == 0) { mask >>= 1; x++; }
                    int current = x >> 5;
                    uint empty = ~bits[row + current] & (uint.MaxValue << (x & 31));
                    while (empty == 0 && ++current < wordsPerRow) empty = ~bits[row + current];
                    if (empty == 0) return Width - 1;
                    int firstEmpty = current * 32;
                    while ((empty & 1u) == 0) { empty >>= 1; firstEmpty++; }
                    return firstEmpty - 1;
                }
                return -1;
            }
        }
    }
}
