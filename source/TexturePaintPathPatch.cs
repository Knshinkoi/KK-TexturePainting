using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Two limbs can be on the same renderer and even on the same connected mesh.
    // Walk shared edges only inside the neighbourhood of this pair of anchors.
    internal sealed class TexturePaintPathPatch
    {
        private readonly HashSet<int> faces = new HashSet<int>();
        private readonly List<int> queue = new List<int>();

        internal bool Contains(int face) { return faces.Contains(face); }

        internal bool CanReach(TexturePaintSurface owner, TexturePaintSurface.Hit from, TexturePaintSurface.Hit to)
        {
            if (from.Face == to.Face) return true;
            var topology = owner.GetWrapTopology();
            for (int e = 0; e < 3; e++)
                if (topology.Neighbours[from.Face, e] == to.Face) return true;
            Collect(owner, from.Face, from.Point, to.Point, to.Face, topology);
            return Contains(to.Face);
        }

        internal void Collect(TexturePaintSurface owner, int seed, Vector3 start, Vector3 end, int stopAt = -1, TexturePaintWrapTopology topology = null)
        {
            faces.Clear();
            queue.Clear();
            if (topology == null) topology = owner.GetWrapTopology();
            Vector3 center = (start + end) * .5f;
            float radius = Mathf.Max((end - start).magnitude * .8f, .000025f);
            float radiusSquared = radius * radius;
            faces.Add(seed);
            queue.Add(seed);
            for (int i = 0; i < queue.Count; i++)
            {
                int face = queue[i];
                for (int edge = 0; edge < 3; edge++)
                {
                    int next = topology.Neighbours[face, edge];
                    if (next < 0 || faces.Contains(next)) continue;
                    Vector3 a = owner.Positions[owner.Triangles[3 * face + edge]];
                    Vector3 ab = owner.Positions[owner.Triangles[3 * face + (edge + 1) % 3]] - a;
                    float t = Mathf.Clamp01(Vector3.Dot(center - a, ab) / Mathf.Max(1e-20f, ab.sqrMagnitude));
                    if ((center - (a + ab * t)).sqrMagnitude > radiusSquared) continue;
                    faces.Add(next);
                    if (next == stopAt) return;
                    queue.Add(next);
                }
            }
        }
    }

    internal sealed partial class TexturePaintSurface
    {
        internal void FindPathSample(TexturePaintPathPatch patch, Vector3 world, Vector3 outward, TexturePaintSurface fromSurface, Hit previous, TexturePaintPathPatch travel,
            float reach, List<int> scratch, ref float best, ref bool bestUnder, ref TexturePaintSurface owner, ref Hit hit)
        {
            Surface.QuerySphere(world, reach, scratch);
            var topology = GetWrapTopology();
            foreach (int face in scratch)
            {
                if (!patch.Contains(face)) continue;
                int a = Triangles[3 * face], b = Triangles[3 * face + 1], c = Triangles[3 * face + 2];
                Vector3 normal = topology.Normals[face];
                if (normal.sqrMagnitude < .5f) continue;
                float dot = Vector3.Dot(normal, outward);
                Vector3 point = world, bary = Vector3.zero;
                bool under = Mathf.Abs(dot) > .0001f;
                if (under)
                {
                    point += outward * (Vector3.Dot(normal, Positions[a] - world) / dot);
                    bary = Barycentric(point, Positions[a], Positions[b], Positions[c]);
                    under = bary.x >= -.00001f && bary.y >= -.00001f && bary.z >= -.00001f &&
                        (point - world).sqrMagnitude <= reach * reach;
                }
                if (!under)
                {
                    if (bestUnder) continue;
                    point = Closest(world, Positions[a], Positions[b], Positions[c]);
                    if ((point - world).sqrMagnitude > reach * reach) continue;
                    bary = Barycentric(point, Positions[a], Positions[b], Positions[c]);
                }
                if (Surface.Cutout != null && !Surface.Cutout.IsVisible(a, b, c, bary.y, bary.z)) continue;
                // Follow the preceding sample through a fold. Off the projected line, seek
                // the guide itself, so the path can advance past an open fabric edge.
                float score = under ? (point - previous.Point).sqrMagnitude : (point - world).sqrMagnitude;
                if (under == bestUnder && score >= best) continue;
                if (fromSurface == this && !travel.CanReach(this, previous, new Hit { Point = point, Face = face })) continue;
                best = score;
                bestUnder = under;
                owner = this;
                hit = new Hit { Point = point, Normal = dot < 0 ? -normal : normal, Face = face,
                    UV = UV[a] * bary.x + UV[b] * bary.y + UV[c] * bary.z };
            }
        }
    }
}
