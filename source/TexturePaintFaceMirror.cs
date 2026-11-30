using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.49.2): the face on the other side of the 3D mirror. A face's mirror is the face
    // (on any of the given meshes) whose middle is nearest to this face's middle reflected through
    // the mirror plane, and no further from it than a third of this face's longest edge. Faces are
    // found through a grid of face middles, so a box selection of many faces stays quick.
    internal sealed class FaceMirrorLookup
    {
        private readonly List<Vector3[]> centers = new List<Vector3[]>();
        private readonly List<float[]> sizes = new List<float[]>();
        private readonly Dictionary<long, List<long>> grid = new Dictionary<long, List<long>>();
        private readonly float cell;

        // One entry per mesh: world positions and triangle indices.
        internal FaceMirrorLookup(IList<Vector3[]> positions, IList<int[]> triangles)
        {
            double total = 0; int count = 0;
            for (int m = 0; m < positions.Count; m++)
            {
                Vector3[] p = positions[m]; int[] t = triangles[m];
                int faces = p == null || t == null ? 0 : t.Length / 3;
                var c = new Vector3[faces]; var s = new float[faces];
                for (int f = 0; f < faces; f++)
                {
                    Vector3 a = p[t[f * 3]], b = p[t[f * 3 + 1]], d = p[t[f * 3 + 2]];
                    c[f] = (a + b + d) / 3f;
                    s[f] = Mathf.Sqrt(Mathf.Max((a - b).sqrMagnitude, Mathf.Max((b - d).sqrMagnitude, (d - a).sqrMagnitude)));
                    total += s[f]; count++;
                }
                centers.Add(c); sizes.Add(s);
            }
            cell = count == 0 ? 1f : Mathf.Max(1e-6f, (float)(total / count));
            for (int m = 0; m < centers.Count; m++)
                for (int f = 0; f < centers[m].Length; f++)
                {
                    long key = Key(centers[m][f]); List<long> list;
                    if (!grid.TryGetValue(key, out list)) grid.Add(key, list = new List<long>(2));
                    list.Add(((long)m << 32) | (long)(uint)f);
                }
        }

        private long Key(Vector3 p) { return Key(Mathf.FloorToInt(p.x / cell), Mathf.FloorToInt(p.y / cell), Mathf.FloorToInt(p.z / cell)); }
        private static long Key(int x, int y, int z) { return (long)(((ulong)(uint)(x & 0x1fffff) << 42) | ((ulong)(uint)(y & 0x1fffff) << 21) | (ulong)(uint)(z & 0x1fffff)); }

        internal bool Find(int mesh, int face, Vector3 origin, Vector3 normal, out int otherMesh, out int otherFace)
        {
            otherMesh = otherFace = -1;
            if (mesh < 0 || mesh >= centers.Count || face < 0 || face >= centers[mesh].Length) return false;
            Vector3 c = centers[mesh][face];
            Vector3 target = c - 2 * Vector3.Dot(c - origin, normal) * normal;
            float limit = sizes[mesh][face] / 3f, best = limit * limit;
            int reach = Mathf.Max(1, Mathf.CeilToInt(limit / cell));
            int cx = Mathf.FloorToInt(target.x / cell), cy = Mathf.FloorToInt(target.y / cell), cz = Mathf.FloorToInt(target.z / cell);
            for (int x = cx - reach; x <= cx + reach; x++)
                for (int y = cy - reach; y <= cy + reach; y++)
                    for (int z = cz - reach; z <= cz + reach; z++)
                    {
                        List<long> list;
                        if (!grid.TryGetValue(Key(x, y, z), out list)) continue;
                        foreach (long entry in list)
                        {
                            int m = (int)(entry >> 32), f = (int)(entry & 0xffffffffL);
                            float d = (centers[m][f] - target).sqrMagnitude;
                            if (d <= best) { best = d; otherMesh = m; otherFace = f; }
                        }
                    }
            return otherFace >= 0;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        // Include mirrored hits before the selection is applied. Island mode
        // then expands each hit using that face's own mesh and UV channel.
        private void AppendMirroredFaceSelectionHits(List<TexturePaintSurface> meshes, List<long> hits)
        {
            if (!showMirror || !PaintRoot || hits.Count == 0 || meshes.Count == 0) return;
            var positions = new List<Vector3[]>(); var triangles = new List<int[]>();
            foreach (var s in meshes) { positions.Add(s.Positions); triangles.Add(s.Triangles); }
            var lookup = new FaceMirrorLookup(positions, triangles);
            Vector3 origin = MirrorOrigin, normal = MirrorNormal;
            int pickedCount = hits.Count;
            for (int i = 0; i < pickedCount; i++)
            {
                long hit = hits[i];
                int otherMesh, otherFace;
                if (!lookup.Find((int)(hit >> 32), (int)(hit & 0xffffffffL), origin, normal, out otherMesh, out otherFace)) continue;
                hits.Add(((long)otherMesh << 32) | (uint)otherFace);
            }
        }
    }
}
