using System;
using System.Collections.Generic;
using System.Threading;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;
using BodyNormalBaker;

namespace ClothingFitPreview
{
    // By Claude (0.43.78): "Bake shading" adds ambient occlusion from the garment's own
    // shape as a new layer: folds, creases, the inside of pleats and places close to the
    // body or other clothes get darker. Pure math here (runs on a worker thread).
    internal static class AmbientOcclusionBake
    {
        internal sealed class Occluder
        {
            internal Vector3[] Points;
            internal int[] Triangles;
            internal bool Body;
            internal BrushSurface Tree;
            internal Vector3 Min, Max;
            internal PaintCutout Cutout; // By Claude (0.43.85): see-through parts let rays pass
        }

        // Distance where the ray enters the box (pure math, safe on the worker thread).
        private static bool Enter(Vector3 min, Vector3 max, Vector3 o, Vector3 d, out float enter)
        {
            float near = 0, far = float.MaxValue; enter = 0;
            for (int a = 0; a < 3; a++)
            {
                if (Mathf.Abs(d[a]) < 1e-12f) { if (o[a] < min[a] || o[a] > max[a]) return false; continue; }
                float t0 = (min[a] - o[a]) / d[a], t1 = (max[a] - o[a]) / d[a];
                if (t0 > t1) { float t = t0; t0 = t1; t1 = t; }
                if (t0 > near) near = t0; if (t1 < far) far = t1;
                if (near > far) return false;
            }
            enter = near; return true;
        }

        // Unity's front-face normal of a triangle (the same rule as Mesh.RecalculateNormals).
        internal static Vector3 FaceNormal(Vector3[] p, int[] t, int f)
        {
            return Vector3.Cross(p[t[f * 3 + 1]] - p[t[f * 3]], p[t[f * 3 + 2]] - p[t[f * 3]]);
        }

        // Directions spread evenly over a hemisphere around +Z, denser toward the top
        // (cosine weighted, like light falling on the surface).
        private static Vector3[] Directions(int count)
        {
            var d = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                uint bits = (uint)i;
                bits = (bits << 16) | (bits >> 16);
                bits = ((bits & 0x55555555u) << 1) | ((bits & 0xAAAAAAAAu) >> 1);
                bits = ((bits & 0x33333333u) << 2) | ((bits & 0xCCCCCCCCu) >> 2);
                bits = ((bits & 0x0F0F0F0Fu) << 4) | ((bits & 0xF0F0F0F0u) >> 4);
                bits = ((bits & 0x00FF00FFu) << 8) | ((bits & 0xFF00FF00u) >> 8);
                float u = (i + .5f) / count, v = bits * 2.3283064e-10f;
                float r = Mathf.Sqrt(u), a = v * Mathf.PI * 2;
                d[i] = new Vector3(r * Mathf.Cos(a), r * Mathf.Sin(a), Mathf.Sqrt(Mathf.Max(0, 1 - u)));
            }
            return d;
        }

        // Occlusion 0 (open) .. 1 (closed in) for every vertex the chosen faces use.
        // Vertices at the same position (UV seams) share one value so seams match.
        internal static float[] VertexOcclusion(Vector3[] positions, Vector3[] normals, int[] triangles, HashSet<int> faces,
            List<Occluder> others, float reach, int rays, Func<bool> cancel, Action<float> progress)
        {
            return VertexOcclusion(positions, normals, triangles, faces, null, others, reach, rays, cancel, progress);
        }

        // By Claude (0.43.85): ownCutout and each occluder's Cutout make see-through parts
        // (texture transparency) let the rays through, so only visible surfaces cast shade.
        internal static float[] VertexOcclusion(Vector3[] positions, Vector3[] normals, int[] triangles, HashSet<int> faces, PaintCutout ownCutout,
            List<Occluder> others, float reach, int rays, Func<bool> cancel, Action<float> progress)
        {
            return VertexOcclusion(positions, normals, triangles, faces, ownCutout, others, reach, rays, cancel, progress, null);
        }

