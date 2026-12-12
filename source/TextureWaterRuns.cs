using System;
using System.Collections.Generic;
using UnityEngine;
using BodyNormalBaker;

namespace ClothingFitPreview
{
    // By Claude (0.50.248): Water runs (user plan): drips and water runs that flow down the garment
    // with gravity in the current pose, baked into a normal map and, if wanted, as red on the Detail
    // mask (its red channel makes those parts glossy). Plain maths here, so it can be tested outside
    // the game: tracing the runs over the mesh, then turning them into heights per texture pixel.
    internal static class TextureWaterRuns
    {
        internal struct Settings
        {
            internal int Seed, Count;
            internal float Length, Width, Wiggle, Drop; // metres, metres, 0..1, drop radius in widths
        }

        internal sealed class Run
        {
            internal readonly List<Vector3> Points = new List<Vector3>();
            internal readonly List<float> Widths = new List<float>();
            internal float DropRadius;
        }

        private sealed class Random32
        {
            private uint state;
            internal Random32(int seed) { state = (uint)seed * 747796405u + 2891336453u; if (state == 0) state = 1; }
            internal float Next() { state ^= state << 13; state ^= state >> 17; state ^= state << 5; return (state >> 8) * (1f / 16777216f); }
        }

        internal static Vector3 FaceNormal(Vector3[] p, int[] t, int face)
        {
            return Vector3.Cross(p[t[face * 3 + 1]] - p[t[face * 3]], p[t[face * 3 + 2]] - p[t[face * 3]]).normalized;
        }

