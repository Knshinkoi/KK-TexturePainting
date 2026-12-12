using System;
using System.Collections.Generic;
using BodyNormalBaker;

namespace ClothingFitPreview
{
    // Posed tangent frames and inward-ray index from the Clothing Fit projection baker.
    internal sealed partial class BodyNormalProjection
    {
        private struct Frame { public V3 Normal, Tangent; public float Handedness; }
        private static Frame GetFrame(MeshData mesh, int a, int b, int c, V3 bary, int uvChannel)
        {
            V3 edge1 = mesh.Positions[b] - mesh.Positions[a], edge2 = mesh.Positions[c] - mesh.Positions[a];
            V3 normal = mesh.Normals != null && mesh.Normals.Length == mesh.Positions.Length
                ? Interpolate(mesh.Normals, a, b, c, bary) : V3.Cross(edge1, edge2);
            if (normal.LengthSquared < 1e-20f) normal = V3.Cross(edge1, edge2);
            normal = normal.Normalized;
            V3 tangent;
            float hand;
            if (uvChannel == 0 && mesh.Tangents != null && mesh.Tangents.Length == mesh.Positions.Length && mesh.Handedness != null && mesh.Handedness.Length == mesh.Positions.Length)
            {
                tangent = Interpolate(mesh.Tangents, a, b, c, bary);
                tangent = tangent - normal * V3.Dot(normal, tangent);
                hand = mesh.Handedness[a] * bary.X + mesh.Handedness[b] * bary.Y + mesh.Handedness[c] * bary.Z;
                if (tangent.LengthSquared > 1e-20f && Math.Abs(hand) > 1e-5f)
                    return new Frame { Normal = normal, Tangent = tangent.Normalized, Handedness = hand < 0 ? -1 : 1 };
            }
            V2[] uv = uvChannel == 0 ? mesh.UV0 : mesh.UV1;
            V2 duv1 = uv[b] - uv[a], duv2 = uv[c] - uv[a];
            float determinant = Cross(duv1, duv2);
            if (Math.Abs(determinant) < 1e-12f)
                return new Frame();
            tangent = (edge1 * duv2.Y - edge2 * duv1.Y) / determinant;
            V3 bitangent = (edge2 * duv1.X - edge1 * duv2.X) / determinant;
            tangent = (tangent - normal * V3.Dot(normal, tangent)).Normalized;
            if (tangent.LengthSquared < 1e-20f) return new Frame();
            hand = V3.Dot(V3.Cross(normal, tangent), bitangent) < 0 ? -1 : 1;
            return new Frame { Normal = normal, Tangent = tangent, Handedness = hand };
        }