        internal static float[] VertexOcclusion(Vector3[] positions, Vector3[] normals, int[] triangles, HashSet<int> faces, PaintCutout ownCutout,
            List<Occluder> others, float reach, int rays, Func<bool> cancel, Action<float> progress, int[] occlusionTriangles)
        {
            int n = positions.Length;
            var own = new BrushSurface(positions, occlusionTriangles ?? triangles);
            own.Cutout = ownCutout;
            if (others != null)
                foreach (var other in others)
                {
                    if (other.Tree == null) { other.Tree = new BrushSurface(other.Points, other.Triangles); other.Tree.Cutout = other.Cutout; }
                    Vector3 min = other.Points[0], max = min;
                    foreach (var point in other.Points) { min = Vector3.Min(min, point); max = Vector3.Max(max, point); }
                    other.Min = min - Vector3.one * reach; other.Max = max + Vector3.one * reach;
                }
            int[] group; bool[] used; Vector3[] normal;
            BakeSurfaceSides.WeldNormals(positions, normals, triangles, faces, out group, out used, out normal);
            var directions = Directions(rays);
            var result = new float[n];
            float start = Mathf.Max(reach * .01f, .0003f);
            // By Claude (0.50.7): the points are independent, so they are shared out over several
            // threads (the ray trees are only read). Same math per point: the same result.
            var work = new List<int>();
            for (int i = 0; i < n; i++) if (used[i] && group[i] == i) work.Add(i);
            int total = work.Count, done = 0;
            BakeParallel.For(total, delegate(int k)
            {
                int i = work[k];
                Vector3 z = normal[i];
                if (z.sqrMagnitude == 0) return;
                Vector3 x = Vector3.Cross(Mathf.Abs(z.x) < .9f ? Vector3.right : Vector3.up, z).normalized, y = Vector3.Cross(z, x);
                // A different turn per vertex hides the pattern of the fixed directions.
                float turn = (i * 0.6180339887f) % 1f * Mathf.PI * 2, c = Mathf.Cos(turn), s = Mathf.Sin(turn);
                Vector3 tx = x * c + y * s, ty = y * c - x * s;
                Vector3 origin = positions[i] + z * start;
                float occlusion = 0;
                for (int r = 0; r < rays; r++)
                {
                    Vector3 d = directions[r];
                    Vector3 dir = (tx * d.x + ty * d.y + z * d.z).normalized;
                    var ray = new Ray(origin, dir);
                    float nearest = reach;
                    BrushSurface.Hit hit;
                    if (own.Raycast(ray, nearest, out hit) && hit.Distance < nearest) nearest = hit.Distance; // By Claude (0.50.7): search only within reach
                    if (others != null)
                        foreach (var other in others)
                        {
                            float enter;
                            if (!Enter(other.Min, other.Max, origin, dir, out enter) || enter > nearest) continue;
                            if (!other.Tree.Raycast(ray, nearest, out hit) || hit.Distance >= nearest) continue;
                            // From inside the body (clothing sunk into the skin) it is not shade.
                            if (other.Body && Vector3.Dot(FaceNormal(other.Points, other.Triangles, hit.Face), dir) > 0) continue;
                            nearest = hit.Distance;
                        }
                    if (nearest < reach) occlusion += 1 - nearest / reach;
                }
                result[i] = occlusion / rays;
                int now = Interlocked.Increment(ref done);
                if (progress != null && (now & 63) == 0) progress((float)now / Math.Max(1, total));
            }, cancel);
            for (int i = 0; i < n; i++) result[i] = result[group[i]];
            return result;
        }

        internal static int Mod(int value, int size) { int m = value % size; return m < 0 ? m + size : m; }

        // Paints the vertex values into a w x h texture through the UVs (scale/offset as the
        // material uses them). Unreached pixels are -1. Overlapping UVs keep the darker value.
        internal static float[] Rasterize(Vector2[] uv, int[] triangles, HashSet<int> faces, float[] vertex, int w, int h,
            Vector2 scale, Vector2 offset, bool repeat)
        {
            return RasterizeSamples(uv, triangles, faces, vertex, w, h, scale, offset, repeat, null, null);
        }

        internal delegate float TexelSample(int face, int a, int b, int c, Vector3 barycentric);
        internal delegate float TexelWeight(int face, int x, int y);

        internal static float[] RasterizeSamples(Vector2[] uv, int[] triangles, HashSet<int> faces, float[] vertex, int w, int h,
            Vector2 scale, Vector2 offset, bool repeat, TexelSample sample, Func<bool> cancel)
        {
            return RasterizeWeightedSamples(uv, triangles, faces, vertex, w, h, scale, offset, repeat, sample, cancel, null);
        }