        // Runs start at random spots (by area) of the allowed faces and walk down the surface: each step
        // goes along gravity flattened onto the cloth, then is put back on the mesh by a short ray. A run
        // stops at its length, where the cloth turns under (the water drips off), where it is nearly level
        // (the water stays), or past an open edge.
        internal static List<Run> Trace(Vector3[] positions, int[] triangles, HashSet<int> faces, Vector3 up, Settings s, Func<bool> cancel)
        {
            var runs = new List<Run>();
            int faceCount = triangles.Length / 3;
            if (faceCount == 0 || s.Count <= 0 || !(s.Length > 0) || !(s.Width > 0)) return runs;
            var mesh = new MeshData { Positions = new V3[positions.Length], Triangles = triangles };
            for (int i = 0; i < positions.Length; i++) mesh.Positions[i] = new V3(positions[i].x, positions[i].y, positions[i].z);
            var index = new BodyNormalProjection.BodyIndex(mesh, cancel);
            var area = new List<float>(); var ids = new List<int>(); float total = 0;
            for (int f = 0; f < faceCount; f++)
            {
                if (faces != null && !faces.Contains(f)) continue;
                float a = Vector3.Cross(positions[triangles[f * 3 + 1]] - positions[triangles[f * 3]], positions[triangles[f * 3 + 2]] - positions[triangles[f * 3]]).magnitude * .5f;
                if (!(a > 0)) continue;
                total += a; area.Add(total); ids.Add(f);
            }
            if (ids.Count == 0) return runs;
            var random = new Random32(s.Seed);
            up = up.normalized;
            float step = Mathf.Max(.0005f, s.Width * .75f);
            var stack = new int[64];
            for (int r = 0; r < s.Count; r++)
            {
                if ((r & 15) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                float pick = random.Next() * total;
                int lo = 0, hi = area.Count - 1;
                while (lo < hi) { int mid = (lo + hi) / 2; if (area[mid] < pick) lo = mid + 1; else hi = mid; }
                int face = ids[lo];
                float u = random.Next(), v = random.Next();
                if (u + v > 1) { u = 1 - u; v = 1 - v; }
                Vector3 a0 = positions[triangles[face * 3]], b0 = positions[triangles[face * 3 + 1]], c0 = positions[triangles[face * 3 + 2]];
                Vector3 p = a0 + (b0 - a0) * u + (c0 - a0) * v, n = FaceNormal(positions, triangles, face);
                var run = new Run();
                float length = s.Length * (.45f + .55f * random.Next()), width = s.Width * (.7f + .6f * random.Next());
                float angle = 0, travelled = 0;
                run.Points.Add(p); run.Widths.Add(width);
                while (travelled < length)
                {
                    if (Vector3.Dot(n, up) < -.35f) break; // the cloth turns under: the water drips off
                    Vector3 down = -up - n * Vector3.Dot(-up, n);
                    if (down.magnitude < .12f) break; // nearly level: the water stays
                    down.Normalize();
                    angle = Mathf.Clamp(angle + (random.Next() - .5f) * .9f * s.Wiggle, -1.1f * s.Wiggle, 1.1f * s.Wiggle);
                    Vector3 side = Vector3.Cross(n, down);
                    Vector3 dir = down * Mathf.Cos(angle) + side * Mathf.Sin(angle);
                    Vector3 q = p + dir * step + n * (step * 2);
                    BodyNormalProjection.RayHit hit;
                    if (!index.Raycast(new V3(q.x, q.y, q.z), new V3(-n.x, -n.y, -n.z), step * 4, stack, out hit)) break; // past an open edge
                    Vector3 next = q - n * hit.Distance;
                    Vector3 nn = FaceNormal(positions, triangles, hit.Triangle);
                    if (Vector3.Dot(nn, n) < 0) nn = -nn;
                    if (Vector3.Dot(nn, n) < .2f) break; // a sharp fold: stop rather than jump to another layer
                    travelled += (next - p).magnitude;
                    p = next; n = nn;
                    float t = Mathf.Clamp01(travelled / length);
                    run.Points.Add(p); run.Widths.Add(width * (.55f + .45f * t)); // thinner behind, fuller at the drop
                }
                run.DropRadius = run.Points.Count > 1 ? width * Mathf.Max(1f, s.Drop) * .5f : width * Mathf.Max(1f, s.Drop) * .4f;
                runs.Add(run);
            }
            return runs;
        }

        private struct Piece { internal Vector3 A, B, Center; internal float WidthA, WidthB, Radius; internal bool Drop; }

        // Heights (0 = none, about 1 on a run, more on a drop) and coverage for every texture pixel the
        // faces cover, from the runs in 3D: so runs carry on across the texture's seams.
        internal static void Rasterize(List<Run> runs, float nominalWidth, Vector3[] positions, int[] triangles, Vector2[] uv, Vector2 scale, Vector2 offset,
            bool repeat, PaintCutout cutout, int w, int h, float[] height, byte[] cover, Func<bool> cancel)
        {
            RasterizeLimited(runs, nominalWidth, positions, triangles, uv, scale, offset, repeat, cutout, w, h, height, cover, cancel, null, null);
        }

        internal static void RasterizeLimited(List<Run> runs, float nominalWidth, Vector3[] positions, int[] triangles, Vector2[] uv, Vector2 scale, Vector2 offset,
            bool repeat, PaintCutout cutout, int w, int h, float[] height, byte[] cover, Func<bool> cancel, byte[] faceArea, Func<Vector2, bool> normalAllows)
        {
            var pieces = new List<Piece>();
            float reach = 0;
            foreach (var run in runs)
            {
                for (int i = 1; i < run.Points.Count; i++)
                {
                    var piece = new Piece { A = run.Points[i - 1], B = run.Points[i], WidthA = run.Widths[i - 1] * .5f, WidthB = run.Widths[i] * .5f };
                    pieces.Add(piece); reach = Mathf.Max(reach, Mathf.Max(piece.WidthA, piece.WidthB));
                }
                if (run.Points.Count > 0)
                {
                    pieces.Add(new Piece { Center = run.Points[run.Points.Count - 1], Radius = run.DropRadius, Drop = true });
                    reach = Mathf.Max(reach, run.DropRadius);
                }
            }
            if (pieces.Count == 0) return;
            float cell = Mathf.Max(.002f, reach * 2);
            var grid = new Dictionary<long, List<int>>();
            for (int i = 0; i < pieces.Count; i++)
            {
                Vector3 min, max;
                if (pieces[i].Drop) { min = pieces[i].Center - Vector3.one * pieces[i].Radius; max = pieces[i].Center + Vector3.one * pieces[i].Radius; }
                else { float r = Mathf.Max(pieces[i].WidthA, pieces[i].WidthB); min = Vector3.Min(pieces[i].A, pieces[i].B) - Vector3.one * r; max = Vector3.Max(pieces[i].A, pieces[i].B) + Vector3.one * r; }
                for (int x = Mathf.FloorToInt(min.x / cell); x <= Mathf.FloorToInt(max.x / cell); x++)
                    for (int y = Mathf.FloorToInt(min.y / cell); y <= Mathf.FloorToInt(max.y / cell); y++)
                        for (int z = Mathf.FloorToInt(min.z / cell); z <= Mathf.FloorToInt(max.z / cell); z++)
                        {
                            long key = Key(x, y, z);
                            List<int> list;
                            if (!grid.TryGetValue(key, out list)) grid[key] = list = new List<int>();
                            list.Add(i);
                        }
            }
            float unit = Mathf.Max(1e-5f, nominalWidth * .5f);
            // Each worker owns complete rows, including all repeated/overlapping
            // triangles in their original order. One bit per strip avoids
            // reprocessing the full mesh and duplicating the height buffer.
            int strips = Math.Min(32, Math.Min(BakeParallel.Threads * 4, 1 + (int)((long)w * h / 32768)));
            int rows = (h + strips - 1) / strips;
            var bands = new uint[triangles.Length / 3];
            for (int face = 0; face < bands.Length; face++)
            {
                if ((face & 255) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                int i = face * 3;
                float a = uv[triangles[i]].y * scale.y + offset.y;
                float b = uv[triangles[i + 1]].y * scale.y + offset.y;
                float c = uv[triangles[i + 2]].y * scale.y + offset.y;
                float lo = Mathf.Min(a, Mathf.Min(b, c)), hi = Mathf.Max(a, Mathf.Max(b, c));
                if (float.IsNaN(lo) || float.IsInfinity(hi - lo)) continue;
                int shift = repeat ? Mathf.FloorToInt(lo) : 0;
                if (repeat && Mathf.FloorToInt(hi) != shift) { bands[face] = uint.MaxValue; continue; }
                int y0 = Mathf.Max(0, Mathf.FloorToInt((lo - shift) * h)), y1 = Mathf.Min(h, Mathf.CeilToInt((hi - shift) * h));
                if (y1 > y0) bands[face] = (uint.MaxValue << (y0 / rows)) & (uint.MaxValue >> (31 - (y1 - 1) / rows));
            }
            BakeParallel.For(strips, 1, delegate(int strip)
            {
                int first = strip * rows;
                if (first < h) RasterStrip(first, Math.Min(first + rows, h), bands, 1u << strip, pieces, grid, cell, unit,
                    positions, triangles, uv, scale, offset, repeat, cutout, w, h, height, cover, cancel, faceArea, normalAllows);
            }, cancel);
        }

        private static void RasterStrip(int first, int end, uint[] bands, uint band, List<Piece> pieces,
            Dictionary<long, List<int>> grid, float cell, float unit, Vector3[] positions, int[] triangles, Vector2[] uv,
            Vector2 scale, Vector2 offset, bool repeat, PaintCutout cutout, int w, int h, float[] height, byte[] cover, Func<bool> cancel,
            byte[] faceArea, Func<Vector2, bool> normalAllows)
        {
            long lastCell = -1; // packed keys only use the low 63 bits
            List<int> near = null;
            for (int f = 0; f + 2 < triangles.Length; f += 3)
            {
                if ((f & 255) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                if ((bands[f / 3] & band) == 0) continue;
                int a = triangles[f], b = triangles[f + 1], c = triangles[f + 2];
                Vector2 p = Vector2.Scale(uv[a], scale) + offset, q = Vector2.Scale(uv[b], scale) + offset, r = Vector2.Scale(uv[c], scale) + offset;
                float areaUv = (q.x - p.x) * (r.y - p.y) - (q.y - p.y) * (r.x - p.x);
                if (!(Math.Abs(areaUv) >= 1e-14f)) continue;
                float left = Mathf.Min(p.x, Mathf.Min(q.x, r.x)), right = Mathf.Max(p.x, Mathf.Max(q.x, r.x));
                float low = Mathf.Min(p.y, Mathf.Min(q.y, r.y)), high = Mathf.Max(p.y, Mathf.Max(q.y, r.y));
                if (float.IsNaN(left) || float.IsNaN(low) || float.IsInfinity(right - left) || float.IsInfinity(high - low)) continue;
                int tx0 = repeat ? Mathf.FloorToInt(left) : 0, tx1 = repeat ? Mathf.FloorToInt(right) : 0;
                int ty0 = repeat ? Mathf.FloorToInt(low) : 0, ty1 = repeat ? Mathf.FloorToInt(high) : 0;
                if ((long)(tx1 - tx0 + 1) * (ty1 - ty0 + 1) > 64) continue;
                for (int ty = ty0; ty <= ty1; ty++)
                    for (int tx = tx0; tx <= tx1; tx++)
                    {
                        int x0 = Mathf.Max(0, Mathf.FloorToInt((left - tx) * w)), x1 = Mathf.Min(w, Mathf.CeilToInt((right - tx) * w));
                        int y0 = Mathf.Max(first, Mathf.FloorToInt((low - ty) * h)), y1 = Mathf.Min(end, Mathf.CeilToInt((high - ty) * h));
                        for (int y = y0; y < y1; y++)
                        {
                            float py = (y + .5f) / h + ty;
                            for (int x = x0; x < x1; x++)
                            {
                                float px = (x + .5f) / w + tx;
                                float v = ((px - p.x) * (r.y - p.y) - (py - p.y) * (r.x - p.x)) / areaUv;
                                float u2 = ((q.x - p.x) * (py - p.y) - (q.y - p.y) * (px - p.x)) / areaUv;
                                if (v < -1e-6f || u2 < -1e-6f || v + u2 > 1 + 1e-6f) continue;
                                if (faceArea != null) faceArea[y * w + x] = 255;
                                // Keep Unity's vector operations and their rounding at narrow droplet edges.
                                Vector3 point = positions[a] * (1 - v - u2) + positions[b] * v + positions[c] * u2;
                                long key = Key(Mathf.FloorToInt(point.x / cell), Mathf.FloorToInt(point.y / cell), Mathf.FloorToInt(point.z / cell));
                                if (key != lastCell)
                                {
                                    grid.TryGetValue(key, out near);
                                    lastCell = key;
                                }
                                if (near == null) continue;
                                float best = 0;
                                foreach (int i in near)
                                {
                                    var piece = pieces[i];
                                    float dist, radius, lift;
                                    if (piece.Drop) { dist = (point - piece.Center).magnitude; radius = piece.Radius; lift = 1.35f; }
                                    else
                                    {
                                        Vector3 ab = piece.B - piece.A; float len2 = ab.sqrMagnitude;
                                        float t = len2 > 0 ? Mathf.Clamp01(Vector3.Dot(point - piece.A, ab) / len2) : 0;
                                        dist = (point - (piece.A + ab * t)).magnitude; radius = Mathf.Lerp(piece.WidthA, piece.WidthB, t); lift = 1f;
                                    }
                                    if (dist >= radius || radius <= 0) continue;
                                    float k = dist / radius;
                                    float value = Mathf.Sqrt(1 - k * k) * radius / unit * lift; // a rounded bead of water
                                    if (value > best) best = value;
                                }
                                if (best <= 0 || (cutout != null && !cutout.IsVisible(a, b, c, v, u2))) continue;
                                // The gloss mask can have a different size and mapping. Sample
                                // the selected area in the normal map at this point on the mesh.
                                if (normalAllows != null && !normalAllows(uv[a] * (1 - v - u2) + uv[b] * v + uv[c] * u2)) continue;
                                int at = y * w + x;
                                if (height != null && best > height[at]) height[at] = best;
                                if (cover == null) continue;
                                int c255 = Mathf.Clamp(Mathf.RoundToInt(Mathf.Min(1f, best * 2.5f) * 255f), 0, 255);
                                if (c255 > cover[at]) cover[at] = (byte)c255;
                            }
                        }
                    }
            }
        }

        private static long Key(int x, int y, int z) { unchecked { return (long)(((ulong)(uint)(x & 0x1FFFFF) << 42) | ((ulong)(uint)(y & 0x1FFFFF) << 21) | (ulong)(uint)(z & 0x1FFFFF)); } }

        // Slopes from the heights (texture space), added to the normals below: the runs stand out.
        internal static Dictionary<int, byte[]> NormalTiles(float[] height, byte[] below, int w, int h, float depth, bool linear)
        {
            return NormalTilesLimited(height, below, w, h, depth, linear, null, null);
        }

        internal static Dictionary<int, byte[]> NormalTilesLimited(float[] height, byte[] below, int w, int h, float depth, bool linear, byte[] area, byte[] faceArea)
        {
            int size = TexturePaintDocument.TileSize, columns = (w + size - 1) / size;
            // Write one tile row at a time. Never resize a shared dictionary
            // from workers. Keep only the tiles that received a visible slope.
            int rows = (h + size - 1) / size;
            var data = new byte[columns * rows][];
            BakeParallel.For(rows, (long)w * h < 256 * 1024 ? rows : 1, delegate(int row)
            {
                NormalRows(height, below, w, h, depth, linear, columns, data, row, area, faceArea);
            }, null);
            var tiles = new Dictionary<int, byte[]>();
            for (int i = 0; i < data.Length; i++)
                if (data[i] != null) tiles.Add(i, data[i]);
            return tiles;
        }

        private static void NormalRows(float[] height, byte[] below, int w, int h, float depth, bool linear, int columns, byte[][] data, int row,
            byte[] area, byte[] faceArea)
        {
            const int size = TexturePaintDocument.TileSize;
            int end = Math.Min(h, (row + 1) * size);
            for (int y = row * size; y < end; y++)
                for (int x = 0; x < w; x++)
                {
                    int p = y * w + x;
                    float here = height[p];
                    float l = x > 0 ? height[p - 1] : here, r = x + 1 < w ? height[p + 1] : here;
                    float d = y > 0 ? height[p - w] : here, u = y + 1 < h ? height[p + w] : here;
                    if (here <= 0 && l <= 0 && r <= 0 && d <= 0 && u <= 0) continue;
                    if ((area != null && area[p] == 0) || (faceArea != null && faceArea[p] == 0)) continue;
                    float sx = (r - l) * .5f * depth, sy = (u - d) * .5f * depth;
                    if (Mathf.Abs(sx) < 1e-4f && Mathf.Abs(sy) < 1e-4f) continue;
                    Color32 normal = NormalPaintMath.AddSlope(below, p * 4, -sx, -sy, linear);
                    int key = row * columns + x / size;
                    byte[] tile = data[key];
                    if (tile == null) data[key] = tile = new byte[TexturePaintDocument.TileBytes];
                    int at = (y % size * size + x % size) * 8;
                    tile[at + 1] = normal.g; tile[at + 3] = normal.a; tile[at + 5] = 255; tile[at + 7] = 255;
                }
        }

        // Red on the Detail mask where the water is (its red channel makes those parts glossy).
        internal static Dictionary<int, byte[]> RedTiles(byte[] cover, int w, int h, float strength)
        {
            int size = TexturePaintDocument.TileSize, columns = (w + size - 1) / size;
            var tiles = new Dictionary<int, byte[]>();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    byte coverage = cover[y * w + x];
                    if (coverage == 0) continue;
                    int amount = Mathf.Clamp(Mathf.RoundToInt(coverage * strength), 0, 255);
                    if (amount == 0) continue;
                    int key = y / size * columns + x / size;
                    byte[] tile;
                    if (!tiles.TryGetValue(key, out tile)) tiles[key] = tile = new byte[TexturePaintDocument.TileBytes];
                    int at = (y % size * size + x % size) * 8;
                    tile[at] = 255; tile[at + 4] = (byte)amount;
                }
            return tiles;
        }
    }
}