        private static V3 Interpolate(V3[] values, int a, int b, int c, V3 bary) { return values[a] * bary.X + values[b] * bary.Y + values[c] * bary.Z; }
        private static float Cross(V2 a, V2 b) { return a.X * b.Y - a.Y * b.X; }
        private static V3 Minimum(V3 a, V3 b) { return new V3(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z)); }
        private static V3 Maximum(V3 a, V3 b) { return new V3(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z)); }
        private static void CheckCancel(Func<bool> cancelled) { if (cancelled != null && cancelled()) throw new OperationCanceledException("The normal-map bake was cancelled."); }
        internal struct RayHit { public int Triangle; public float Distance; public V3 Barycentric; }
        private struct Node { public V3 Min, Max; public int Left, Right, Start, Count; }
        internal sealed class BodyIndex
        {
            private readonly MeshData mesh;
            private readonly int[] triangleIds;
            private readonly Node[] nodes;
            private int nodeCount;
            private readonly V3[] minima, maxima, centers;
            private readonly Func<bool> cancelled;
            internal int TriangleCount { get { return triangleIds.Length; } }
            internal int StackSize { get { return 64; } }
            internal BodyIndex(MeshData source, Func<bool> cancel)
            {
                mesh = source; cancelled = cancel;
                int count = source.Triangles.Length / 3;
                minima = new V3[count]; maxima = new V3[count]; centers = new V3[count];
                List<int> valid = new List<int>();
                for (int i = 0; i < count; i++)
                {
                    if ((i & 1023) == 0) CheckCancel(cancelled);
                    V3 a = mesh.Positions[mesh.Triangles[i * 3]], b = mesh.Positions[mesh.Triangles[i * 3 + 1]], c = mesh.Positions[mesh.Triangles[i * 3 + 2]];
                    if (V3.Cross(b - a, c - a).LengthSquared < 1e-20f) continue;
                    minima[i] = Minimum(a, Minimum(b, c)); maxima[i] = Maximum(a, Maximum(b, c)); centers[i] = (a + b + c) / 3;
                    valid.Add(i);
                }
                triangleIds = valid.ToArray();
                // Median splitting stops at eight triangles per leaf. Allocate the
                // complete tree for that depth once, then test boxes by reference.
                int leaves = 1;
                while (leaves < (triangleIds.Length + 7) / 8) leaves *= 2;
                nodes = new Node[leaves * 2 - 1];
                if (triangleIds.Length != 0) Build(0, triangleIds.Length);
            }
            private int Build(int start, int count)
            {
                CheckCancel(cancelled);
                V3 min = minima[triangleIds[start]], max = maxima[triangleIds[start]], cmin = centers[triangleIds[start]], cmax = cmin;
                for (int i = start + 1; i < start + count; i++)
                { int t = triangleIds[i]; min = Minimum(min, minima[t]); max = Maximum(max, maxima[t]); cmin = Minimum(cmin, centers[t]); cmax = Maximum(cmax, centers[t]); }
                int index = nodeCount++;
                Node node = new Node { Min = min, Max = max, Start = start, Count = count, Left = -1, Right = -1 };
                nodes[index] = node;
                if (count > 8)
                {
                    V3 extent = cmax - cmin;
                    int axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
                    Array.Sort(triangleIds, start, count, new CenterComparer(centers, axis));
                    int half = count / 2;
                    node.Left = Build(start, half); node.Right = Build(start + half, count - half); node.Count = 0;
                    nodes[index] = node;
                }
                return index;
            }
            internal bool Raycast(V3 origin, V3 direction, float maximum, int[] stack, out RayHit result)
            {
                result = new RayHit { Triangle = -1, Distance = maximum };
                if (nodeCount == 0) return false;
                int pending = 1; stack[0] = 0;
                while (pending != 0)
                {
                    int at = stack[--pending];
                    if (!BoxHit(ref nodes[at], ref origin, ref direction, result.Distance)) continue;
                    Node node = nodes[at];
                    if (node.Count == 0) { stack[pending++] = node.Right; stack[pending++] = node.Left; continue; }
                    for (int i = node.Start; i < node.Start + node.Count; i++)
                    {
                        int triangle = triangleIds[i]; float distance; V3 bary;
                        if (TriangleHit(triangle, origin, direction, result.Distance, out distance, out bary))
                        {
                            if (distance == result.Distance && result.Triangle >= 0 && triangle > result.Triangle) continue;
                            result = new RayHit { Triangle = triangle, Distance = distance, Barycentric = bary };
                        }
                    }
                }
                return result.Triangle >= 0;
            }
            private bool TriangleHit(int triangle, V3 origin, V3 direction, float maximum, out float distance, out V3 bary)
            {
                distance = 0; bary = new V3();
                V3 a = mesh.Positions[mesh.Triangles[triangle * 3]], b = mesh.Positions[mesh.Triangles[triangle * 3 + 1]], c = mesh.Positions[mesh.Triangles[triangle * 3 + 2]];
                V3 e1 = b - a, e2 = c - a, h = V3.Cross(direction, e2);
                double determinant = V3.Dot(e1, h);
                if (Math.Abs(determinant) < 1e-14) return false;
                double inverse = 1.0 / determinant;
                V3 s = origin - a;
                double u = V3.Dot(s, h) * inverse;
                if (u < -1e-6 || u > 1.000001) return false;
                V3 q = V3.Cross(s, e1);
                double v = V3.Dot(direction, q) * inverse;
                if (v < -1e-6 || u + v > 1.000001) return false;
                double t = V3.Dot(e2, q) * inverse;
                if (t < -1e-7 || t > maximum) return false;
                distance = (float)Math.Max(0, t); bary = new V3((float)(1 - u - v), (float)u, (float)v); return true;
            }
            private static bool BoxHit(ref Node node, ref V3 origin, ref V3 direction, float maximum)
            {
                float low = 0, high = maximum;
                return Slab(node.Min.X, node.Max.X, origin.X, direction.X, ref low, ref high)
                    && Slab(node.Min.Y, node.Max.Y, origin.Y, direction.Y, ref low, ref high)
                    && Slab(node.Min.Z, node.Max.Z, origin.Z, direction.Z, ref low, ref high);
            }
            private static bool Slab(float min, float max, float origin, float direction, ref float low, ref float high)
            {
                if (Math.Abs(direction) < 1e-12f) return origin >= min - 1e-7f && origin <= max + 1e-7f;
                float a = (min - origin) / direction, b = (max - origin) / direction;
                if (a > b) { float swap = a; a = b; b = swap; }
                if (a > low) low = a;
                if (b < high) high = b;
                return low <= high + 1e-7f;
            }
            private sealed class CenterComparer : IComparer<int>
            {
                private readonly V3[] centers;
                private readonly int axis;
                internal CenterComparer(V3[] values, int dimension) { centers = values; axis = dimension; }
                public int Compare(int a, int b)
                {
                    V3 ca = centers[a], cb = centers[b];
                    float aa = axis == 0 ? ca.X : axis == 1 ? ca.Y : ca.Z, bb = axis == 0 ? cb.X : axis == 1 ? cb.Y : cb.Z;
                    int order = aa.CompareTo(bb); return order == 0 ? a.CompareTo(b) : order;
                }
            }
        }
    }
}