        internal static float[] RasterizeWeightedSamples(Vector2[] uv, int[] triangles, HashSet<int> faces, float[] vertex, int w, int h,
            Vector2 scale, Vector2 offset, bool repeat, TexelSample sample, Func<bool> cancel, TexelWeight texelWeight)
        {
            return RasterizeCore(uv, triangles, faces, vertex, w, h, scale, offset, repeat, sample, cancel, texelWeight, null, null);
        }

        internal static float[] RasterizeVisibleSamples(Vector2[] uv, int[] triangles, HashSet<int> faces, float[] vertex, int w, int h,
            Vector2 scale, Vector2 offset, bool repeat, TexelSample sample, Func<bool> cancel, BakeVisibleEdges.Surface receiver, byte[] visibility)
        {
            return RasterizeCore(uv, triangles, faces, vertex, w, h, scale, offset, repeat, sample, cancel, null, receiver, visibility);
        }

        private static float[] RasterizeCore(Vector2[] uv, int[] triangles, HashSet<int> faces, float[] vertex, int w, int h,
            Vector2 scale, Vector2 offset, bool repeat, TexelSample sample, Func<bool> cancel, TexelWeight texelWeight,
            BakeVisibleEdges.Surface receiver, byte[] visibility)
        {
            var image = new float[w * h];
            for (int i = 0; i < image.Length; i++) image[i] = -1;
            if (sample == null && receiver == null && visibility == null)
            { RasterizeRows(uv, triangles, faces, vertex, w, h, scale, offset, repeat, null, cancel, image, 0, h, texelWeight, null, null); return image; }
            // By Claude (0.50.7): per-pixel samplers (Gloss, Tapered ink) run on several threads, each
            // on its own strip of texture rows (no two threads write the same pixel). The samplers
            // only read their data. Faces keep their order inside each strip: the same result.
            int strip = BakeParallel.Strip(h), strips = (h + strip - 1) / strip;
            BakeParallel.For(strips, 1, delegate(int s)
            {
                RasterizeRows(uv, triangles, faces, vertex, w, h, scale, offset, repeat, sample, cancel, image, s * strip, Math.Min(h, (s + 1) * strip), texelWeight, receiver, visibility);
            }, cancel);
            return image;
        }

