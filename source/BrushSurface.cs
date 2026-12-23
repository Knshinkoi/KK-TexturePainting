using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Private CPU picking data. It never creates colliders or modifies a game mesh.
    // Topology is built once; a pose refresh only copies positions and refits bounds.
    internal sealed class BrushSurface
    {
        private const double PointTolerance = 0.000001;
        private const double PointToleranceSquared = PointTolerance * PointTolerance;
        private const int LeafSize = 8;
        private readonly Vector3[] positions;
        private readonly int[] triangles;
        private readonly int[] order;
        private readonly Node[] nodes;
        private int nodeCount;
        private readonly int root;
        internal int Revision { get; private set; }
        // The skinned body used for picking can sit slightly ahead of flush clothing.
        // By Claude (0.41.11): adjustable from the painting panel.
        internal const float DefaultBodyContactDistance = 0.0015f;
        internal static float BodyContactDistance = DefaultBodyContactDistance;
        // By Claude (0.41.14): the same allowance for every other mesh (unticked
        // clothing and the other checked meshes being painted).
        internal const float DefaultMeshContactDistance = 0.0015f;
        internal static float MeshContactDistance = DefaultMeshContactDistance;
        private bool uncheckedBodyContact;
        internal bool UncheckedBodyContact
        {
            get { return uncheckedBodyContact; }
            set
            {
                if (uncheckedBodyContact == value) return;
                uncheckedBodyContact = value;
                unchecked { Revision++; }
            }
        }
        // By Claude (0.43.39): same answer as "nearest hit < threshold", but stops at
        // the first visible hit before the threshold and never searches the parts of
        // the mesh behind the painted point (on tight clothing, most of the body).
        internal bool BlocksUncheckedPaint(Ray ray, float limit)
        {
            float threshold = limit - (uncheckedBodyContact ? BodyContactDistance : MeshContactDistance);
            Vector3 origin = ray.origin, direction = ray.direction;
            if (root < 0 || !Finite(origin) || !Finite(direction) || !(threshold > 0)) return false;
            RayData data = new RayData { Ox = origin.x, Oy = origin.y, Oz = origin.z, Dx = direction.x, Dy = direction.y, Dz = direction.z };
            if (data.Dx * data.Dx + data.Dy * data.Dy + data.Dz * data.Dz == 0) return false;
            return AnyHitBefore(root, data, threshold);
        }
        private bool AnyHitBefore(int index, RayData ray, float threshold)
        {
            Node node = nodes[index];
            double entry;
            if (!IntersectsBounds(node, ray, threshold, out entry)) return false;
            if (node.Count > 0)
            {
                for (int i = node.Start; i < node.Start + node.Count; i++)
                {
                    double distance;
                    if (IntersectsTriangle(order[i], ray, threshold, out distance) && (float)distance < threshold) return true;
                }
                return false;
            }
            return AnyHitBefore(node.Left, ray, threshold) || AnyHitBefore(node.Right, ray, threshold);
        }
        private PaintCutout cutout;
        internal PaintCutout Cutout
        {
            get { return cutout; }
            set
            {
                if (ReferenceEquals(cutout,value)) return;
                cutout = value;
                unchecked { Revision++; }
            }
        }
        internal int FaceCount { get { return triangles.Length / 3; } }
        internal void GetFaceIndices(int face,out int a,out int b,out int c)
        {
            int at = face * 3;
            a = triangles[at]; b = triangles[at+1]; c = triangles[at+2];
        }
        // By Claude (0.43.41): writes every face as a blocker-only GPU triangle in one
        // tight loop (the single-mesh blocker scene is refreshed on new strokes).
        internal void CopyWorldTriangles(TexturePaintGpuNative.SurfaceTriangle[] destination, int offset, Vector2 ua, Vector2 uc)
        {
            int faces = triangles.Length / 3;
            for (int face = 0, at = 0; face < faces; face++, at += 3)
            {
                int d = offset + face;
                destination[d].A = positions[triangles[at]]; destination[d].B = positions[triangles[at + 1]]; destination[d].C = positions[triangles[at + 2]];
                destination[d].Ua = ua; destination[d].Ub = Vector2.zero; destination[d].Uc = uc; destination[d].Selected = 0;
            }
        }
        // By Claude (0.43.46): positions only; the other fields of each face are kept.
        internal void CopyWorldPositions(TexturePaintGpuNative.SurfaceTriangle[] destination, int offset)
        {
            int faces = triangles.Length / 3;
            for (int face = 0, at = 0; face < faces; face++, at += 3)
            {
                int d = offset + face;
                destination[d].A = positions[triangles[at]]; destination[d].B = positions[triangles[at + 1]]; destination[d].C = positions[triangles[at + 2]];
            }
        }
        internal void GetWorldTriangle(int face, out Vector3 a, out Vector3 b, out Vector3 c)
        {
            int at = face * 3;
            a = positions[triangles[at]];
            b = positions[triangles[at+1]];
            c = positions[triangles[at+2]];
        }

        // Broad phase for Drag paint's lining. Every ray for one receiving face
        // lies in this swept volume. A possible match still goes through ordinary
        // nearest-hit, material, cutout, visibility and blocker checks per texel.
        internal bool MayHaveLining(Vector3 min, Vector3 max, Vector3 origin, Vector3 direction,
            Vector3 receiverWinding, float reach, float tolerance)
        {
            return root >= 0 && MayHaveLining(root, min, max, origin, direction, receiverWinding, reach, tolerance);
        }

        private bool MayHaveLining(int index, Vector3 min, Vector3 max, Vector3 origin, Vector3 direction,
            Vector3 receiverWinding, float reach, float tolerance)
        {
            Node node = nodes[index];
            if (node.Max.x < min.x || node.Min.x > max.x || node.Max.y < min.y || node.Min.y > max.y ||
                node.Max.z < min.z || node.Min.z > max.z) return false;
            if (node.Count == 0)
                return MayHaveLining(node.Left, min, max, origin, direction, receiverWinding, reach, tolerance) ||
                    MayHaveLining(node.Right, min, max, origin, direction, receiverWinding, reach, tolerance);
            for (int i = node.Start; i < node.Start + node.Count; i++)
            {
                Vector3 a, b, c;
                GetWorldTriangle(order[i], out a, out b, out c);
                if (a.x < min.x && b.x < min.x && c.x < min.x || a.x > max.x && b.x > max.x && c.x > max.x ||
                    a.y < min.y && b.y < min.y && c.y < min.y || a.y > max.y && b.y > max.y && c.y > max.y ||
                    a.z < min.z && b.z < min.z && c.z < min.z || a.z > max.z && b.z > max.z && c.z > max.z) continue;
                Vector3 winding = TexturePaintGeometryNormals.Unit(Vector3.Cross(b-a, c-a));
                if (Vector3.Dot(receiverWinding, winding) >= -PaintLining.Facing) continue;
                float da = Vector3.Dot(a-origin,direction), db = Vector3.Dot(b-origin,direction), dc = Vector3.Dot(c-origin,direction);
                if (da < -tolerance && db < -tolerance && dc < -tolerance ||
                    da > reach + tolerance && db > reach + tolerance && dc > reach + tolerance) continue;
                return true;
            }
            return false;
        }

        internal struct Hit
        {
            internal float Distance;
            internal Vector3 Point;
            internal int A, B, C, Face;
            internal bool Contains(int vertex) { return A == vertex || B == vertex || C == vertex; }
        }

        private struct Node
        {
            internal Vector3 Min, Max;
            internal int Left, Right, Start, Count;
        }

        private struct RayData
        {
            internal double Ox, Oy, Oz, Dx, Dy, Dz;
        }

        private sealed class TriangleComparer : IComparer<int>
        {
            private readonly BrushSurface surface;
            private readonly int axis;
            internal TriangleComparer(BrushSurface surface, int axis) { this.surface = surface; this.axis = axis; }
            public int Compare(int a, int b)
            {
                int comparison = surface.Center(a, axis).CompareTo(surface.Center(b, axis));
                return comparison != 0 ? comparison : a.CompareTo(b);
            }
        }

        internal BrushSurface(Vector3[] world, int[] triangles)
        {
            ValidatePositions(world, -1);
            if (triangles == null || triangles.Length % 3 != 0) throw new ArgumentException("Invalid brush triangle data.", "triangles");
            for (int i = 0; i < triangles.Length; i++)
                if (triangles[i] < 0 || triangles[i] >= world.Length) throw new ArgumentException("Invalid brush triangle index.", "triangles");
            positions = (Vector3[])world.Clone();
            this.triangles = (int[])triangles.Clone();
            order = new int[triangles.Length / 3];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            nodes = new Node[order.Length == 0 ? 0 : order.Length * 2];
            root = order.Length == 0 ? -1 : Build(0, order.Length);
        }

        internal void Refit(Vector3[] world)
        {
            ValidatePositions(world, positions.Length);
            // Capturing a frozen pose again is not a geometry change. Keep the
            // revision (and dependent GPU/visibility caches) until a coordinate
            // actually changes. Unity's Vector3 == uses a tolerance, so compare
            // components exactly: even a tiny pose change must update picking.
            bool changed = false;
            for (int i = 0; i < world.Length; i++)
                if (world[i].x != positions[i].x || world[i].y != positions[i].y || world[i].z != positions[i].z)
                { changed = true; break; }
            if (!changed) return;
            Array.Copy(world, positions, positions.Length);
            unchecked { Revision++; }
            // Build stores each parent before its children, so this is bottom-up.
            for (int i = nodeCount - 1; i >= 0; i--)
            {
                Node node = nodes[i];
                if (node.Count > 0) Bounds(node.Start, node.Count, out node.Min, out node.Max);
                else
                {
                    node.Min = Min(nodes[node.Left].Min, nodes[node.Right].Min);
                    node.Max = Max(nodes[node.Left].Max, nodes[node.Right].Max);
                }
                nodes[i] = node;
            }
        }

        internal bool Raycast(Ray ray, out Hit hit) { return Raycast(ray, float.PositiveInfinity, out hit); }

        // By Claude (0.50.7): only hits closer than maxDistance count, so the tree search skips
        // everything farther away (bakes never look beyond their reach).
        internal bool Raycast(Ray ray, float maxDistance, out Hit hit)
        { return Raycast(ray, maxDistance, cutout, null, out hit); }

        internal delegate bool FaceVisibility(int a, int b, int c, float weightB, float weightC);

        internal bool Raycast(Ray ray, float maxDistance, PaintCutout mask, FaceVisibility visible, out Hit hit)
        {
            hit = new Hit();
            Vector3 origin = ray.origin, direction = ray.direction;
            if (root < 0 || !Finite(origin) || !Finite(direction)) return false;
            RayData data = new RayData { Ox = origin.x, Oy = origin.y, Oz = origin.z, Dx = direction.x, Dy = direction.y, Dz = direction.z };
            if (data.Dx * data.Dx + data.Dy * data.Dy + data.Dz * data.Dz == 0) return false;
            double closest = float.IsPositiveInfinity(maxDistance) || float.IsNaN(maxDistance) ? double.PositiveInfinity : (double)maxDistance;
            int triangle = -1;
            CastNode(root, data, ref closest, ref triangle, mask, visible);
            if (triangle < 0 || closest > float.MaxValue) return false;
            int offset = triangle * 3;
            hit = new Hit
            {
                Distance = (float)closest,
                Point = new Vector3((float)(data.Ox + closest * data.Dx), (float)(data.Oy + closest * data.Dy), (float)(data.Oz + closest * data.Dz)),
                A = triangles[offset], B = triangles[offset + 1], C = triangles[offset + 2], Face = triangle
            };
            return true;
        }

        // By Claude (0.50.282): where a hit lies in its face, as the weights of the second and third corner.
        internal bool Weights(Hit hit, out float weightB, out float weightC)
        {
            weightB = weightC = 0;
            if (hit.A < 0 || hit.B < 0 || hit.C < 0 || hit.A >= positions.Length || hit.B >= positions.Length || hit.C >= positions.Length) return false;
            Vector3 ab = positions[hit.B] - positions[hit.A], ac = positions[hit.C] - positions[hit.A], at = hit.Point - positions[hit.A];
            double bb = Dot(ab, ab), bc = Dot(ab, ac), cc = Dot(ac, ac), pb = Dot(at, ab), pc = Dot(at, ac), area = bb * cc - bc * bc;
            if (!(Math.Abs(area) > 1e-30)) return false;
            weightB = (float)((cc * pb - bc * pc) / area); weightC = (float)((bb * pc - bc * pb) / area);
            return true;
        }
        private static double Dot(Vector3 a, Vector3 b) { return (double)a.x * b.x + (double)a.y * b.y + (double)a.z * b.z; }

        internal struct TexelFootprint
        {
            internal Vector3 A, B, C, Dx, Dy;
            internal BrushSurface Receiver;
            internal int ReceiverFace;
            internal Func<Ray,float,bool> StrictBlockers;
            internal bool Strict;

            internal TexelFootprint(Vector3 a, Vector3 b, Vector3 c, Vector3 dx, Vector3 dy)
            {
                A=a; B=b; C=c; Dx=dx; Dy=dy;
                Receiver=null; ReceiverFace=-1; StrictBlockers=null; Strict=false;
            }

            // A small filtering fringe, measured in the receiving texture's
            // texels. Witnesses may cross a face edge; callers must resolve the
            // actual surface there before using them as visibility evidence.
            internal bool Witness(Vector3 center, int index, out Vector3 point)
            {
                Vector3 offset = Dx * (index % 5 - 2) + Dy * (index / 5 - 2);
                point = center + offset;
                return offset.sqrMagnitude <= .005f * .005f;
            }

            // Bilinear filtering samples texel centres up to one texel away.
            // Allow that support only where two finite triangles actually cross.
            internal bool Crosses(Vector3 point, Vector3 a, Vector3 b, Vector3 c)
            {
                Vector3 normal = Vector3.Cross(b - a, c - a);
                float planeDistance = Vector3.Dot(a - point, normal);
                const float maxReach = .005f;
                if (planeDistance * planeDistance > maxReach * maxReach * normal.sqrMagnitude) return false;
                return CrossesAlong(point, Dx + Dy, a, b, c, normal, planeDistance) ||
                    CrossesAlong(point, Dx - Dy, a, b, c, normal, planeDistance);
            }

            private bool CrossesAlong(Vector3 point, Vector3 diagonal, Vector3 a, Vector3 b, Vector3 c, Vector3 normal, float distance)
            {
                float slope = Vector3.Dot(diagonal, normal);
                if (Mathf.Abs(slope) < Mathf.Abs(distance) ||
                    slope * slope <= 1e-16f * normal.sqrMagnitude * diagonal.sqrMagnitude) return false;
                Vector3 offset = diagonal * (distance / slope);
                if (offset.sqrMagnitude > .005f * .005f) return false;
                Vector3 witness = point + offset;
                return Inside(witness, a, b, c, normal) && Inside(witness, A, B, C, Vector3.Cross(B - A, C - A));
            }

            private static bool Inside(Vector3 point, Vector3 a, Vector3 b, Vector3 c, Vector3 normal)
            {
                float area = normal.sqrMagnitude;
                float v = Vector3.Dot(Vector3.Cross(point - a, c - a), normal);
                float w = Vector3.Dot(Vector3.Cross(b - a, point - a), normal);
                return area > 0f && v >= -.00001f * area && w >= -.00001f * area && v + w <= 1.00001f * area;
            }
        }

        internal bool BlocksPaintTexel(Ray ray, float limit, Vector3 point, ref TexelFootprint footprint)
        {
            Vector3 origin = ray.origin, direction = ray.direction;
            RayData data = new RayData { Ox=origin.x, Oy=origin.y, Oz=origin.z, Dx=direction.x, Dy=direction.y, Dz=direction.z };
            return root >= 0 && BlocksPaintNode(root, data, limit, point, ref footprint);
        }

        private bool BlocksPaintNode(int index, RayData ray, float limit, Vector3 point, ref TexelFootprint footprint)
        {
            Node node = nodes[index];
            double entry;
            if (!IntersectsBounds(node, ray, limit, out entry)) return false;
            if (node.Count == 0)
                return BlocksPaintNode(node.Left, ray, limit, point, ref footprint) ||
                    BlocksPaintNode(node.Right, ray, limit, point, ref footprint);
            for (int i = node.Start; i < node.Start + node.Count; i++)
            {
                int face = order[i];
                double distance;
                if (!IntersectsTriangle(face, ray, limit, out distance) || (float)distance >= limit - MeshContactDistance) continue;
                Vector3 a, b, c;
                GetWorldTriangle(face, out a, out b, out c);
                if (!footprint.Crosses(point, a, b, c) && !AlphaEdgeWitness(face,ray,distance,point,ref footprint)) return true;
            }
            return false;
        }

        private bool AlphaEdgeWitness(int face,RayData ray,double centerDistance,Vector3 center,ref TexelFootprint footprint)
        {
            if(cutout==null)return false;
            Vector3 origin=new Vector3((float)ray.Ox,(float)ray.Oy,(float)ray.Oz);
            Vector3 blockerCenter=new Vector3((float)(ray.Ox+ray.Dx*centerDistance),
                (float)(ray.Oy+ray.Dy*centerDistance),(float)(ray.Oz+ray.Dz*centerDistance));
            for(int i=0;i<25;i++)
            {
                if(i==12)continue;
                Vector3 point;float v,w;
                if(!footprint.Witness(center,i,out point))continue;
                Vector3 delta=point-origin;float length=delta.magnitude;
                if(length<.000001f)continue;
                Vector3 direction=delta/length;
                RayData probe=new RayData{Ox=ray.Ox,Oy=ray.Oy,Oz=ray.Oz,Dx=direction.x,Dy=direction.y,Dz=direction.z};
                double distance;
                // Broad solid areas need no extra tree walk. A hidden sample or
                // a probe leaving the finite face must resolve the nearest raw
                // surface: skipping hidden faces here could jump to a fold.
                if(IntersectsTriangleRaw(face,probe,length,out distance,out v,out w) &&
                    cutout.IsVisible(triangles[face*3],triangles[face*3+1],triangles[face*3+2],v,w))continue;
                double nearest=length;int witnessFace=-1;bool visible=true;
                CastRawNode(root,probe,ref nearest,ref witnessFace,ref visible);
                if(witnessFace<0 || nearest>=length || visible || !SharesPaintEdge(face,witnessFace))continue;
                Vector3 actual=origin+direction*(float)nearest;
                Vector3 displacement=actual-blockerCenter;
                if(displacement.sqrMagnitude>.005f*.005f || !WithinPaintTexels(displacement,ref footprint))continue;
                if(!VisibleReceiverAtWitness(new Ray(origin,direction),length,center,ref footprint))continue;
                return true;
            }
            return false;
        }

        private static bool VisibleReceiverAtWitness(Ray ray,float distance,Vector3 center,ref TexelFootprint footprint)
        {
            Hit hit;
            if(footprint.Receiver==null || !footprint.Receiver.Raycast(ray,out hit) ||
                !footprint.Receiver.SharesPaintEdge(footprint.ReceiverFace,hit.Face))return false;
            Vector3 delta=hit.Point-center;
            if(Mathf.Abs(hit.Distance-distance)>.005f || delta.sqrMagnitude>.005f*.005f ||
                !WithinPaintTexels(delta,ref footprint))return false;
            return footprint.StrictBlockers==null || !footprint.StrictBlockers(ray,hit.Distance-.000015f);
        }

        private static bool WithinPaintTexels(Vector3 displacement,ref TexelFootprint footprint)
        {
            // Bound the actual curved-surface hit too, not only its affine
            // request. Half a texel is reserved for raster sampling roundoff.
            double xx=Vector3.Dot(footprint.Dx,footprint.Dx),xy=Vector3.Dot(footprint.Dx,footprint.Dy);
            double yy=Vector3.Dot(footprint.Dy,footprint.Dy),det=xx*yy-xy*xy;
            if(det<=0)return false;
            double x=Vector3.Dot(displacement,footprint.Dx),y=Vector3.Dot(displacement,footprint.Dy);
            return Math.Abs((x*yy-y*xy)/det)<=2.5 && Math.Abs((y*xx-x*xy)/det)<=2.5;
        }

        // Borrow alpha-edge coverage only from the same face or its immediate
        // geometric neighbour. A nearby rear layer is not a continuation of the
        // surface, even when it belongs to the same renderer/material.
        internal bool SharesPaintEdge(int face, int other)
        {
            if (face == other) return true;
            Vector3 a,b,c,d,e,f;
            GetWorldTriangle(face,out a,out b,out c);
            GetWorldTriangle(other,out d,out e,out f);
            if (Vector3.Dot(Vector3.Cross(b-a,c-a),Vector3.Cross(e-d,f-d)) <= 0) return false;
            int shared = MatchesPaintCorner(a,d,e,f) ? 1 : 0;
            if (MatchesPaintCorner(b,d,e,f)) shared++;
            if (MatchesPaintCorner(c,d,e,f)) shared++;
            return shared >= 2;
        }

        private static bool MatchesPaintCorner(Vector3 point, Vector3 a, Vector3 b, Vector3 c)
        {
            return SamePoint(point,a) || SamePoint(point,b) || SamePoint(point,c);
        }

        // Broad phase only. Exact triangle distance/visibility remains the caller's
        // responsibility. Original face order preserves overlapping-UV precedence.
        internal void QuerySphere(Vector3 center, float radius, List<int> candidates)
        {
            candidates.Clear();
            if (root < 0 || !Finite(center) || float.IsNaN(radius) || radius < 0) return;
            // The exact narrow phase uses floats; leave enough broad-phase room
            // for its roundoff even when a character is far from the scene origin.
            double scale=Math.Max(Math.Abs((double)center.x),Math.Max(Math.Abs((double)center.y),Math.Abs((double)center.z)));
            double expanded = (double)radius + PointTolerance + (scale + radius + 1) * 8 * 1.1920928955078125e-7;
            SphereNode(root, center, expanded * expanded, candidates);
            candidates.Sort();
        }
        private void SphereNode(int index, Vector3 center, double radiusSquared, List<int> candidates)
        {
            Node node = nodes[index];
            double dx = center.x < node.Min.x ? (double)node.Min.x-center.x : center.x > node.Max.x ? (double)center.x-node.Max.x : 0;
            double dy = center.y < node.Min.y ? (double)node.Min.y-center.y : center.y > node.Max.y ? (double)center.y-node.Max.y : 0;
            double dz = center.z < node.Min.z ? (double)node.Min.z-center.z : center.z > node.Max.z ? (double)center.z-node.Max.z : 0;
            if (dx*dx+dy*dy+dz*dz > radiusSquared) return;
            if (node.Count > 0)
            {
                for (int i=node.Start;i<node.Start+node.Count;i++) candidates.Add(order[i]);
            }
            else { SphereNode(node.Left,center,radiusSquared,candidates); SphereNode(node.Right,center,radiusSquared,candidates); }
        }

        internal bool AllowsVertex(Ray ray, int vertex)
        {
            if (vertex < 0 || vertex >= positions.Length) return false;
            Hit hit;
            if (!Raycast(ray, out hit) || !SamePoint(hit.Point, positions[vertex])) return false;
            // Triangle provenance admits its own endpoints. Coincident duplicated
            // endpoints admit a UV/material seam, but never a nearby rear layer.
            return hit.Contains(vertex) || SamePoint(positions[vertex], positions[hit.A]) ||
                SamePoint(positions[vertex], positions[hit.B]) || SamePoint(positions[vertex], positions[hit.C]);
        }

        internal static bool SamePoint(Vector3 a, Vector3 b)
        {
            double x = (double)a.x - b.x, y = (double)a.y - b.y, z = (double)a.z - b.z;
            return x * x + y * y + z * z <= PointToleranceSquared;
        }

        // The body is a separate bake, so its contact point can differ by a few
        // float units from the clothing bake or the camera depth. Keep this
        // allowance separate from AllowsVertex: clothing layers and seam tests
        // must retain their strict one-micrometre nearest-surface rule.
        internal bool BlocksBodyPoint(Ray ray, float targetDistance, Vector3 point)
        {
            if (!Finite(point) || float.IsNaN(targetDistance) || float.IsInfinity(targetDistance) || targetDistance < 0) return true;
            Hit hit;
            if (!Raycast(ray, out hit)) return false;
            double scale = Math.Max(1, Math.Abs((double)targetDistance));
            scale = Math.Max(scale, Math.Max(Math.Abs((double)point.x), Math.Max(Math.Abs((double)point.y), Math.Abs((double)point.z))));
            scale = Math.Max(scale, Math.Max(Math.Abs((double)ray.origin.x), Math.Max(Math.Abs((double)ray.origin.y), Math.Abs((double)ray.origin.z))));
            // 5--50 micrometres: enough for separately baked contact surfaces,
            // capped below a 0.1 mm rear-layer gap, regardless of scene origin.
            double tolerance = Math.Max(.000005, Math.Min(.00005, scale * 8 * 1.1920928955078125e-7));
            return (double)hit.Distance < targetDistance - tolerance;
        }

        private static void ValidatePositions(Vector3[] world, int count)
        {
            if (world == null || (count >= 0 && world.Length != count)) throw new ArgumentException("Brush vertex count changed.", "world");
            for (int i = 0; i < world.Length; i++)
                if (!Finite(world[i])) throw new ArgumentException("Brush vertices must be finite.", "world");
        }

        private static bool Finite(Vector3 value)
        {
            return !float.IsNaN(value.x) && !float.IsNaN(value.y) && !float.IsNaN(value.z) &&
                !float.IsInfinity(value.x) && !float.IsInfinity(value.y) && !float.IsInfinity(value.z);
        }

        private int Build(int start, int count)
        {
            int index = nodeCount++;
            Node node = new Node { Start = start, Count = count, Left = -1, Right = -1 };
            Bounds(start, count, out node.Min, out node.Max);
            if (count > LeafSize)
            {
                Vector3 extent = node.Max - node.Min;
                int axis = extent.x >= extent.y && extent.x >= extent.z ? 0 : extent.y >= extent.z ? 1 : 2;
                Array.Sort(order, start, count, new TriangleComparer(this, axis));
                int leftCount = count / 2;
                node.Left = Build(start, leftCount);
                node.Right = Build(start + leftCount, count - leftCount);
                node.Count = 0;
            }
            nodes[index] = node;
            return index;
        }

        private double Center(int triangle, int axis)
        {
            int offset = triangle * 3;
            Vector3 a = positions[triangles[offset]], b = positions[triangles[offset + 1]], c = positions[triangles[offset + 2]];
            return axis == 0 ? (double)a.x + b.x + c.x : axis == 1 ? (double)a.y + b.y + c.y : (double)a.z + b.z + c.z;
        }

        private void Bounds(int start, int count, out Vector3 min, out Vector3 max)
        {
            min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            for (int i = start; i < start + count; i++)
            {
                int offset = order[i] * 3;
                for (int corner = 0; corner < 3; corner++)
                {
                    Vector3 point = positions[triangles[offset + corner]];
                    min = Min(min, point); max = Max(max, point);
                }
            }
        }

        private static Vector3 Min(Vector3 a, Vector3 b) { return new Vector3(Math.Min(a.x, b.x), Math.Min(a.y, b.y), Math.Min(a.z, b.z)); }
        private static Vector3 Max(Vector3 a, Vector3 b) { return new Vector3(Math.Max(a.x, b.x), Math.Max(a.y, b.y), Math.Max(a.z, b.z)); }

        private void CastNode(int index, RayData ray, ref double closest, ref int triangle, PaintCutout mask, FaceVisibility visible)
        {
            Node node = nodes[index];
            double entry;
            if (!IntersectsBounds(node, ray, closest, out entry)) return;
            if (node.Count > 0)
            {
                for (int i = node.Start; i < node.Start + node.Count; i++)
                {
                    double distance;
                    int candidate = order[i];
                    float v, w;
                    if (IntersectsTriangleRaw(candidate, ray, closest, out distance, out v, out w) &&
                        (distance < closest || (distance == closest && (triangle < 0 || candidate < triangle))))
                    {
                        int at = candidate * 3, a = triangles[at], b = triangles[at + 1], c = triangles[at + 2];
                        if (mask != null && !mask.IsVisible(a, b, c, v, w)) continue;
                        if (visible != null && !visible(a, b, c, v, w)) continue;
                        closest = distance; triangle = candidate;
                    }
                }
                return;
            }
            double leftEntry, rightEntry;
            bool left = IntersectsBounds(nodes[node.Left], ray, closest, out leftEntry);
            bool right = IntersectsBounds(nodes[node.Right], ray, closest, out rightEntry);
            if (left && right && rightEntry < leftEntry)
            {
                CastNode(node.Right, ray, ref closest, ref triangle, mask, visible);
                CastNode(node.Left, ray, ref closest, ref triangle, mask, visible);
            }
            else
            {
                if (left) CastNode(node.Left, ray, ref closest, ref triangle, mask, visible);
                if (right) CastNode(node.Right, ray, ref closest, ref triangle, mask, visible);
            }
        }

        // Unlike picking, this query retains hidden alpha faces. We need the
        // first geometric surface, and an opaque face wins an exact-depth tie.
        private void CastRawNode(int index,RayData ray,ref double closest,ref int triangle,ref bool visible)
        {
            Node node=nodes[index];double entry;
            if(!IntersectsBounds(node,ray,closest,out entry))return;
            if(node.Count>0)
            {
                for(int i=node.Start;i<node.Start+node.Count;i++)
                {
                    int candidate=order[i];double distance;float v,w;
                    if(!IntersectsTriangleRaw(candidate,ray,closest,out distance,out v,out w))continue;
                    bool opaque=cutout==null || cutout.IsVisible(triangles[candidate*3],triangles[candidate*3+1],triangles[candidate*3+2],v,w);
                    if(distance<closest || (distance==closest && (triangle<0 || (opaque&&!visible) || (opaque==visible&&candidate<triangle))))
                    {closest=distance;triangle=candidate;visible=opaque;}
                }
                return;
            }
            double leftEntry,rightEntry;
            bool left=IntersectsBounds(nodes[node.Left],ray,closest,out leftEntry);
            bool right=IntersectsBounds(nodes[node.Right],ray,closest,out rightEntry);
            if(left&&right&&rightEntry<leftEntry)
            {CastRawNode(node.Right,ray,ref closest,ref triangle,ref visible);CastRawNode(node.Left,ray,ref closest,ref triangle,ref visible);}
            else
            {if(left)CastRawNode(node.Left,ray,ref closest,ref triangle,ref visible);if(right)CastRawNode(node.Right,ray,ref closest,ref triangle,ref visible);}
        }

        private static bool IntersectsBounds(Node node, RayData ray, double closest, out double entry)
        {
            entry = 0; double exit = closest;
            return Slab(ray.Ox, ray.Dx, node.Min.x, node.Max.x, ref entry, ref exit) &&
                Slab(ray.Oy, ray.Dy, node.Min.y, node.Max.y, ref entry, ref exit) &&
                Slab(ray.Oz, ray.Dz, node.Min.z, node.Max.z, ref entry, ref exit);
        }

        private static bool Slab(double origin, double direction, double min, double max, ref double entry, ref double exit)
        {
            min -= PointTolerance; max += PointTolerance;
            if (direction == 0) return origin >= min && origin <= max;
            double a = (min - origin) / direction, b = (max - origin) / direction;
            if (a > b) { double swap = a; a = b; b = swap; }
            if (a > entry) entry = a;
            if (b < exit) exit = b;
            return entry <= exit;
        }

        private bool IntersectsTriangle(int triangle, RayData ray, double limit, out double distance)
        {
            float weightB,weightC;
            return IntersectsTriangleRaw(triangle,ray,limit,out distance,out weightB,out weightC) &&
                (cutout==null || cutout.IsVisible(triangles[triangle*3],triangles[triangle*3+1],triangles[triangle*3+2],weightB,weightC));
        }
        private bool IntersectsTriangleRaw(int triangle,RayData ray,double limit,out double distance,out float weightB,out float weightC)
        {
            distance = 0;weightB=weightC=0;
            int offset = triangle * 3;
            Vector3 a = positions[triangles[offset]], b = positions[triangles[offset + 1]], c = positions[triangles[offset + 2]];
            double e1x = (double)b.x - a.x, e1y = (double)b.y - a.y, e1z = (double)b.z - a.z;
            double e2x = (double)c.x - a.x, e2y = (double)c.y - a.y, e2z = (double)c.z - a.z;
            double nx = e1y * e2z - e1z * e2y, ny = e1z * e2x - e1x * e2z, nz = e1x * e2y - e1y * e2x;
            double denominator = nx * ray.Dx + ny * ray.Dy + nz * ray.Dz;
            // Two-sided: no winding or averaged vertex-normal rejection.
            if (denominator == 0) return false;
            distance = (nx * ((double)a.x - ray.Ox) + ny * ((double)a.y - ray.Oy) + nz * ((double)a.z - ray.Oz)) / denominator;
            if (distance < 0 || distance > limit || double.IsNaN(distance) || double.IsInfinity(distance)) return false;
            double px = ray.Ox + ray.Dx * distance, py = ray.Oy + ray.Dy * distance, pz = ray.Oz + ray.Dz * distance;
            double dx = px - a.x, dy = py - a.y, dz = pz - a.z;
            double dot00 = e1x * e1x + e1y * e1y + e1z * e1z;
            double dot01 = e1x * e2x + e1y * e2y + e1z * e2z;
            double dot11 = e2x * e2x + e2y * e2y + e2z * e2z;
            double dot20 = dx * e1x + dy * e1y + dz * e1z;
            double dot21 = dx * e2x + dy * e2y + dz * e2z;
            double areaSquared = nx * nx + ny * ny + nz * nz;
            if (areaSquared == 0) return false;
            double u = (dot11 * dot20 - dot01 * dot21) / areaSquared;
            double v = (dot00 * dot21 - dot01 * dot20) / areaSquared;
            bool inside = u >= 0 && v >= 0 && u + v <= 1;
            // Float ray normalization can put an endpoint a tiny distance outside
            // its triangle. This is a world-space roundoff allowance, not the old
            // millimetre-scale depth allowance that could paint a thin rear layer.
            if (!inside && SegmentDistanceSquared(px, py, pz, a, b) > PointToleranceSquared &&
                SegmentDistanceSquared(px, py, pz, b, c) > PointToleranceSquared &&
                SegmentDistanceSquared(px, py, pz, c, a) > PointToleranceSquared) return false;
            // A rejected cutout hit must not shorten the remaining ray. This
            // also admits an opaque face exactly coincident with a hidden one.
            weightB=(float)u;weightC=(float)v;return true;
        }

        private static double SegmentDistanceSquared(double px, double py, double pz, Vector3 a, Vector3 b)
        {
            double dx = (double)b.x - a.x, dy = (double)b.y - a.y, dz = (double)b.z - a.z;
            double ax = px - a.x, ay = py - a.y, az = pz - a.z;
            double length = dx * dx + dy * dy + dz * dz;
            double t = length == 0 ? 0 : (ax * dx + ay * dy + az * dz) / length;
            t = Math.Max(0, Math.Min(1, t));
            ax -= t * dx; ay -= t * dy; az -= t * dz;
            return ax * ax + ay * ay + az * az;
        }
    }
}