        private static void RasterizeRows(Vector2[] uv, int[] triangles, HashSet<int> faces, float[] vertex, int w, int h,
            Vector2 scale, Vector2 offset, bool repeat, TexelSample sample, Func<bool> cancel, float[] image, int rowStart, int rowEnd, TexelWeight texelWeight,
            BakeVisibleEdges.Surface receiver, byte[] visibility)
        {
            int faceCount = triangles.Length / 3;
            for (int f = 0; f < faceCount; f++)
            {
                if ((f & 63) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                if (faces != null && !faces.Contains(f)) continue;
                int ia = triangles[f * 3], ib = triangles[f * 3 + 1], ic = triangles[f * 3 + 2];
                Vector2 a = Pixel(uv[ia], scale, offset, w, h), b = Pixel(uv[ib], scale, offset, w, h), c = Pixel(uv[ic], scale, offset, w, h);
                float area = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
                if (Mathf.Abs(area) < 1e-12f || float.IsNaN(area) || float.IsInfinity(area)) continue;
                int x0 = Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x))), x1 = Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)));
                int y0 = Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y))), y1 = Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y)));
                if ((long)(x1 - x0) * (y1 - y0) > 4L * w * h) continue;
                if (!repeat) { x0 = Math.Max(x0, 0); y0 = Math.Max(y0, rowStart); x1 = Math.Min(x1, w); y1 = Math.Min(y1, rowEnd); }
                if (y0 >= y1 || x0 >= x1) continue;
                float va = sample == null ? vertex[ia] : 0, vb = sample == null ? vertex[ib] : 0, vc = sample == null ? vertex[ic] : 0;
                float e = -1e-4f * Mathf.Abs(area);
                for (int y = y0; y < y1; y++)
                {
                    int row = Mod(y, h);
                    if (row < rowStart || row >= rowEnd) continue;
                    for (int x = x0; x < x1; x++)
                    {
                        float px = x + .5f, py = y + .5f;
                        float wa = (b.x - px) * (c.y - py) - (b.y - py) * (c.x - px);
                        float wb = (c.x - px) * (a.y - py) - (c.y - py) * (a.x - px);
                        float wc = area - wa - wb;
                        if (area < 0) { wa = -wa; wb = -wb; wc = -wc; }
                        if (wa < e || wb < e || wc < e) continue;
                        int col = repeat ? Mod(x, w) : x;
                        float weight = texelWeight == null ? 1f : texelWeight(f, col, row);
                        if (weight <= 0f) continue;
                        float sum = wa + wb + wc;
                        int at = row * w + col;
                        if (visibility != null)
                        {
                            if (receiver != null && !BakeVisibleEdges.Visible(receiver, ia, ib, ic, new Vector3(wa / sum, wb / sum, wc / sum)))
                            {
                                if (visibility[at] == 0) visibility[at] = 1;
                                continue;
                            }
                            // Where UVs overlap, a solid receiver wins. Padding
                            // can still extend into gutters beyond the islands.
                            visibility[at] = 2;
                        }
                        float value = sample == null ? (va * wa + vb * wb + vc * wc) / sum :
                            sample(f, ia, ib, ic, new Vector3(wa / sum, wb / sum, wc / sum));
                        if (value >= 0 && weight < 1f) value *= weight;
                        if (value > image[at]) image[at] = value;
                    }
                }
            }
        }

        internal static Vector2 Pixel(Vector2 uv, Vector2 scale, Vector2 offset, int w, int h)
        {
            Vector2 t = Vector2.Scale(uv, scale) + offset;
            return new Vector2(t.x * w, t.y * h);
        }

        // Spreads the edge values outward a few pixels (so texture filtering at UV seams
        // does not pick up the unshaded background), then softens inside the painted area.
        internal static void Finish(float[] image, int w, int h, int padding, int soften)
        {
            FinishCancellable(image, w, h, padding, soften, null);
        }

        internal static void FinishCancellable(float[] image, int w, int h, int padding, int soften, Func<bool> cancel)
        {
            FinishVisible(image, w, h, padding, soften, cancel, null);
        }

        internal static void FinishVisible(float[] image, int w, int h, int padding, int soften, Func<bool> cancel, byte[] visibility)
        {
            if (cancel != null && cancel()) throw new OperationCanceledException();
            var next = padding > 0 ? (float[])image.Clone() : null;
            for (int step = 0; step < padding; step++)
            {
                if (cancel != null && cancel()) throw new OperationCanceledException();
                bool any = false;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int p = y * w + x;
                        if (image[p] >= 0 || (visibility != null && visibility[p] == 1)) continue;
                        float sum = 0; int count = 0;
                        if (x > 0 && image[p - 1] >= 0) { sum += image[p - 1]; count++; }
                        if (x + 1 < w && image[p + 1] >= 0) { sum += image[p + 1]; count++; }
                        if (y > 0 && image[p - w] >= 0) { sum += image[p - w]; count++; }
                        if (y + 1 < h && image[p + w] >= 0) { sum += image[p + w]; count++; }
                        if (count > 0) { next[p] = sum / count; any = true; }
                    }
                Array.Copy(next, image, image.Length);
                if (!any) break;
            }
            if (soften <= 0) return;
            // Box blur twice in each direction (close to a Gaussian), weighted by the painted area.
            var value = new float[image.Length]; var weight = new float[image.Length];
            for (int i = 0; i < image.Length; i++) if (image[i] >= 0) { value[i] = image[i]; weight[i] = 1; }
            for (int pass = 0; pass < 2; pass++)
            {
                if (cancel != null && cancel()) throw new OperationCanceledException();
                Box(value, w, h, soften, true); Box(weight, w, h, soften, true);
                Box(value, w, h, soften, false); Box(weight, w, h, soften, false);
            }
            for (int i = 0; i < image.Length; i++) if (image[i] >= 0 && weight[i] > 1e-6f) image[i] = Math.Max(0f, value[i] / weight[i]); // float drift must not mark a pixel unset
        }

        private static void Box(float[] data, int w, int h, int r, bool horizontal)
        {
            if (!horizontal) { BoxColumns(data, w, h, r); return; } // By Claude (0.50.7)
            int length = horizontal ? w : h, lines = horizontal ? h : w, stride = horizontal ? 1 : w;
            var line = new float[length];
            for (int l = 0; l < lines; l++)
            {
                int start = horizontal ? l * w : l;
                for (int i = 0; i < length; i++) line[i] = data[start + i * stride];
                float sum = 0; int count = 0;
                for (int i = 0; i < Math.Min(r, length); i++) { sum += line[i]; count++; }
                for (int i = 0; i < length; i++)
                {
                    int add = i + r, remove = i - r - 1;
                    if (add < length) { sum += line[add]; count++; }
                    if (remove >= 0) { sum -= line[remove]; count--; }
                    data[start + i * stride] = sum / count;
                }
            }
        }

        // By Claude (0.50.7): the vertical box blur, walking rows instead of columns (a column walk
        // jumps a whole texture row per step and was most of the Soften time). Each column keeps
        // its running sum; the original rows that leave the window are kept in a small ring.
        // Same additions in the same order as the column walk, so the result is identical.
        private static void BoxColumns(float[] data, int w, int h, int r)
        {
            var sum = new float[w]; var ring = new float[(r + 1) * w];
            int count = 0;
            for (int y = 0; y < Math.Min(r, h); y++) { int o = y * w; for (int x = 0; x < w; x++) sum[x] += data[o + x]; count++; }
            for (int y = 0; y < h; y++)
            {
                int add = y + r, remove = y - r - 1;
                if (add < h) { int o = add * w; for (int x = 0; x < w; x++) sum[x] += data[o + x]; count++; }
                if (remove >= 0) { int o = remove % (r + 1) * w; for (int x = 0; x < w; x++) sum[x] -= ring[o + x]; count--; }
                int row = y * w;
                Array.Copy(data, row, ring, y % (r + 1) * w, w);
                for (int x = 0; x < w; x++) data[row + x] = sum[x] / count;
            }
        }

        // Layer tiles: the shade color at coverage = occlusion x strength in red, green
        // and blue; transparency is never changed.
        internal static Dictionary<int, byte[]> Tiles(float[] image, int w, int h, Color32 color, float strength, Func<int, int, bool> allows)
        {
            return ColorTiles(image, w, h, color, color, false, strength, allows);
        }

        // By Claude (0.50.244): only the alpha channel, set to see-through where the image has strength (pattern Cut out).
        internal static Dictionary<int, byte[]> CutoutTiles(float[] image, int w, int h, float strength, Func<int, int, bool> allows)
        {
            int size = TexturePaintDocument.TileSize, columns = (w + size - 1) / size;
            var tiles = new Dictionary<int, byte[]>();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float o = image[y * w + x];
                    if (!(o > 0)) continue;
                    int cover = Mathf.Clamp(Mathf.RoundToInt(o * strength * 255), 0, 255);
                    if (cover == 0 || (allows != null && !allows(x, y))) continue;
                    int key = y / size * columns + x / size;
                    byte[] tile;
                    if (!tiles.TryGetValue(key, out tile)) tiles[key] = tile = new byte[TexturePaintDocument.TileBytes];
                    int at = (y % size * size + x % size) * 8;
                    tile[at + 3] = 0; tile[at + 7] = (byte)cover; // color coverage stays 0: colors are kept
                }
            return tiles;
        }

        internal static Dictionary<int, byte[]> GradientTiles(float[] image, int w, int h, Color32 first, Color32 last, float strength, Func<int, int, bool> allows)
        {
            return ColorTiles(image, w, h, first, last, true, strength, allows);
        }

        private static Dictionary<int, byte[]> ColorTiles(float[] image, int w, int h, Color32 first, Color32 last, bool gradient, float strength, Func<int, int, bool> allows)
        {
            int size = TexturePaintDocument.TileSize, columns = (w + size - 1) / size;
            var tiles = new Dictionary<int, byte[]>();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float o = image[y * w + x];
                    if (o < 0 || (!gradient && o == 0)) continue;
                    int cover = Mathf.Clamp(Mathf.RoundToInt((gradient ? 1f : o) * strength * 255), 0, 255);
                    if (cover == 0 || (allows != null && !allows(x, y))) continue;
                    int key = y / size * columns + x / size;
                    byte[] tile;
                    if (!tiles.TryGetValue(key, out tile)) tiles[key] = tile = new byte[TexturePaintDocument.TileBytes];
                    int at = (y % size * size + x % size) * 8;
                    Color32 color = gradient ? Color32.Lerp(first, last, o) : first;
                    tile[at] = color.r; tile[at + 1] = color.g; tile[at + 2] = color.b; tile[at + 3] = 255;
                    tile[at + 4] = tile[at + 5] = tile[at + 6] = (byte)cover;
                }
            return tiles;
        }
    }
}
